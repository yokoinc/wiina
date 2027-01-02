using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using IinaWindows.Settings;
using static IinaWindows.Localization.Lang;

namespace IinaWindows.Mpv
{
    /// <summary>
    /// Wrapper around a libmpv handle. Video is drawn by mpv in software on a dedicated
    /// render thread, so the WPF UI thread never waits for mpv. Finished frames wait in
    /// a short queue, one entry per screen refresh: the UI moves it forward at each
    /// refresh with <see cref="Advance"/> and copies the current frame with <see cref="CopyFrame"/>.
    /// Events are raised on background threads; subscribers marshal to the UI thread.
    /// </summary>
    public sealed class MpvPlayer : IDisposable
    {
        private IntPtr _ctx = IntPtr.Zero;
        private IntPtr _renderCtx = IntPtr.Zero;
        private MpvNative.RenderUpdateCallback _renderCallback;
        private Thread _eventThread;
        private Thread _renderThread;
        private volatile bool _running;

        // Signalé par mpv quand une nouvelle image est disponible.
        private readonly AutoResetEvent _frameSignal = new AutoResetEvent(false);

        // Images BGRA. _frameLock protège tout ce qui suit ; le thread de rendu dessine sans verrou, dans une image
        // qui n'est ni à l'écran ni dans la file.
        private readonly object _frameLock = new object();
        private readonly Queue<Frame> _queue = new Queue<Frame>();   // un par balayage ; null : garder la même image
        private readonly Stack<Frame> _free = new Stack<Frame>();
        private Frame _shown;
        private long _lastAdvance;

        private const int QueueLength = 2;   // absorbe un dessin un peu long, sans décaler l'image du son

        private bool _thumbnail;

        private sealed class Frame
        {
            public IntPtr Data;
            public int Width, Height;
        }

        // Dimensions vidéo, mises à jour par le thread d'événements.
        private int _videoW, _videoH;

        // Place disponible à l'écran, en pixels ; 0 tant qu'elle n'est pas connue. Voir SetDisplaySize.
        private int _displayW, _displayH;
        private bool _drawnOnce;
        private int _redraw;   // 1 : redessiner l'image en cours, sans attendre la suivante

        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
        private static extern void CopyMemory(IntPtr destination, IntPtr source, UIntPtr length);

        public event Action<string, object> PropertyChanged;
        public event Action FileLoaded;

        /// <summary>
        /// Le fichier est ouvert, mais pas encore lu : mpv attend le retour. Levée depuis le thread d'événements ; ne pas
        /// y attendre l'interface.
        /// </summary>
        public event Action Preloaded;

        /// <summary>Un fichier n'a pas pu être lu : identifiant dans la playlist, et raison en clair.</summary>
        public event Action<long, string> PlaybackFailed;

        /// <summary>Levée depuis le thread de rendu quand la file a reçu quelque chose.</summary>
        public event Action FrameReady;

        public bool IsInitialized => _ctx != IntPtr.Zero;
        public bool HasRenderContext => _renderCtx != IntPtr.Zero;

        public void Initialize(string hwdec) => InitializeCore(hwdec, 0, 0);

        /// <summary>
        /// Instance dédiée aux miniatures de la barre de progression : taille de rendu fixe,
        /// muette, en pause, sans journal ni reprise de lecture.
        /// </summary>
        public void InitializeThumbnail(int width, int height) => InitializeCore("auto-copy", width, height);

        private void InitializeCore(string hwdec, int thumbW, int thumbH)
        {
            if (IsInitialized) return;
            bool thumbnail = _thumbnail = thumbW > 0 && thumbH > 0;

            _ctx = MpvNative.mpv_create();
            if (_ctx == IntPtr.Zero)
                throw new InvalidOperationException(T("error.mpv.create"));

            // Rendu hors écran : mpv écrit l'image dans un tampon que WPF affiche.
            SetOption("vo", "libmpv");
            SetOption("terminal", "no");
            SetOption("input-default-bindings", "no");
            SetOption("input-vo-keyboard", "no");   // les touches passent par la fenêtre WPF
            SetOption("osc", "no");                 // l'interface dessine ses propres contrôles
            SetOption("idle", "yes");
            SetOption("directory-filter-types", "video,audio,archive,playlist");   // pas les images d'un dossier
            SetOption("keep-open", "yes");
            SetOption("hwdec", hwdec);
            SetOption("gpu-sw", "yes");             // voir MainWindow.UpdateHdr : le filtre « gpu » planterait au lieu de refuser

            if (thumbnail)
            {
                SetOption("ao", "null");
                SetOption("mute", "yes");
                SetOption("pause", "yes");
                SetOption("hr-seek", "no");
                SetOption("save-position-on-quit", "no");
            }
            else
            {
                // Journal mpv, pour diagnostiquer les problèmes de lecture.
                System.IO.Directory.CreateDirectory(AppSettings.FolderPath);
                SetOption("log-file", System.IO.Path.Combine(AppSettings.FolderPath, "mpv.log"));
                SetOption("msg-level", "all=info");

                // Reprise de lecture : c'est MainWindow qui décide quand enregistrer. Avec « yes », mpv retiendrait
                // aussi la dernière image d'un film terminé, à chaque fois qu'un autre le remplace.
                string watchLater = System.IO.Path.Combine(AppSettings.FolderPath, "watch_later");
                System.IO.Directory.CreateDirectory(watchLater);
                SetOption("save-position-on-quit", "no");
                SetOption("watch-later-directory", watchLater);

                // Décodage dans son propre fil, avec quelques images d'avance : sans cela, la 4K HDR à 60 images
                // par seconde en perd une sur trois. Peu d'images, car chacune pèse 25 Mo.
                SetOption("vd-queue-enable", "yes");
                SetOption("vd-queue-max-samples", "4");

                // Chaque image reste à l'écran un nombre exact de balayages, et le son s'ajuste d'un cheveu. Réglé sur
                // le son, comme mpv le fait d'office, un film à 24 images par seconde avance par à-coups.
                SetOption("video-sync", "display-resample");
                SetOption("display-fps-override", Interop.ScreenClock.RefreshRate.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            int rc = MpvNative.mpv_initialize(_ctx);
            if (rc < 0)
                throw new InvalidOperationException(T("error.mpv.init", rc));

            CreateRenderContext();

            Observe("time-pos", MpvNative.FormatDouble);
            Observe("duration", MpvNative.FormatDouble);
            Observe("pause", MpvNative.FormatFlag);
            Observe("volume", MpvNative.FormatDouble);
            Observe("mute", MpvNative.FormatFlag);
            Observe("media-title", MpvNative.FormatString);
            Observe("playlist-pos", MpvNative.FormatInt64);
            Observe("playlist-count", MpvNative.FormatInt64);
            Observe("path", MpvNative.FormatString);

            if (thumbnail)
            {
                // Taille fixée par l'appelant, pas la taille réelle de la vidéo.
                Volatile.Write(ref _videoW, thumbW);
                Volatile.Write(ref _videoH, thumbH);
            }
            else
            {
                // Le son et l'image se règlent pour toute l'application : revenir à un film ne doit pas
                // ramener le volume qu'il avait. Seuls sa position, ses pistes et ses décalages sont retenus.
                foreach (string option in new[] { "volume", "mute", "brightness", "contrast", "saturation", "deinterlace", "vf", "af" })
                    Command("change-list", "watch-later-options", "remove", option);

                Observe("dwidth", MpvNative.FormatInt64);
                Observe("dheight", MpvNative.FormatInt64);
                Observe("video-params", MpvNative.FormatString);      // JSON : l'image du fichier, avant les filtres
                Observe("track-list", MpvNative.FormatString);       // JSON
                Observe("metadata", MpvNative.FormatString);         // titre, artiste… ; change en route sur une radio
                Observe("idle-active", MpvNative.FormatFlag);        // vrai quand il n'y a rien à lire
                Observe("aid", MpvNative.FormatString);
                Observe("audio-device-list", MpvNative.FormatString);   // JSON ; change quand on branche un casque
                Observe("audio-params/samplerate", MpvNative.FormatInt64);
                MpvNative.mpv_hook_add(_ctx, 0, "on_preloaded", 0);
                Observe("vid", MpvNative.FormatString);
                Observe("core-idle", MpvNative.FormatFlag);          // faux seulement quand la lecture avance
                Observe("chapter-list", MpvNative.FormatString);     // JSON
                Observe("disc-menu-active", MpvNative.FormatFlag);   // absente si ce n'est pas un DVD
                Observe("current-edition", MpvNative.FormatInt64);   // titre du DVD
            }

            _running = true;
            _eventThread = new Thread(EventLoop) { IsBackground = true, Name = "mpv-events" };
            _eventThread.Start();
            _renderThread = new Thread(RenderLoop) { IsBackground = true, Name = "mpv-render" };
            _renderThread.Start();
        }

        private void CreateRenderContext()
        {
            IntPtr apiType = Marshal.StringToCoTaskMemUTF8("sw");
            try
            {
                var parameters = new[]
                {
                    new MpvNative.RenderParam { Type = MpvNative.RenderParamApiType, Data = apiType },
                    new MpvNative.RenderParam { Type = 0, Data = IntPtr.Zero }
                };
                int rc = MpvNative.mpv_render_context_create(out _renderCtx, _ctx, parameters);
                if (rc < 0)
                    throw new InvalidOperationException(T("error.mpv.render", rc));
            }
            finally
            {
                Marshal.FreeCoTaskMem(apiType);
            }

            // Appelée par mpv dans son propre thread : on réveille seulement le thread de rendu.
            _renderCallback = OnRenderUpdate;
            MpvNative.mpv_render_context_set_update_callback(_renderCtx, _renderCallback, IntPtr.Zero);
        }

        private void OnRenderUpdate(IntPtr userdata)
        {
            _frameSignal.Set();
        }

        /// <summary>Thread de rendu : dessine chaque nouvelle image hors du thread de l'interface.</summary>
        private void RenderLoop()
        {
            while (_running)
            {
                if (!_frameSignal.WaitOne(100)) continue;
                if (!_running) break;

                // Taille vidéo pas encore connue : on réessaie sans consommer le signal de mpv,
                // sinon mpv attend un rendu qui ne vient jamais.
                if (Volatile.Read(ref _videoW) <= 0 || Volatile.Read(ref _videoH) <= 0)
                {
                    Thread.Sleep(5);
                    _frameSignal.Set();
                    continue;
                }

                bool newFrame = (MpvNative.mpv_render_context_update(_renderCtx) & MpvNative.RenderUpdateFrame) != 0;
                bool redraw = Interlocked.Exchange(ref _redraw, 0) != 0 && _drawnOnce;   // en pause, aucune image n'arriverait
                if (!newFrame && !redraw) continue;

                if (newFrame && !redraw && !_thumbnail && IsRepeat())
                {
                    SkipFrame();
                    lock (_frameLock) _queue.Enqueue(null);
                }
                else
                {
                    RenderOneFrame();
                }
                FrameReady?.Invoke();

                if (newFrame && !_thumbnail)
                {
                    WaitForRefresh();
                    MpvNative.mpv_render_context_report_swap(_renderCtx);
                }
            }
        }

        /// <summary>
        /// Attend qu'une place se libère dans la file, donc que l'écran ait avancé. Fenêtre réduite ou interface
        /// occupée : c'est l'horloge de Windows qui prend le relais, sinon mpv s'arrêterait avec elle.
        /// </summary>
        private void WaitForRefresh()
        {
            lock (_frameLock)
            {
                while (_running && _queue.Count >= QueueLength)
                {
                    int left = 100 - (int)(Environment.TickCount64 - _lastAdvance);
                    if (left <= 0) break;
                    Monitor.Wait(_frameLock, left);
                }
                if (_queue.Count < QueueLength) return;
                AdvanceLocked(1);
            }
            Interop.ScreenClock.WaitRefresh();
        }

        /// <summary>
        /// L'écran a avancé de <paramref name="refreshes"/> balayages. Vrai si l'image à montrer a changé :
        /// <see cref="CopyFrame"/> la donne.
        /// </summary>
        public bool Advance(int refreshes)
        {
            lock (_frameLock)
            {
                _lastAdvance = Environment.TickCount64;
                return AdvanceLocked(refreshes);
            }
        }

        private bool AdvanceLocked(int refreshes)
        {
            bool changed = false;
            for (; refreshes > 0 && _queue.Count > 0; refreshes--)
            {
                var next = _queue.Dequeue();
                if (next == null) continue;
                if (_shown != null) _free.Push(_shown);
                _shown = next;
                changed = true;
            }
            Monitor.PulseAll(_frameLock);
            return changed;
        }

        /// <summary>L'image que mpv propose est-elle déjà affichée ? Inutile alors de la redessiner.</summary>
        private bool IsRepeat()
        {
            IntPtr data = Marshal.AllocHGlobal(Marshal.SizeOf<MpvNative.RenderFrameInfo>());
            try
            {
                var param = new MpvNative.RenderParam { Type = MpvNative.RenderParamNextFrameInfo, Data = data };
                if (MpvNative.mpv_render_context_get_info(_renderCtx, param) < 0) return false;
                ulong flags = Marshal.PtrToStructure<MpvNative.RenderFrameInfo>(data).Flags;
                return (flags & MpvNative.FrameInfoRepeat) != 0 && (flags & MpvNative.FrameInfoRedraw) == 0;
            }
            finally
            {
                Marshal.FreeHGlobal(data);
            }
        }

        private void SkipFrame()
        {
            IntPtr yes = Marshal.AllocHGlobal(4);
            try
            {
                Marshal.WriteInt32(yes, 1);
                MpvNative.mpv_render_context_render(_renderCtx, new[]
                {
                    new MpvNative.RenderParam { Type = MpvNative.RenderParamSkipRendering, Data = yes },
                    new MpvNative.RenderParam { Type = 0, Data = IntPtr.Zero }
                });
            }
            finally
            {
                Marshal.FreeHGlobal(yes);
            }
        }

        /// <summary>
        /// Place disponible à l'écran, en pixels. Une vidéo plus grande est réduite par mpv au lieu d'être dessinée
        /// entière : une image 4K pèse 33 Mo, que Windows réduirait de toute façon.
        /// </summary>
        public void SetDisplaySize(int width, int height)
        {
            if (width <= 0 || height <= 0 || (width == _displayW && height == _displayH)) return;
            Volatile.Write(ref _displayW, width);
            Volatile.Write(ref _displayH, height);
            RequestRedraw();
        }

        private void RequestRedraw()
        {
            Volatile.Write(ref _redraw, 1);
            _frameSignal.Set();
        }

        /// <summary>Taille de la vidéo réduite à la place disponible. Jamais agrandie : l'affichage s'en charge.</summary>
        public static (int Width, int Height) FitSize(int videoW, int videoH, int maxW, int maxH)
        {
            if (maxW <= 0 || maxH <= 0 || (videoW <= maxW && videoH <= maxH)) return (videoW, videoH);

            int h = Math.Min(maxH, (int)Math.Ceiling((double)maxW * videoH / videoW));
            while (h > 1 && WidthFor(h) > maxW) h--;
            return (Math.Max(1, WidthFor(h)), Math.Max(1, h));

            // Même calcul que mpv, au pixel près : sinon il laisserait une ligne noire au bord.
            int WidthFor(int height) => (int)((float)height / videoH * videoW);
        }

        private void RenderOneFrame()
        {
            int videoW = Volatile.Read(ref _videoW);
            int videoH = Volatile.Read(ref _videoH);
            if (videoW <= 0 || videoH <= 0) return;
            var (w, h) = FitSize(videoW, videoH, Volatile.Read(ref _displayW), Volatile.Read(ref _displayH));

            var frame = TakeFreeFrame(w, h);
            DrawSoftware(w, h, w * 4, frame.Data);
            _drawnOnce = true;

            lock (_frameLock)
            {
                _queue.Enqueue(frame);
                if (_thumbnail) AdvanceLocked(1);   // un aperçu n'attend pas l'écran
            }
        }

        private Frame TakeFreeFrame(int width, int height)
        {
            lock (_frameLock)
            {
                while (_free.Count > 0)
                {
                    var frame = _free.Pop();
                    if (frame.Width == width && frame.Height == height) return frame;
                    Marshal.FreeHGlobal(frame.Data);   // la taille a changé
                }
            }
            return new Frame { Data = Marshal.AllocHGlobal(width * 4 * height), Width = width, Height = height };
        }

        /// <summary>Taille de l'image à montrer ; false s'il n'y en a pas encore.</summary>
        public bool TryGetFrameSize(out int width, out int height)
        {
            lock (_frameLock)
            {
                width = _shown?.Width ?? 0;
                height = _shown?.Height ?? 0;
                return _shown != null;
            }
        }

        /// <summary>
        /// Copie l'image à montrer dans un tampon BGRA (format WPF Bgr32).
        /// Retourne false si aucune image n'est prête ou si la taille ne correspond pas.
        /// </summary>
        public bool CopyFrame(IntPtr dest, int destStride, int width, int height)
        {
            lock (_frameLock)
            {
                if (_shown == null || _shown.Width != width || _shown.Height != height) return false;

                int rowBytes = width * 4;
                for (int y = 0; y < height; y++)
                {
                    CopyMemory(IntPtr.Add(dest, y * destStride),
                               IntPtr.Add(_shown.Data, y * rowBytes),
                               new UIntPtr((uint)rowBytes));
                }
                return true;
            }
        }

        private void DrawSoftware(int width, int height, int stride, IntPtr buffer)
        {
            IntPtr size = Marshal.AllocHGlobal(8);
            IntPtr format = Marshal.StringToCoTaskMemUTF8("bgr0");
            IntPtr strideBuf = Marshal.AllocHGlobal(8);
            try
            {
                Marshal.WriteInt32(size, 0, width);
                Marshal.WriteInt32(size, 4, height);
                Marshal.WriteInt64(strideBuf, stride);

                var parameters = new[]
                {
                    new MpvNative.RenderParam { Type = MpvNative.RenderParamSwSize, Data = size },
                    new MpvNative.RenderParam { Type = MpvNative.RenderParamSwFormat, Data = format },
                    new MpvNative.RenderParam { Type = MpvNative.RenderParamSwStride, Data = strideBuf },
                    new MpvNative.RenderParam { Type = MpvNative.RenderParamSwPointer, Data = buffer },
                    new MpvNative.RenderParam { Type = 0, Data = IntPtr.Zero }
                };
                MpvNative.mpv_render_context_render(_renderCtx, parameters);
            }
            finally
            {
                Marshal.FreeHGlobal(size);
                Marshal.FreeCoTaskMem(format);
                Marshal.FreeHGlobal(strideBuf);
            }
        }

        /// <summary>Libère les images. À appeler sous _frameLock, une fois le thread de rendu arrêté.</summary>
        private void FreeFrames()
        {
            foreach (var frame in _queue.Concat(_free).Append(_shown))
                if (frame != null) Marshal.FreeHGlobal(frame.Data);
            _queue.Clear();
            _free.Clear();
            _shown = null;
        }

        public void SetOption(string name, string value)
        {
            int rc = MpvNative.mpv_set_option_string(_ctx, name, value);
            if (rc < 0) throw new InvalidOperationException(T("error.mpv.option", name, rc));
        }

        public void SetProperty(string name, string value)
        {
            if (!IsInitialized) return;
            MpvNative.mpv_set_property_string(_ctx, name, value);
        }

        /// <summary>Vrai si un DVD est en cours de lecture (menu ou film).</summary>
        public bool IsDisc => GetProperty("disc-menu-active") != null;

        /// <summary>Lit une propriété sous forme de texte ; null si elle n'est pas disponible.</summary>
        public string GetProperty(string name)
        {
            if (!IsInitialized) return null;
            IntPtr value = MpvNative.mpv_get_property_string(_ctx, name);
            if (value == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringUTF8(value); }
            finally { MpvNative.mpv_free(value); }
        }

        /// <summary>Runs a command written in input.conf syntax, e.g. "cycle pause".</summary>
        public bool CommandString(string command)
        {
            return IsInitialized && MpvNative.mpv_command_string(_ctx, command) >= 0;
        }

        /// <summary>
        /// Runs a command with separate arguments, e.g. Command("loadfile", path, "replace").
        /// Returns false if mpv refused it.
        /// </summary>
        public bool Command(params string[] args)
        {
            if (!IsInitialized) return false;

            var ptrs = new IntPtr[args.Length + 1];
            try
            {
                for (int i = 0; i < args.Length; i++)
                    ptrs[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
                ptrs[args.Length] = IntPtr.Zero;
                return MpvNative.mpv_command(_ctx, ptrs) >= 0;
            }
            finally
            {
                foreach (var p in ptrs)
                    if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p);
            }
        }

        private void Observe(string name, int format)
        {
            MpvNative.mpv_observe_property(_ctx, 0, name, format);
        }

        private void EventLoop()
        {
            while (_running)
            {
                IntPtr evPtr = MpvNative.mpv_wait_event(_ctx, 1.0);
                if (evPtr == IntPtr.Zero) continue;

                var ev = Marshal.PtrToStructure<MpvNative.MpvEvent>(evPtr);
                switch (ev.EventId)
                {
                    case MpvNative.EventShutdown:
                        _running = false;
                        return;

                    case MpvNative.EventFileLoaded:
                        FileLoaded?.Invoke();
                        break;

                    case MpvNative.EventHook:
                        try { Preloaded?.Invoke(); }
                        finally { MpvNative.mpv_hook_continue(_ctx, Marshal.PtrToStructure<MpvNative.MpvEventHook>(ev.Data).Id); }
                        break;

                    case MpvNative.EventEndFile:
                        if (ev.Data != IntPtr.Zero)
                        {
                            var end = Marshal.PtrToStructure<MpvNative.MpvEventEndFile>(ev.Data);
                            if (end.Reason == MpvNative.EndFileError)
                                PlaybackFailed?.Invoke(end.PlaylistEntryId, FailureText(end.Error));
                        }
                        break;

                    case MpvNative.EventPropertyChange:
                        if (ev.Data != IntPtr.Zero)
                        {
                            var prop = Marshal.PtrToStructure<MpvNative.MpvEventProperty>(ev.Data);
                            var name = Marshal.PtrToStringUTF8(prop.Name);
                            var value = ReadValue(prop);

                            // Les dimensions sont lues par le thread de rendu avant chaque image.
                            // Si l'image les a précédées, elle est redessinée à la bonne taille.
                            if (name == "dwidth" && value is long dw) { Volatile.Write(ref _videoW, (int)dw); RequestRedraw(); }
                            if (name == "dheight" && value is long dh) { Volatile.Write(ref _videoH, (int)dh); RequestRedraw(); }

                            PropertyChanged?.Invoke(name, value);
                        }
                        break;
                }
            }
        }

        private static string FailureText(int error)
        {
            switch (error)
            {
                case MpvNative.ErrorLoadingFailed: return T("fail.loading");
                case MpvNative.ErrorAudioOutput: return T("fail.audio");
                case MpvNative.ErrorNothingToPlay: return T("fail.nothing");
                case MpvNative.ErrorUnknownFormat: return T("fail.format");
                default: return T("fail.other");
            }
        }

        private static object ReadValue(MpvNative.MpvEventProperty prop)
        {
            if (prop.Data == IntPtr.Zero) return null;
            switch (prop.Format)
            {
                case MpvNative.FormatDouble:
                    return BitConverter.Int64BitsToDouble(Marshal.ReadInt64(prop.Data));
                case MpvNative.FormatFlag:
                    return Marshal.ReadInt32(prop.Data) != 0;
                case MpvNative.FormatInt64:
                    return Marshal.ReadInt64(prop.Data);
                case MpvNative.FormatString:
                    return Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(prop.Data));
                default:
                    return null;
            }
        }

        public void Dispose()
        {
            if (_ctx == IntPtr.Zero) return;

            _running = false;
            _frameSignal.Set();
            lock (_frameLock) Monitor.PulseAll(_frameLock);
            MpvNative.mpv_wakeup(_ctx);

            // Ordre important : threads arrêtés, puis contexte de rendu, puis mpv.
            _renderThread?.Join(2000);
            _eventThread?.Join(2000);

            if (_renderCtx != IntPtr.Zero)
            {
                MpvNative.mpv_render_context_free(_renderCtx);
                _renderCtx = IntPtr.Zero;
            }

            lock (_frameLock) FreeFrames();

            MpvNative.mpv_terminate_destroy(_ctx);
            _ctx = IntPtr.Zero;
        }
    }
}
