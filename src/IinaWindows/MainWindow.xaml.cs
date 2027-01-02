using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using IinaWindows.Input;
using IinaWindows.Mpv;
using IinaWindows.Playlist;
using IinaWindows.Settings;
using Microsoft.Win32;
using static IinaWindows.Localization.Lang;

namespace IinaWindows
{
    public partial class MainWindow : Window
    {
        private const double PlaylistWidth = 260;

        private WriteableBitmap _bitmap;
        private int _videoW;
        private int _videoH;
        private int _followingScreen;      // 1 : OnScreenRefresh est appelée à chaque balayage
        private int _idleRefreshes;        // balayages depuis le dernier signe de mpv
        private TimeSpan _lastRefresh;
        private double _refreshPeriod;     // ms
        private bool _drawnSincePath;      // une image est arrivée depuis l'ouverture du fichier
        private int _untilRateCheck;       // balayages avant de vérifier la fréquence de l'écran

        // Aperçus de la barre de progression : une seconde instance mpv dédiée
        private MpvPlayer _thumbs;
        private readonly ConcurrentDictionary<int, BitmapSource> _thumbCache = new ConcurrentDictionary<int, BitmapSource>();

        // Précalcul des miniatures en arrière-plan
        private readonly List<string> _mountedIsos = new List<string>();
        private readonly Dictionary<string, string> _isoDrives = new Dictionary<string, string>();   // lecteur provisoire → ISO
        private bool _dvdMenu;   // un menu de DVD est à l'écran

        private int _prefetchStep = 5;
        private volatile bool _prefetching;
        private double _prefetchDuration;
        private CancellationTokenSource _prefetchCts;
        private readonly ManualResetEventSlim _thumbFrameSignal = new ManualResetEventSlim(false);
        private readonly DispatcherTimer _thumbTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        private volatile int _hoverSecond = -1;   // lue aussi par le précalcul
        private int _requestedSecond = -1;
        private const int ThumbW = 160;
        private const int ThumbH = 90;
        private readonly List<string> _pendingFiles;   // reçus avant que le lecteur soit prêt
        private bool _ready;
        private DateTime _lastOutsideOpen;
        private List<Chapter> _chapters = new List<Chapter>();
        private readonly MpvPlayer _player = new MpvPlayer();
        private readonly AutoSubtitles _autoSubtitles = new AutoSubtitles();
        private readonly AudioCorrection _correction;
        private readonly ObservableCollection<PlaylistEntry> _playlist = new ObservableCollection<PlaylistEntry>();
        private AppSettings _settings;
        private string _activeHwdec = "auto-copy";
        private Dictionary<string, string> _bindings = new Dictionary<string, string>();

        private bool _seekDragging;
        private bool _updatingVolume;
        private bool _fullscreen;
        private WindowState _stateBeforeFullscreen = WindowState.Normal;
        private System.Windows.Rect _windowedBounds;
        private System.Windows.Thickness _videoMarginBeforeFullscreen;
        private System.Windows.CornerRadius _videoRadiusBeforeFullscreen;

        /// <summary>Appelée au tout début de la fermeture, avant l'arrêt de mpv qui peut prendre un moment.</summary>
        public Action ClosingStarted { get; set; }

        public MainWindow(string[] args)
        {
            InitializeComponent();
            _correction = new AudioCorrection(_player);
            SourceInitialized += (_, __) => IinaWindows.Interop.WindowEffects.ApplyMica(this, IinaWindows.Interop.ThemeManager.IsDark);
            SourceInitialized += (_, __) => System.Windows.Interop.HwndSource.FromHwnd(
                new System.Windows.Interop.WindowInteropHelper(this).Handle).AddHook(WindowProc);
            IinaWindows.Interop.ThemeManager.ThemeChanged += () => IinaWindows.Interop.WindowEffects.ApplyMica(this, IinaWindows.Interop.ThemeManager.IsDark);
            _pendingFiles = new List<string>(args ?? Array.Empty<string>());
            PlaylistBox.ItemsSource = _playlist;
            // Au retour d'un dialogue, l'élément qui avait le focus a pu être masqué avec la barre :
            // sans élément actif, plus aucune touche n'arriverait. Différé, car Windows rend le focus après.
            Activated += (_, __) => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (IsActive && Keyboard.FocusedElement == null) Focus();
            }), DispatcherPriority.Input);
            _noticeTimer.Tick += (_, __) => HideNotice();
            _idleTimer.Tick += (_, __) => HideControlsIfIdle();
            InitializeOsd();

            _settings = AppSettings.Load();
            UpdateRecentsButton();
            Width = _settings.WindowWidth;
            Height = _settings.WindowHeight;
            Topmost = _settings.AlwaysOnTop;
            ApplyPlaylistVisibility();
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                _player.PropertyChanged += (name, value) => Dispatcher.BeginInvoke(new Action(() => OnPropertyChanged(name, value)));

                _player.FrameReady += OnFrameReady;
                _displaySizeTimer.Tick += (_, __) => UpdateDisplaySize();
                DpiChanged += (_, __) => _displaySizeTimer.Start();   // autre écran, autre échelle
                UpdateDisplaySize();
                _player.FileLoaded += () => Dispatcher.BeginInvoke(new Action(() =>
                {
                    _outputCheckedUntil = DateTime.UtcNow.AddSeconds(3);
                    RememberFile();
                    // Sur un DVD, c'est le menu du disque qui choisit la langue.
                    if (!_player.IsDisc) AudioPreference.Apply(_player, _settings.AudioLanguage, force: false);
                    UpdateAutoSubtitles();
                }));

                // Avant le premier son : sinon la correction changerait de fréquence en route, avec une coupure.
                _player.Preloaded += () => _correction.SetRate(AudioCorrection.RateOf(_player.GetProperty("track-list")));
                _player.Preloaded += StartReplayed;

                _player.PlaybackFailed += (id, reason) => Dispatcher.BeginInvoke(new Action(() => OnPlaybackFailed(id, reason)));

                _activeHwdec = _settings.HardwareDecoding ? "auto-copy" : "no";
                _player.Initialize(_activeHwdec);

                _thumbs = new MpvPlayer();
                _thumbs.FrameReady += () =>
                {
                    _thumbFrameSignal.Set();
                    Dispatcher.BeginInvoke(new Action(OnThumbFrame));
                };
                _thumbs.InitializeThumbnail(ThumbW, ThumbH);
                _thumbTimer.Tick += (_, __) => { _thumbTimer.Stop(); RequestThumb(); };
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message + "\n\n" + T("error.mpv.missing"),
                                "wiina", MessageBoxButton.OK, MessageBoxImage.Error);
                Close();
                return;
            }

            _player.SetProperty("volume", _settings.Volume.ToString(CultureInfo.InvariantCulture));
            ApplyScreenshotDirectory();
            ApplyPlayerSettings();
            if (_settings.StartMuted) _player.SetProperty("mute", "yes");
            _bindings = BuildBindings();

            _ready = true;
            if (_pendingFiles.Count == 0) return;
            _lastOutsideOpen = DateTime.UtcNow;
            OpenAll(_pendingFiles, append: false);
            _lastOutsideOpen = DateTime.UtcNow;   // monter un ISO a pu prendre plusieurs secondes
            _pendingFiles.Clear();
        }

        /// <summary>
        /// Un autre lancement de wiina confie ses fichiers à cette fenêtre. L'Explorateur lance un wiina par fichier
        /// sélectionné : ceux qui arrivent coup sur coup vont donc à la suite, sans remplacer le premier.
        /// </summary>
        public void OpenFromOutside(string[] files)
        {
            if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
            Activate();
            if (files.Length == 0) return;

            if (!_ready)
            {
                _pendingFiles.AddRange(files);
                return;
            }
            bool sameSelection = DateTime.UtcNow - _lastOutsideOpen < TimeSpan.FromSeconds(2);
            OpenAll(files, append: sameSelection);
            _lastOutsideOpen = DateTime.UtcNow;
        }

        /// <summary>
        /// Ouvre des fichiers à la suite ; ceux qui n'existent pas sont signalés. Les images sont écartées, sans rien
        /// dire si elles accompagnent autre chose, comme la pochette d'un album sélectionné en entier.
        /// </summary>
        private void OpenAll(IEnumerable<string> paths, bool append)
        {
            var all = paths.ToList();
            var playable = all.Where(x => Directory.Exists(x) || !PlaylistFile.IsImage(x)).ToList();
            if (playable.Count == 0 && all.Count > 0) ShowNotice(PlaylistEntry.NameFor(all[0], ""), T("fail.image"));

            foreach (string path in playable)
            {
                if (!File.Exists(path) && !Directory.Exists(path))
                {
                    ShowNotice(PlaylistEntry.NameFor(path, ""), T("fail.notfound"));
                    continue;
                }
                LoadFile(path, append);
                append = true;
            }
        }

        /// <summary>
        /// Un input.conf dans le dossier des réglages prime (avancé), sinon les raccourcis
        /// personnalisés des préférences, sinon les raccourcis par défaut.
        /// </summary>
        private Dictionary<string, string> BuildBindings()
        {
            string userConf = Path.Combine(AppSettings.FolderPath, "input.conf");
            if (File.Exists(userConf))
                return InputConfig.Parse(File.ReadAllLines(userConf));

            if (_settings.KeyBindings != null && _settings.KeyBindings.Count > 0)
                return new Dictionary<string, string>(_settings.KeyBindings);

            return DefaultBindings.Map();
        }

        private void OnPropertyChanged(string name, object value)
        {
            switch (name)
            {
                case "path":
                    SyncPlaylist(selectCurrent: true);
                    if (!(value is string path) || path.Length == 0) break;
                    _drawnSincePath = false;
                    _openedPath = path;
                    _openedPosition = 0;
                    _audioOpened = null;
                    // La seconde instance suit le fichier courant, quel que soit son mode d'ouverture.
                    if (!_music) LoadThumbs(path, null);
                    break;

                case "track-list":
                    if (value is string trackList) UpdateMusicMode(trackList);
                    break;

                case "idle-active":
                    if (!(value is bool idle && idle)) break;
                    // Playlist vidée : plus rien à montrer.
                    SetMusicMode(false);
                    _bitmap = null;
                    VideoImage.Source = null;
                    UpdateMediaState();
                    break;

                case "audio-device-list":
                    if (_ready) ApplyAudioDevice();   // avant, les réglages s'en chargent
                    if (_preferences != null) _preferences.AudioOutputs = AudioOutput.Parse(_player.GetProperty("audio-device-list"));
                    break;

                case "audio-params/samplerate":
                    // Le format du fichier annonce parfois autre chose que ce qui en sort (HE-AAC).
                    if (value is long rate) _correction.SetRate((int)rate);
                    break;

                case "metadata":
                    UpdateMusicTexts();
                    UpdateMediaInfo();
                    break;

                case "disc-menu-active":
                    _dvdMenu = value is bool inMenu && inMenu;
                    DvdMenuButton.Visibility = value is bool ? Visibility.Visible : Visibility.Collapsed;
                    UpdateChapters();
                    SeekSlider.IsHitTestVisible = !_dvdMenu;   // un menu n'a pas de position à choisir
                    if (_dvdMenu) ThumbPopup.IsOpen = false;
                    break;

                case "current-edition":
                    // Le DVD passe d'un titre à l'autre (menu, film, bonus) : les aperçus doivent suivre.
                    if (value is long title && _player.IsDisc)
                    {
                        LoadThumbs(_player.GetProperty("path"), title.ToString(CultureInfo.InvariantCulture));
                        if (double.TryParse(_player.GetProperty("duration"), NumberStyles.Float, CultureInfo.InvariantCulture, out double length))
                            OnPropertyChanged("duration", length);
                    }
                    break;

                case "time-pos":
                    if (value is double pos)
                    {
                        // Privé de son, un morceau saute à sa fin : ce n'est pas là qu'il faudra reprendre.
                        if (Math.Abs(pos - _openedPosition) < 1 || (_player.GetProperty("aid") != "no" && _player.GetProperty("eof-reached") != "yes"))
                            _openedPosition = pos;
                        TimeText.Text = FormatTime(pos);
                        if (!_seekDragging) SeekSlider.Value = pos;
                        UpdateOsdPosition(pos);
                        UpdateMiniPosition(pos);
                        NoteRecentPosition(pos);
                    }
                    break;

                case "duration":
                    if (value is double dur && dur > 0)
                    {
                        DurationText.Text = FormatTime(dur);
                        TimeText.MinWidth = TextWidth(TimeText, DurationText.Text);   // la barre ne bouge plus à 10:00 ou à 1:00:00
                        SeekSlider.Maximum = dur;
                        UpdateChapters();
                        if (Math.Abs(dur - _prefetchDuration) > 0.5)
                        {
                            _prefetchDuration = dur;
                            StartPrefetch();
                        }
                    }
                    break;

                case "pause":
                    bool isPaused = value is bool paused && paused;
                    PlayIcon.Data = (System.Windows.Media.Geometry)FindResource(isPaused ? "IconPlay" : "IconPause");
                    PipPlayIcon.Text = MiniPlayIcon.Text = isPaused ? "\uE768" : "\uE769";
                    // À la fin du dernier fichier, mpv se met en pause une fois le son terminé.
                    bool ended = isPaused && _player.GetProperty("eof-reached") == "yes";
                    _userPaused = isPaused && !ended;
                    if (ended) PlayNextEpisode();
                    UpdateMediaState();
                    break;

                case "volume":
                    if (value is double vol)
                    {
                        _updatingVolume = true;
                        VolumeSlider.Value = vol;
                        _updatingVolume = false;
                    }
                    break;

                case "playlist-pos":
                    SyncPlaylist(selectCurrent: true);
                    UpdateMiniButtons();
                    UpdateMediaState();
                    break;

                case "playlist-count":
                    SyncPlaylist();
                    UpdateMiniButtons();
                    UpdateMediaState();
                    break;

                case "chapter-list":
                    ChaptersPopup.IsOpen = false;   // il montre encore l'ancienne liste
                    _chapters = Chapter.Parse(value as string);
                    UpdateChapters();
                    break;

                case "core-idle":
                case "vid":
                    UpdatePowerGuard();
                    break;

                case "aid":
                    UpdateAutoSubtitles();
                    break;

                case "dwidth":
                case "dheight":
                    // Les deux ensemble : la largeur d'un film avec la hauteur de la pochette d'avant fausserait le PiP.
                    if (!int.TryParse(_player.GetProperty("dwidth"), out int w) || !int.TryParse(_player.GetProperty("dheight"), out int h)) break;
                    _videoW = w;
                    _videoH = h;
                    OnVideoSizeChanged();
                    break;

                case "video-params":
                    if (value is string source) UpdateVideoSource(source);
                    break;

                case "media-title":
                    Title = string.IsNullOrEmpty(value as string) ? "wiina" : value + " - wiina";
                    UpdateMusicTexts();
                    UpdateMediaInfo();
                    break;
            }
        }

        /// <summary>Pas de mise en veille tant que la lecture avance ; en pause ou à la fin, Windows reprend la main.</summary>
        private void UpdatePowerGuard()
        {
            bool playing = _player.GetProperty("core-idle") == "no";
            bool video = _player.GetProperty("current-tracks/video/albumart") == "no";   // une pochette n'est pas une vidéo
            IinaWindows.Interop.PowerGuard.Update(playing, video);
        }

        /// <summary>Largeur que prendrait un texte dans ce bloc, sans l'y afficher.</summary>
        private static double TextWidth(System.Windows.Controls.TextBlock block, string text)
        {
            var probe = new System.Windows.Controls.TextBlock { Text = text, FontFamily = block.FontFamily, FontSize = block.FontSize };
            System.Windows.Documents.Typography.SetNumeralAlignment(probe, FontNumeralAlignment.Tabular);
            probe.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            return Math.Ceiling(probe.DesiredSize.Width);
        }

        private static string FormatTime(double seconds)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        }

        // ---- Video ----

        /// <summary>La vidéo suivante peut avoir un autre format : la petite fenêtre s'y adapte.</summary>
        private void OnVideoSizeChanged()
        {
            if (_music) LayoutMusic();
            else if (_pip && _videoW > 0 && _videoH > 0) ResizePip(_pipResized ? Width : PipWidth, keepCorner: true);
        }

        private readonly DispatcherTimer _displaySizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };

        /// <summary>
        /// La place de la vidéo a changé. Pendant qu'on étire la fenêtre, l'image en cours est simplement étirée ;
        /// mpv la redessine à la bonne taille dès que ça s'arrête.
        /// </summary>
        private void VideoHost_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            _displaySizeTimer.Stop();
            _displaySizeTimer.Start();
            LayoutMusic();
        }

        private void UpdateDisplaySize()
        {
            _displaySizeTimer.Stop();
            var dpi = VisualTreeHelper.GetDpi(this);
            _player.SetDisplaySize((int)Math.Round(VideoHost.ActualWidth * dpi.DpiScaleX), (int)Math.Round(VideoHost.ActualHeight * dpi.DpiScaleY));
        }

        /// <summary>
        /// Appelée depuis le thread de rendu de mpv. L'affichage suit ensuite l'écran, balayage par balayage,
        /// jusqu'à ce que mpv n'envoie plus rien.
        /// </summary>
        private void OnFrameReady()
        {
            Volatile.Write(ref _idleRefreshes, 0);
            if (Interlocked.Exchange(ref _followingScreen, 1) == 0)
                Dispatcher.BeginInvoke(new Action(FollowScreen), DispatcherPriority.Send);
        }

        private void FollowScreen()
        {
            _lastRefresh = TimeSpan.MinValue;
            UpdateRefreshRate();
            CompositionTarget.Rendering += OnScreenRefresh;
        }

        private void UpdateRefreshRate()
        {
            _untilRateCheck = 120;
            double rate = Interop.ScreenClock.RefreshRate;
            if (Math.Abs(1000 / rate - _refreshPeriod) < 0.001) return;
            _refreshPeriod = 1000 / rate;
            _player.SetProperty("display-fps-override", rate.ToString(CultureInfo.InvariantCulture));
        }

        private void OnScreenRefresh(object sender, EventArgs e)
        {
            var now = ((RenderingEventArgs)e).RenderingTime;
            if (now == _lastRefresh) return;   // WPF se répète parfois dans un même balayage

            // Un balayage manqué est rattrapé, pour que l'image ne prenne pas de retard sur le son.
            int refreshes = _lastRefresh == TimeSpan.MinValue ? 1 : Math.Clamp((int)Math.Round((now - _lastRefresh).TotalMilliseconds / _refreshPeriod), 1, 3);
            _lastRefresh = now;

            // Un portable qu'on branche peut passer de 60 à 120 Hz en plein film.
            if (--_untilRateCheck <= 0) UpdateRefreshRate();

            if (_player.Advance(refreshes)) RenderFrame();
            else if (_bitmap != null) KeepScreenClock();

            if (Interlocked.Increment(ref _idleRefreshes) < 60) return;
            CompositionTarget.Rendering -= OnScreenRefresh;
            Volatile.Write(ref _followingScreen, 0);
        }

        /// <summary>
        /// Quand rien ne change à l'écran, WPF saute des balayages, et l'image suivante arrive en retard :
        /// un film à 24 images par seconde saccade. Un pixel déclaré modifié suffit à l'éviter.
        /// </summary>
        private void KeepScreenClock()
        {
            _bitmap.Lock();
            _bitmap.AddDirtyRect(new Int32Rect(0, 0, 1, 1));
            _bitmap.Unlock();
        }

        /// <summary>Copie l'image à montrer dans le bitmap affiché (thread de l'interface).</summary>
        private void RenderFrame()
        {
            if (!_player.TryGetFrameSize(out int width, out int height)) return;
            if (_bitmap == null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
            {
                _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
                VideoImage.Source = _bitmap;
            }

            _bitmap.Lock();
            try
            {
                if (_player.CopyFrame(_bitmap.BackBuffer, _bitmap.BackBufferStride,
                                      _bitmap.PixelWidth, _bitmap.PixelHeight))
                {
                    _bitmap.AddDirtyRect(new Int32Rect(0, 0, _bitmap.PixelWidth, _bitmap.PixelHeight));
                }
            }
            finally
            {
                _bitmap.Unlock();
            }
            _drawnSincePath = true;
            if (_music && _hasCover) OnCoverDrawn();
        }

        // ---- Keyboard ----

        // Dans un menu de DVD, les flèches et Entrée servent à choisir (commande discnav de mpv).
        private static readonly Dictionary<string, string> DvdNavKeys = new Dictionary<string, string>
        {
            { "UP", "discnav up" }, { "DOWN", "discnav down" },
            { "LEFT", "discnav left" }, { "RIGHT", "discnav right" },
            { "ENTER", "discnav select" }
        };

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            string canonical = InputConfig.FromKeyEvent(key, Keyboard.Modifiers);
            if (canonical != null && _dvdMenu && DvdNavKeys.TryGetValue(canonical, out var navCommand))
            {
                e.Handled = true;
                RunCommand(navCommand);
                return;
            }
            if (canonical == "Ctrl+m" && _player.IsDisc)
            {
                e.Handled = true;
                RunCommand("discnav menu");
                return;
            }
            if (canonical == null || !_bindings.TryGetValue(canonical, out var command)) return;

            e.Handled = true;
            RunCommand(command);
        }

        private void RunCommand(string command)
        {
            switch (command)
            {
                case "app:open":
                    OpenFiles();
                    break;
                case "app:exit-fullscreen":
                case "set fullscreen no":
                    if (IsMenuOpen) CloseMenus();
                    else if (_pip) SetPip(false);
                    else if (_fullscreen) SetFullscreen(false);
                    break;
                case "app:pip":
                    SetPip(!_pip);
                    break;
                case "set fullscreen yes":
                    if (!_fullscreen) SetFullscreen(true);
                    break;
                case "app:quit":
                case "quit":
                case "quit-watch-later":   // la position est retenue à la fermeture, selon les préférences
                    Close();
                    break;
                case "app:toggle-playlist":
                    TogglePlaylist();
                    break;
                case "app:preferences":
                    OpenPreferences();
                    break;
                case "cycle fullscreen":
                    SetFullscreen(!_fullscreen);
                    break;
                case "cycle ontop":
                    Topmost = !Topmost;
                    _settings.AlwaysOnTop = Topmost;
                    ShowOsd(Topmost ? Glyph.Pin : Glyph.Unpin, T(Topmost ? "osd.ontop.on" : "osd.ontop.off"));
                    break;
                case "playlist-next":
                case "playlist-prev":
                    SwitchFile(() => _player.CommandString(command));
                    break;
                case "screenshot video" when _hdrFilter != "" && _player.GetProperty("sub-visibility") == "yes":
                    ScreenshotHdrWithoutSubtitles(command);
                    break;
                default:
                    if (TryChangePictureLevel(command)) break;
                    // mpv dessinerait son propre message, en anglais. Sauf un texte demandé exprès dans un input.conf.
                    bool ownText = command.StartsWith("show-text", StringComparison.Ordinal);
                    bool done = _player.CommandString(ownText ? command : "no-osd " + command);
                    ShowOsdFor(command, done);
                    if (command.Contains("sub") || command.Contains("sid")) RefreshHdrFrame();
                    break;
            }
        }

        private void UpdateAutoSubtitles() =>
            _autoSubtitles.Update(_player, AutoSubtitles.TargetLanguage(_settings.SubtitleLanguage), _settings.AutoSubtitles);

        // ---- Fichiers illisibles ----

        private readonly DispatcherTimer _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
        private int _noticeCount;

        private bool _exclusive;                    // le son passe en mode exclusif
        private string _device = "auto";            // sortie demandée à mpv
        private string _deviceMissing;              // celle qu'on a signalée absente
        private bool _retryOutput;                  // on vient de la quitter : la piste audio est à rouvrir si mpv l'a retirée
        private DateTime _outputCheckedUntil;       // jusque-là, une piste audio retirée l'a été par mpv
        private long _replayedId;                   // morceau relancé après un échec de la sortie audio
        private volatile Tuple<string, double> _replayed;   // son chemin, et où il en était
        private DateTime _replayedAt;
        private string _openedPath;                 // fichier en cours ; mpv, lui, peut déjà être passé au suivant
        private double _openedPosition;             // où il en est
        private bool _userPaused;                   // en pause, et pas par mpv à la fin du dernier fichier
        private string _audioOpened;                // sa piste audio, une fois choisie

        private void SetExclusiveAudio(bool on)
        {
            if (on == _exclusive) return;
            _exclusive = on;
            _outputCheckedUntil = DateTime.UtcNow.AddSeconds(3);
            _player.SetProperty("audio-exclusive", on ? "yes" : "no");
            _correction.SetExclusive(on);
        }

        /// <summary>La sortie choisie dans les préférences ; celle de Windows tant qu'elle n'est pas branchée.</summary>
        private void ApplyAudioDevice()
        {
            string chosen = _settings.AudioDevice;
            if (!string.IsNullOrEmpty(chosen) && !IsPluggedIn(chosen))
            {
                LeaveAudioDevice();
                return;
            }
            _deviceMissing = null;
            string device = string.IsNullOrEmpty(chosen) ? "auto" : chosen;
            if (device == _device) return;
            SetAudioDevice(device);
            SetExclusiveAudio(_settings.ExclusiveAudio);   // l'autre sortie a pu le refuser
        }

        private bool IsPluggedIn(string device) =>
            device == "auto" || AudioOutput.Parse(_player.GetProperty("audio-device-list")).Any(x => x.Id == device);

        private void SetAudioDevice(string device)
        {
            if (device == _device) return;
            _device = device;
            _outputCheckedUntil = DateTime.UtcNow.AddSeconds(3);
            _player.SetProperty("audio-device", device);
        }

        private void LeaveAudioDevice()
        {
            if (_deviceMissing != _settings.AudioDevice) ShowMessage(T("output.missing", _settings.AudioDeviceName));
            _deviceMissing = _settings.AudioDevice;
            _retryOutput = _device != "auto";
            SetAudioDevice("auto");
        }

        /// <summary>Le son ne s'ouvre pas : essaie autrement, sans toucher aux réglages. False s'il n'y a plus rien à essayer.</summary>
        private bool TryOtherOutput()
        {
            if (_device == "auto" && _retryOutput)
            {
                _retryOutput = false;   // débranchée en route : la piste a été retirée juste avant qu'on change de sortie
                return true;
            }
            if (IsPluggedIn(_device) && LeaveExclusiveAudio()) return true;
            if (_device == "auto") return false;
            LeaveAudioDevice();
            _retryOutput = false;   // c'est ce qu'on fait
            return true;
        }

        /// <summary>La carte son est prise, ou refuse ce format : on repasse par Windows, sans toucher au réglage.</summary>
        private bool LeaveExclusiveAudio()
        {
            if (!_exclusive) return false;
            SetExclusiveAudio(false);
            ShowMessage(T("exclusive.failed"));
            return true;
        }

        /// <summary>
        /// Quand le son ne s'ouvre pas mais qu'il y a une image, même une pochette, mpv retire la piste audio sans
        /// erreur : le film continue muet, et une chanson passe aussitôt à la suivante.
        /// </summary>
        private void CheckAudioOutput(string audioSelected, bool imageSelected)
        {
            if (audioSelected != null) _audioOpened = audioSelected;
            if (audioSelected != null || !imageSelected || _audioOpened == null) return;
            if (DateTime.UtcNow > _outputCheckedUntil && IsPluggedIn(_device)) return;

            string track = _audioOpened;
            _audioOpened = null;
            if (_music && _openedPath != _replayed?.Item1 && JustReplayed()) return;
            if (!TryOtherOutput()) return;
            int index = PlaylistFiles().IndexOf(_openedPath);
            if (_music && index >= 0) Replay(index);
            else _player.SetProperty("aid", track);
        }

        /// <summary>Rouvre ce morceau là où il en était, en pause s'il l'était.</summary>
        private void Replay(int index)
        {
            SyncPlaylist();
            string path = PlaylistFiles()[index];
            _replayedId = _playlist[index].Id;
            _replayedAt = DateTime.UtcNow;
            _replayed = Tuple.Create(path, path == _openedPath ? _openedPosition : 0);
            _player.Command("playlist-play-index", index.ToString(CultureInfo.InvariantCulture));
            if (!_userPaused) _player.SetProperty("pause", "no");   // muet, le dernier morceau a pu finir aussitôt
        }

        /// <summary>Sur le thread de mpv, avant la lecture du fichier.</summary>
        private void StartReplayed()
        {
            var replayed = _replayed;
            if (replayed == null || replayed.Item2 < 1 || _player.GetProperty("path") != replayed.Item1) return;
            _replayed = Tuple.Create(replayed.Item1, 0.0);
            _player.SetProperty("file-local-options/start", replayed.Item2.ToString("0.###", CultureInfo.InvariantCulture));
        }

        /// <summary>Le temps de réagir, mpv a pu essayer aussi les morceaux suivants : on y reviendra normalement.</summary>
        private bool JustReplayed() => DateTime.UtcNow - _replayedAt < TimeSpan.FromSeconds(2);

        private void OnPlaybackFailed(long entryId, string reason)
        {
            int index = _playlist.ToList().FindIndex(x => x.Id == entryId);
            if (reason == T("fail.audio"))
            {
                if (entryId != _replayedId && JustReplayed()) return;
                if (index >= 0 && TryOtherOutput())
                {
                    Replay(index);
                    return;
                }
            }
            ShowNotice(index < 0 ? null : _playlist[index].DisplayName, reason);
        }

        /// <summary>Signale un fichier illisible sur la vidéo ; plusieurs échecs rapprochés sont regroupés.</summary>
        private void ShowNotice(string name, string reason)
        {
            _noticeCount++;
            string text = name == null ? T("fail.unnamed", reason) : T("fail.file", name, reason);
            if (_noticeCount == 2) text += "\n" + T("fail.another");
            else if (_noticeCount > 2) text += "\n" + T("fail.others", _noticeCount - 1);

            ShowMessage(text);
        }

        private void ShowMessage(string text)
        {
            NoticeText.Text = text;
            NoticeBadge.Visibility = Visibility.Visible;
            _noticeTimer.Stop();
            _noticeTimer.Start();
        }

        private void HideNotice()
        {
            _noticeTimer.Stop();
            _noticeCount = 0;
            NoticeBadge.Visibility = Visibility.Collapsed;
        }

        // ---- Volume à la molette ----

        private int _wheelDelta;

        /// <summary>Molette sur la vidéo : 2 % de volume par cran, comme mpv.</summary>
        private void VideoArea_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            e.Handled = true;
            // Les pavés tactiles envoient des fractions de cran : on les cumule, sans mélanger les deux sens.
            if (Math.Sign(e.Delta) != Math.Sign(_wheelDelta)) _wheelDelta = 0;
            _wheelDelta += e.Delta;
            int notches = _wheelDelta / Mouse.MouseWheelDeltaForOneLine;
            if (notches == 0) return;

            _wheelDelta -= notches * Mouse.MouseWheelDeltaForOneLine;
            RunCommand("add volume " + (2 * notches).ToString(CultureInfo.InvariantCulture));
        }

        // ---- Mouse / buttons ----

        private void PlayButton_Click(object sender, RoutedEventArgs e) => RunCommand("cycle pause");

        private void OpenButton_Click(object sender, RoutedEventArgs e) => OpenFiles();


        private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void MaximizeButton_Click(object sender, RoutedEventArgs e) =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

        private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

        /// <summary>Déplace la fenêtre quand on saisit une zone non interactive (sans titre à glisser).</summary>
        private void DragArea_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_fullscreen || e.ButtonState != MouseButtonState.Pressed || IsInteractive(e.OriginalSource as DependencyObject)) return;
            DragMove();
        }

        private static bool IsInteractive(DependencyObject d)
        {
            while (d != null)
            {
                if (d is System.Windows.Controls.Primitives.ButtonBase
                    || d is System.Windows.Controls.Slider
                    || d is System.Windows.Controls.Primitives.Thumb
                    || d is System.Windows.Controls.ListBoxItem)
                    return true;
                d = System.Windows.Media.VisualTreeHelper.GetParent(d);
            }
            return false;
        }

        /// <summary>Ferme les menus de la barre : ils ne suivent pas la fenêtre quand elle change de taille.</summary>
        private void CloseMenus()
        {
            TracksPopup.IsOpen = false;
            ChaptersPopup.IsOpen = false;
            RecentsPopup.IsOpen = false;
        }

        private bool IsMenuOpen => TracksPopup.IsOpen || ChaptersPopup.IsOpen || RecentsPopup.IsOpen;

        // ---- Chapitres ----

        private DateTime _chaptersClosedAt;

        private void ChaptersPopup_Closed(object sender, EventArgs e) => _chaptersClosedAt = DateTime.UtcNow;

        /// <summary>Met à jour les repères sur la barre et le bouton, présent seulement s'il y a un choix à faire.</summary>
        private void UpdateChapters()
        {
            bool several = _chapters.Count > 1 && !_dvdMenu;
            ChapterMarks.Show(several ? _chapters.Select(c => c.Time).ToArray() : Array.Empty<double>(), SeekSlider.Maximum);
            ChaptersButton.Visibility = several ? Visibility.Visible : Visibility.Collapsed;
            if (!several) ChaptersPopup.IsOpen = false;
        }

        private void ChaptersButton_Click(object sender, RoutedEventArgs e)
        {
            if ((DateTime.UtcNow - _chaptersClosedAt).TotalMilliseconds < 250) return;   // voir TracksButton_Click

            ChaptersPanel.Children.Clear();
            AddTrackHeader(ChaptersPanel, T("chapters"));
            int.TryParse(_player.GetProperty("chapter"), out int current);
            FrameworkElement currentRow = null;
            for (int i = 0; i < _chapters.Count; i++)
            {
                string index = i.ToString(CultureInfo.InvariantCulture);
                var row = AddTrackRow(ChaptersPanel, ChaptersPopup, _chapters[i].Name, FormatTime(_chapters[i].Time), i == current,
                                      () => _player.SetProperty("chapter", index));
                if (i == current) currentRow = row;
            }
            ChaptersPopup.IsOpen = true;
            if (currentRow != null) Dispatcher.BeginInvoke(new Action(currentRow.BringIntoView), DispatcherPriority.Loaded);
        }

        // ---- Menu des pistes audio et sous-titres ----

        private DateTime _tracksClosedAt;

        private void TracksPopup_Closed(object sender, EventArgs e) => _tracksClosedAt = DateTime.UtcNow;

        // Sans cela, un clic dans le menu remonterait à la barre et déplacerait la fenêtre.
        private void TracksPopup_MouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

        private void TracksButton_Click(object sender, RoutedEventArgs e)
        {
            // Le clic sur le bouton vient déjà de fermer le menu : ne pas le rouvrir aussitôt.
            if ((DateTime.UtcNow - _tracksClosedAt).TotalMilliseconds < 250) return;

            BuildTracksMenu();
            TracksPopup.IsOpen = true;
        }

        private void BuildTracksMenu()
        {
            var tracks = MediaTrack.ReadAll(_player);
            var audio = tracks.Where(t => t.Type == "audio").ToList();
            var subs = tracks.Where(t => t.Type == "sub").ToList();
            TracksPanel.Children.Clear();

            AddTrackHeader(TracksPanel, T("tracks.audio"));
            if (audio.Count == 0) AddTrackRow(TracksPanel, TracksPopup, T("tracks.noaudio"), "", false, null);
            foreach (var track in audio)
                AddTrackRow(TracksPanel, TracksPopup, track.Name, track.Details, track.Selected, () => _player.SetProperty("aid", track.Id));

            // Seulement une fois qu'un plugin a été choisi dans les préférences.
            if (!string.IsNullOrEmpty(_settings.AudioPluginPath) && AudioPlugin.IsAvailable)
            {
                bool on = _settings.AudioPluginEnabled;
                AddTrackHeader(TracksPanel, T("vst.effect"));
                bool free = _pluginRun == null;   // sinon ses réglages sont ouverts
                AddTrackRow(TracksPanel, TracksPopup, T("vst.none"), "", !on, free ? () => EnableAudioPlugin(false) : null);
                AddTrackRow(TracksPanel, TracksPopup, AudioPlugin.NameOf(_settings.AudioPluginPath), "", on,
                            free ? () => EnableAudioPlugin(true) : null);
                if (_pluginMeasuring) AddTrackRow(TracksPanel, TracksPopup, T("vst.saving"), "", false, null);
                else if (on) AddTrackRow(TracksPanel, TracksPopup, T("pref.vst.settings"), "", false, OpenPluginSettings);
            }

            AddTrackHeader(TracksPanel, T("tracks.subs"));
            AddTrackRow(TracksPanel, TracksPopup, T("tracks.off"), "", !subs.Any(t => t.Selected), () =>
            {
                _player.SetProperty("sid", "no");
                RefreshHdrFrame();
            });
            foreach (var track in subs)
                AddTrackRow(TracksPanel, TracksPopup, track.Name, track.Details, track.Selected, () =>
                {
                    _player.SetProperty("sid", track.Id);
                    _player.SetProperty("sub-visibility", "yes");   // au cas où V les aurait masqués
                    RefreshHdrFrame();
                });
            AddTrackRow(TracksPanel, TracksPopup, T("tracks.load"), "", false, OpenSubtitleFile);
        }

        private static void AddTrackHeader(System.Windows.Controls.Panel panel, string text)
        {
            var header = new System.Windows.Controls.TextBlock
            {
                Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 6, 8, 4)
            };
            header.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "MutedBrush");
            panel.Children.Add(header);
        }

        /// <summary>Une ligne du menu : coche si active, nom, précisions à droite. Sans action, la ligne est inerte.</summary>
        private static FrameworkElement AddTrackRow(System.Windows.Controls.Panel panel, System.Windows.Controls.Primitives.Popup popup,
                                                    string name, string details, bool selected, Action action)
        {
            var row = new System.Windows.Controls.DockPanel();

            var check = new System.Windows.Controls.TextBlock { Text = selected ? "\uE73E" : "", Width = 22 };
            check.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            check.FontSize = 12;
            check.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(check);

            var info = new System.Windows.Controls.TextBlock
            {
                Text = details, FontSize = 12, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
            };
            info.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "MutedBrush");
            System.Windows.Controls.DockPanel.SetDock(info, System.Windows.Controls.Dock.Right);
            row.Children.Add(info);

            row.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
            });

            // Largeur fixe : le modèle des boutons centre son contenu, on veut du texte aligné à gauche.
            row.Width = 272;
            var button = new System.Windows.Controls.Button
            {
                Content = row, Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0),
                Focusable = false, IsEnabled = action != null, ToolTip = name.Length > 28 ? name : null
            };
            System.Windows.Automation.AutomationProperties.SetName(button, selected ? T("tracks.active", name) : name);
            button.Click += (_, __) =>
            {
                popup.IsOpen = false;
                action?.Invoke();
            };
            panel.Children.Add(button);
            return button;
        }

        private void OpenSubtitleFile()
        {
            var dialog = new OpenFileDialog
            {
                Filter = T("filter.subs") + "|*.srt;*.ass;*.ssa;*.vtt;*.sub;*.sup|" + T("filter.all") + "|*.*"
            };
            if (dialog.ShowDialog(this) == true)
                _player.Command("sub-add", dialog.FileName, "select");
                RefreshHdrFrame();
        }

        private void PreferencesButton_Click(object sender, RoutedEventArgs e) => OpenPreferences();

        private void FullscreenButton_Click(object sender, RoutedEventArgs e) => SetFullscreen(!_fullscreen);

        // Double-clic sur la vidéo : bascule plein écran (comme IINA)
        private void VideoArea_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                if (_pip) SetPip(false);
                else SetFullscreen(!_fullscreen);
                e.Handled = true;
            }
            else if (_pip)
            {
                DragMove();   // la petite fenêtre se déplace en la saisissant n'importe où
                e.Handled = true;
            }
            else if (_dvdMenu)
            {
                SendMouseToDvd("mouse-click", e);
                e.Handled = true;
            }
        }

        private void VideoArea_MouseMove(object sender, MouseEventArgs e)
        {
            if (_dvdMenu) SendMouseToDvd("mouse-move", e);
        }

        /// <summary>Transmet la souris au menu du DVD, en fraction de l'image (0 à 1).</summary>
        private void SendMouseToDvd(string action, MouseEventArgs e)
        {
            if (VideoImage.ActualWidth <= 0 || VideoImage.ActualHeight <= 0) return;
            var point = e.GetPosition(VideoImage);
            double x = point.X / VideoImage.ActualWidth, y = point.Y / VideoImage.ActualHeight;
            if (x < 0 || x > 1 || y < 0 || y > 1) return;
            _player.Command("discnav", action, x.ToString("0.####", CultureInfo.InvariantCulture), y.ToString("0.####", CultureInfo.InvariantCulture));
        }

        private void DvdMenuButton_Click(object sender, RoutedEventArgs e) => RunCommand("discnav menu");

        // ---- Aperçus au survol de la barre de progression ----

        private void SeekSlider_MouseMove(object sender, MouseEventArgs e)
        {
            if (_thumbs == null || !_thumbs.IsInitialized || SeekSlider.ActualWidth <= 0 || SeekSlider.Maximum <= 0)
                return;

            double x = e.GetPosition(SeekSlider).X;
            int second = (int)ChapterMarks.ToTime(x, SeekSlider.Maximum, SeekSlider.ActualWidth);

            ThumbTime.Text = FormatTime(second);
            var chapter = _chapters.Count > 1 ? Chapter.At(_chapters, second) : null;
            ThumbChapter.Text = chapter?.Name ?? "";
            ThumbChapter.Visibility = chapter == null ? Visibility.Collapsed : Visibility.Visible;
            // Le popup est centré sur la souris ; sans miniature, il est plus étroit.
            var bubble = (FrameworkElement)ThumbPopup.Child;
            bubble.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            ThumbPopup.HorizontalOffset = x - bubble.DesiredSize.Width / 2;
            if (!ThumbPopup.IsOpen) ThumbPopup.IsOpen = true;

            if (second == _hoverSecond) return;
            _hoverSecond = second;

            // Image en cache : affichage immédiat. Sinon on garde l'image précédente le temps du chargement.
            _thumbTimer.Stop();
            if (!_music && !ShowCachedThumb() && !_prefetching)
                _thumbTimer.Start();   // demande à mpv une fois la souris posée un instant ; sinon le précalcul s'en charge
        }

        /// <summary>Affiche l'aperçu de la position survolée s'il est prêt.</summary>
        private bool ShowCachedThumb()
        {
            int second = _hoverSecond;
            if (second < 0) return false;
            if (!_thumbCache.TryGetValue(second, out var cached) && !_thumbCache.TryGetValue(Quantize(second), out cached)) return false;
            ThumbImage.Source = cached;
            return true;
        }

        private void SeekSlider_MouseLeave(object sender, MouseEventArgs e)
        {
            ThumbPopup.IsOpen = false;
            _hoverSecond = -1;
            _thumbTimer.Stop();
        }

        /// <summary>Ouvre le fichier dans l'instance des aperçus ; pour un DVD, <paramref name="title"/> est le titre à montrer.</summary>
        private void LoadThumbs(string path, string title)
        {
            _prefetchCts?.Cancel();
            _prefetchDuration = 0;
            _thumbCache.Clear();
            ThumbImage.Source = null;
            _hoverSecond = -1;
            _requestedSecond = -1;
            if (_thumbs == null || path == null) return;
            if (title == null) _thumbs.Command("loadfile", path, "replace");
            else _thumbs.Command("loadfile", path, "replace", "-1", "edition=" + title);
        }

        private void RequestThumb()
        {
            if (_hoverSecond < 0 || _thumbs == null || _prefetching || _thumbCache.ContainsKey(_hoverSecond)) return;

            _requestedSecond = _hoverSecond;
            _thumbs.Command("seek", _hoverSecond.ToString(CultureInfo.InvariantCulture), "absolute+keyframes");
        }

        /// <summary>Copie l'image demandée dans un bitmap figé, la met en cache et l'affiche si elle est encore utile.</summary>
        private void OnThumbFrame()
        {
            if (_requestedSecond < 0 || _thumbs == null) return;
            int second = _requestedSecond;
            _requestedSecond = -1;

            var bmp = new WriteableBitmap(ThumbW, ThumbH, 96, 96, PixelFormats.Bgr32, null);
            bmp.Lock();
            try
            {
                if (!_thumbs.CopyFrame(bmp.BackBuffer, bmp.BackBufferStride, ThumbW, ThumbH)) return;
                bmp.AddDirtyRect(new Int32Rect(0, 0, ThumbW, ThumbH));
            }
            finally
            {
                bmp.Unlock();
            }
            bmp.Freeze();

            if (_thumbCache.Count > 1200) _thumbCache.Clear();
            _thumbCache[second] = bmp;
            if (second == _hoverSecond) ThumbImage.Source = bmp;
        }

        /// <summary>Position arrondie à l'intervalle de précalcul (clé du cache).</summary>
        private int Quantize(int second) => second - second % _prefetchStep;

        /// <summary>Une miniature toutes les N secondes : N grandit avec la durée, pour rester sous 400 images.</summary>
        private void StartPrefetch()
        {
            _prefetchCts?.Cancel();
            if (_thumbs == null || _music || SeekSlider.Maximum <= 1 || _player.GetProperty("disc-menu-active") == "yes") return;

            _prefetchStep = Math.Max(3, (int)Math.Ceiling(SeekSlider.Maximum / 400.0));
            var token = (_prefetchCts = new CancellationTokenSource()).Token;
            int duration = (int)SeekSlider.Maximum, step = _prefetchStep;
            Task.Run(() => PrefetchLoop(step, duration, token));
        }

        /// <summary>Tourne en arrière-plan : une seek par intervalle, puis la frame est copiée dans le cache.</summary>
        private void PrefetchLoop(int step, int duration, CancellationToken token)
        {
            _prefetching = true;
            try
            {
                // Laisse la seconde instance charger le fichier ; un DVD est plus long à ouvrir.
                Thread.Sleep(300);
                for (int i = 0; i < 50 && _thumbs.GetProperty("seekable") != "yes"; i++)
                    if (token.WaitHandle.WaitOne(100)) return;
                int next = 0, lastHovered = -1;
                while (!token.IsCancellationRequested)
                {
                    // La position survolée passe avant les autres : sinon le survol resterait vide jusqu'à son tour.
                    int hovered = _hoverSecond;
                    if (hovered >= 0) hovered -= hovered % step;
                    bool first = hovered >= 0 && hovered < duration && hovered != lastHovered && !_thumbCache.ContainsKey(hovered);
                    int t = first ? hovered : next;
                    if (first) lastHovered = hovered;
                    else
                    {
                        if (next >= duration) break;
                        next += step;
                        if (_thumbCache.ContainsKey(t)) continue;
                    }

                    _thumbFrameSignal.Reset();
                    _thumbs.Command("seek", t.ToString(CultureInfo.InvariantCulture), "absolute+keyframes");
                    if (!_thumbFrameSignal.Wait(1500, token)) continue;

                    var bmp = new WriteableBitmap(ThumbW, ThumbH, 96, 96, PixelFormats.Bgr32, null);
                    bool copied;
                    bmp.Lock();
                    try
                    {
                        copied = _thumbs.CopyFrame(bmp.BackBuffer, bmp.BackBufferStride, ThumbW, ThumbH);
                        if (copied) bmp.AddDirtyRect(new Int32Rect(0, 0, ThumbW, ThumbH));
                    }
                    finally
                    {
                        bmp.Unlock();
                    }
                    if (!copied || token.IsCancellationRequested) continue;
                    bmp.Freeze();
                    _thumbCache[t] = bmp;
                    if (first) Dispatcher.BeginInvoke(new Action(() => ShowCachedThumb()));
                }
            }
            catch (OperationCanceledException)
            {
                // Fichier changé ou fenêtre fermée : on arrête.
            }
            finally
            {
                _prefetching = false;
            }
        }

        private void SeekSlider_MouseDown(object sender, MouseButtonEventArgs e)
        {
            _seekDragging = true;
        }

        private void SeekSlider_MouseUp(object sender, MouseButtonEventArgs e)
        {
            _seekDragging = false;
            _player.Command("seek", SeekSlider.Value.ToString(CultureInfo.InvariantCulture), "absolute");
        }

        private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_updatingVolume || !_player.IsInitialized) return;
            _player.SetProperty("volume", VolumeSlider.Value.ToString(CultureInfo.InvariantCulture));
        }

        private void PlaylistBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            SyncPlaylist();
            int index = PlaylistBox.SelectedIndex;
            if (index < 0) return;
            SwitchFile(() => _player.SetProperty("playlist-pos", index.ToString(CultureInfo.InvariantCulture)));
        }

        // ---- Fichiers récents ----

        private readonly RecentFiles _recents = new RecentFiles();
        private RecentFile _recent;   // celui en cours, dont la position est notée au passage
        private bool _recentIsDisc;   // un DVD s'ouvre toujours sur son menu : pas de position à retenir
        private DateTime _recentsClosedAt;

        /// <summary>Un fichier vient de s'ouvrir : il passe en tête des récents.</summary>
        private void RememberFile()
        {
            RememberPosition();
            _recent = null;
            string path = _player.GetProperty("path");
            if (path == null || !_settings.RememberRecents) return;

            int.TryParse(_player.GetProperty("playlist-pos"), out int index);
            SyncPlaylist();
            string name = index >= 0 && index < _playlist.Count ? _playlist[index].DisplayName : PlaylistEntry.NameFor(path, "");
            // Un ISO est lu sur un lecteur provisoire : c'est l'ISO qu'il faudra rouvrir.
            if (_isoDrives.TryGetValue(path, out string iso)) path = iso;
            _recent = _recents.Add(path, name);
            _recentIsDisc = _player.IsDisc;
            if (_recentIsDisc)
            {
                _recent.Position = _recent.Duration = 0;
                _recent.Finished = false;
            }
            UpdateRecentsButton();
        }

        /// <summary>Enregistre où en était le fichier qu'on quitte.</summary>
        private void RememberPosition()
        {
            if (_recent == null || !_settings.RememberRecents) return;
            if (!_recentIsDisc) _recents.Save();
        }

        /// <summary>Suit la position du fichier en cours, avec les mêmes règles que la reprise (voir CanResume).</summary>
        private void NoteRecentPosition(double position)
        {
            if (_recent == null || _recentIsDisc) return;
            double duration = SeekSlider.Maximum;
            _recent.Finished = !IsShortMusic(duration) && IsNearEnd(position, duration);
            _recent.Position = !_settings.ResumePlayback || position < 10 || _recent.Finished || IsShortMusic(duration) ? 0 : position;
            _recent.Duration = duration;
        }

        private void UpdateRecentsButton() =>
            RecentsButton.Visibility = _recents.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        private void RecentsPopup_Closed(object sender, EventArgs e) => _recentsClosedAt = DateTime.UtcNow;

        private void RecentsButton_Click(object sender, RoutedEventArgs e)
        {
            if ((DateTime.UtcNow - _recentsClosedAt).TotalMilliseconds < 250) return;   // voir TracksButton_Click

            RecentsPanel.Children.Clear();
            AddTrackHeader(RecentsPanel, T("recents"));
            foreach (var item in _recents.Items)
            {
                string details = item.Finished ? T("recents.seen")
                    : item.Position > 0 && _settings.ResumePlayback ? FormatTime(item.Position) + " / " + FormatTime(item.Duration) : "";
                AddTrackRow(RecentsPanel, RecentsPopup, item.Name, details, item == _recent, () => OpenRecent(item));
            }
            AddTrackRow(RecentsPanel, RecentsPopup, T("recents.clear"), "", false, () =>
            {
                _recents.Clear();
                _recent = null;
                UpdateRecentsButton();
            });
            RecentsPopup.IsOpen = true;
        }

        private void OpenRecent(RecentFile item)
        {
            // Déjà en cours : rien à faire, sauf s'il est fini et qu'on veut le revoir.
            if (item == _recent && _player.GetProperty("path") != null && _player.GetProperty("eof-reached") != "yes") return;
            if (item.Path.Contains("://") || File.Exists(item.Path) || Directory.Exists(item.Path))
            {
                LoadFile(item.Path, append: false);
                return;
            }
            // Peut-être sur un disque débranché : on le signale sans l'oublier.
            ShowNotice(item.Name, T("fail.notfound"));
        }

        // ---- Playlist and files ----

        /// <summary>Passe à un autre fichier : retient la position de l'actuel, et lève la pause que mpv garderait.</summary>
        private void SwitchFile(Action change)
        {
            string before = _player.GetProperty("playlist-pos");
            SavePosition();
            change();
            // À lever après : sur un film terminé, mpv la remettrait aussitôt. Sans changement, on n'y touche pas.
            string now = _player.GetProperty("playlist-pos");
            if (now != before)
            {
                _player.SetProperty("pause", "no");
                SyncPlaylist();
                if (int.TryParse(now, out int index) && index >= 0 && index < _playlist.Count)
                    ShowOsd(Glyph.Video, (index + 1) + " / " + _playlist.Count + "   " + _playlist[index].DisplayName);
            }
            else _player.Command("delete-watch-later-config");   // sinon un film fini ensuite reprendrait ici
        }

        /// <summary>La playlist est finie : continue avec l'épisode suivant du dossier, s'il y en a un.</summary>
        private async void PlayNextEpisode()
        {
            if (!_settings.AutoNextEpisode || _player.IsDisc) return;
            string path = _player.GetProperty("path");
            string next = await Task.Run(() => NextEpisode.Find(path));   // le dossier peut être sur un réseau lent

            // Entre-temps, l'utilisateur a pu ouvrir autre chose ou revenir en arrière.
            if (next == null || _player.GetProperty("path") != path || _player.GetProperty("eof-reached") != "yes") return;
            if (_player.GetProperty("playlist-pos") != (_playlist.Count - 1).ToString(CultureInfo.InvariantCulture)) return;

            // Déjà dans la liste, donc déjà vu : les fichiers ont pu y arriver dans le désordre.
            if (PlaylistFiles().Any(x => x.Replace('/', '\\').Equals(next, StringComparison.OrdinalIgnoreCase))) return;

            LoadFile(next, append: true);
            // mpv peut déjà y être passé de lui-même, en gardant la pause de fin : la lever dans tous les cas.
            _player.CommandString("playlist-next");
            _player.SetProperty("pause", "no");
            ShowOsd(Glyph.Play, T("osd.next", PlaylistEntry.NameFor(next, "")));
        }

        private void TogglePlaylist()
        {
            _settings.PlaylistVisible = !_settings.PlaylistVisible;
            ApplyPlaylistVisibility();
        }

        private void ApplyPlaylistVisibility()
        {
            PlaylistColumn.Width = _settings.PlaylistVisible && !_pip && !_fullscreen ? new GridLength(PlaylistWidth) : new GridLength(0);
        }

        private void OpenFiles()
        {
            var dialog = new OpenFileDialog
            {
                Multiselect = true,
                Filter = T("filter.media") + "|" + string.Join(";", FileAssociation.Extensions.Select(x => "*" + x)) + "|" + T("filter.all") + "|*.*"
            };
            if (dialog.ShowDialog(this) == true)
            {
                // Ouvrir ajoute à la playlist sans l'effacer ; la lecture démarre si rien ne joue.
                OpenAll(dialog.FileNames, append: true);
            }
        }

        /// <summary>Loads a file, replacing the playlist unless <paramref name="append"/> is true.</summary>
        private void LoadFile(string path, bool append)
        {
            if (!_player.IsInitialized) return;
            if (!append) SavePosition();
            LoadPath(path, append);

            // mpv garderait la pause du fichier précédent. À lever après l'ouverture : sur un film terminé,
            // il la remettrait aussitôt.
            if (!append) _player.SetProperty("pause", "no");
        }

        private void LoadPath(string path, bool append)
        {
            if (PlaylistFile.IsTitleList(path))
            {
                SyncPlaylist();
                if (PlaylistFile.WithReadablePath(path, p => LoadList(p, append)))
                {
                    SyncPlaylist(selectCurrent: !append, newNames: PlaylistFile.PlsTitles(path));
                    return;
                }
            }

            if (Path.GetExtension(path).Equals(".ifo", StringComparison.OrdinalIgnoreCase) && IsDvdFolder(Path.GetDirectoryName(path)))
                path = Path.GetDirectoryName(path);   // un fichier du DVD : on ouvre le DVD

            if (Path.GetExtension(path).Equals(".iso", StringComparison.OrdinalIgnoreCase))
            {
                LoadIsoAsDvd(path, append);
                return;
            }
            if (IsDvdFolder(path))
            {
                // Le dossier VIDEO_TS s'appelle toujours ainsi : on affiche le nom de celui qui le contient.
                string trimmed = path.TrimEnd('\\', '/');
                string titled = Path.GetFileName(trimmed).Equals("VIDEO_TS", StringComparison.OrdinalIgnoreCase)
                    ? Path.GetDirectoryName(trimmed) ?? path
                    : path;
                LoadDvd(path, PlaylistEntry.NameFor(titled, ""), append);
                return;
            }
            // Un dossier s'ouvre comme une liste, sauf un Blu-ray, que mpv lit d'un bloc.
            bool list = Directory.Exists(path) && !Directory.Exists(Path.Combine(path, "BDMV")) && LoadList(path, append);
            if (!list) _player.Command("loadfile", path, append ? "append-play" : "replace");
            SyncPlaylist(selectCurrent: !append);
        }

        /// <summary>
        /// Ouvre un dossier ou un M3U sur la vidéo quittée en dernier. mpv prendrait la première qui a une position
        /// retenue, donc un épisode entamé il y a longtemps plutôt que celui d'hier.
        /// </summary>
        private bool LoadList(string path, bool append)
        {
            if (append) return _player.Command("loadlist", path, "append-play");

            int old = PlaylistFiles().Count;
            if (!_player.Command("loadlist", path, "append")) return false;
            var files = PlaylistFiles();
            if (files.Count <= old) return false;

            int start = old, end = files.Count;
            if (_settings.ResumePlayback)
            {
                var saved = new DirectoryInfo(Path.Combine(AppSettings.FolderPath, "watch_later")).GetFiles()
                    .ToDictionary(x => x.Name, x => x.LastWriteTimeUtc, StringComparer.OrdinalIgnoreCase);
                for (int depth = 0; depth < 5; depth++)
                {
                    int latest = -1;
                    DateTime when = DateTime.MinValue;
                    for (int i = start; i < end; i++)
                    {
                        // mpv nomme chaque fichier de reprise d'après le MD5 du chemin.
                        string key = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(files[i])));
                        if (saved.TryGetValue(key, out var time) && time > when) (latest, when) = (i, time);
                    }
                    if (latest < 0) break;
                    start = latest;

                    // Un sous-dossier (une saison) : on le déplie pour chercher dedans.
                    if (!Directory.Exists(files[start]) || IsDvdFolder(files[start])) break;
                    int before = files.Count;
                    if (!_player.Command("loadlist", files[start], "insert-at", start.ToString(CultureInfo.InvariantCulture))) break;
                    files = PlaylistFiles();
                    end = start + files.Count - before;
                    if (end <= start) break;
                    _player.Command("playlist-remove", end.ToString(CultureInfo.InvariantCulture));
                    files.RemoveAt(end);
                }
            }

            _player.Command("playlist-play-index", start.ToString(CultureInfo.InvariantCulture));
            for (int i = 0; i < old; i++) _player.Command("playlist-remove", "0");
            return true;
        }

        /// <summary>Chemins de la playlist de mpv, tels qu'il les connaît.</summary>
        private List<string> PlaylistFiles()
        {
            using var json = JsonDocument.Parse(_player.GetProperty("playlist") ?? "[]");
            return json.RootElement.EnumerateArray().Select(x => x.GetProperty("filename").GetString()).ToList();
        }

        /// <summary>Retient la position du fichier en cours avant qu'un autre le remplace, comme à la fermeture.</summary>
        private void SavePosition()
        {
            if (!_settings.ResumePlayback || !CanResume()) return;

            bool automatic = _autoSubtitles.IsAutomatic(_player);
            if (automatic) _player.Command("change-list", "watch-later-options", "remove", "sid");
            _player.Command("write-watch-later-config");
            if (automatic) _player.Command("change-list", "watch-later-options", "append", "sid");
        }

        /// <summary>
        /// Un DVD s'ouvre sur son menu : y reprendre une position n'aurait pas de sens.
        /// Une chanson non plus. Un film regardé jusqu'au bout, ou quitté au générique, doit repartir du début. Et rien à retenir
        /// d'un titre à peine ouvert, qu'on n'a fait que traverser dans la playlist.
        /// </summary>
        private bool CanResume()
        {
            if (_player.GetProperty("path") == null || _player.IsDisc || _player.GetProperty("eof-reached") == "yes") return false;

            double Seconds(string name) =>
                double.TryParse(_player.GetProperty(name), NumberStyles.Float, CultureInfo.InvariantCulture, out double x) ? x : 0;
            double position = Seconds("time-pos"), duration = Seconds("duration");
            return position >= 10 && !IsShortMusic(duration) && !IsNearEnd(position, duration);
        }

        /// <summary>Au générique : la fin du film, 3 minutes au plus.</summary>
        private static bool IsNearEnd(double position, double duration) =>
            duration > 0 && duration - position <= Math.Min(180, duration * 0.05);

        /// <summary>
        /// Ouvre un DVD par son dossier, sur son menu comme un lecteur de salon. Ce chemin, contrairement à
        /// « dvd:// », permet aussi à l'instance des aperçus de trouver le disque.
        /// </summary>
        private void LoadDvd(string folder, string name, bool append)
        {
            SyncPlaylist();
            _player.Command("loadfile", folder, append ? "append-play" : "replace", "-1", "disc-menu=yes,vd-queue-enable=no");   // un menu doit répondre tout de suite
            SyncPlaylist(selectCurrent: !append, newNames: new[] { name });
        }

        /// <summary>
        /// Aligne la playlist affichée sur celle de mpv, seule référence : un M3U y ajoute plusieurs titres d'un coup.
        /// Les lignes déjà présentes sont gardées telles quelles. <paramref name="newNames"/> nomme les nouvelles,
        /// dans l'ordre, quand mpv ne connaît pas leur titre.
        /// </summary>
        private void SyncPlaylist(bool selectCurrent = false, IReadOnlyList<string> newNames = null)
        {
            var entries = PlaylistEntry.Parse(_player.GetProperty("playlist"), out int current);

            var ids = new HashSet<long>(entries.Select(x => x.Id));
            for (int i = _playlist.Count - 1; i >= 0; i--)
                if (!ids.Contains(_playlist[i].Id)) _playlist.RemoveAt(i);

            var known = new HashSet<long>(_playlist.Select(x => x.Id));
            if (newNames != null && newNames.Count != entries.Count - known.Count) newNames = null;   // ordre incertain
            int added = 0;
            for (int i = 0; i < entries.Count; i++)
            {
                if (i < _playlist.Count && _playlist[i].Id == entries[i].Id) continue;

                if (known.Contains(entries[i].Id))
                {
                    int from = i;
                    while (_playlist[from].Id != entries[i].Id) from++;
                    _playlist.Move(from, i);
                }
                else
                {
                    string name = newNames?[added++];
                    _playlist.Insert(i, string.IsNullOrEmpty(name) ? entries[i] : new PlaylistEntry(entries[i].Id, name));
                }
            }

            if (selectCurrent && current >= 0) PlaylistBox.SelectedIndex = current;
        }

        /// <summary>
        /// Monte l'ISO comme un lecteur (fonction intégrée de Windows, sans outil tiers),
        /// puis fait lire le DVD à mpv depuis ce lecteur.
        /// </summary>
        private void LoadIsoAsDvd(string isoPath, bool append)
        {
            if (!append) DismountIsos();   // à la suite, le DVD en cours doit rester lisible
            string letter = RunPowerShell("(Mount-DiskImage -ImagePath '" + PsQuote(isoPath) + "' -PassThru | Get-Volume).DriveLetter");
            if (string.IsNullOrEmpty(letter))
            {
                MessageBox.Show(this, T("fail.iso"), "wiina", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            if (!_mountedIsos.Contains(isoPath)) _mountedIsos.Add(isoPath);
            _isoDrives[letter + ":\\"] = isoPath;
            LoadDvd(letter + ":\\", Path.GetFileName(isoPath), append);
        }

        /// <summary>Démonte les ISO montés par wiina, s'il y en a.</summary>
        private void DismountIsos()
        {
            if (_mountedIsos.Count == 0) return;
            RunPowerShell(string.Join("; ", _mountedIsos.Select(x => "Dismount-DiskImage -ImagePath '" + PsQuote(x) + "'")));
            _mountedIsos.Clear();
        }

        private static string PsQuote(string value) => value.Replace("'", "''");

        /// <summary>Vrai si le dossier contient les fichiers d'un DVD, directement ou dans VIDEO_TS.</summary>
        private static bool IsDvdFolder(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            return File.Exists(Path.Combine(path, "VIDEO_TS.IFO"))
                || File.Exists(Path.Combine(path, "VIDEO_TS", "VIDEO_TS.IFO"));
        }

        /// <summary>Lance une commande PowerShell sans fenêtre et renvoie sa sortie.</summary>
        private static string RunPowerShell(string command)
        {
            var info = new System.Diagnostics.ProcessStartInfo("powershell")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            };
            info.ArgumentList.Add("-NoProfile");
            info.ArgumentList.Add("-NonInteractive");
            info.ArgumentList.Add("-Command");
            info.ArgumentList.Add(command);

            using var process = System.Diagnostics.Process.Start(info);
            string output = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit();
            return output;
        }

        /// <summary>Déplace la fenêtre quand on clique dans les marges autour de la vidéo (pas sur les éléments).</summary>
        private void WindowBackground_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (!_fullscreen && e.OriginalSource == sender && e.ClickCount == 1)
                DragMove();
        }

        /// <summary>Retire un titre de la playlist de mpv, puis de l'affichage.</summary>
        private void RemovePlaylistItem_Click(object sender, RoutedEventArgs e)
        {
            if (!(((FrameworkElement)sender).DataContext is PlaylistEntry entry)) return;
            e.Handled = true;
            SyncPlaylist();
            int index = _playlist.IndexOf(entry);
            if (index < 0) return;

            if (_player.GetProperty("playlist-pos") == index.ToString(CultureInfo.InvariantCulture)) SavePosition();
            _player.Command("playlist-remove", index.ToString(CultureInfo.InvariantCulture));
            SyncPlaylist();
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var files = (string[])e.Data.GetData(DataFormats.FileDrop);
            OpenAll(files, append: false);
        }

        // ---- Preferences ----

        private void OpenPreferences()
        {
            // Les curseurs montrent l'image telle qu'elle est, réglages au clavier compris : sinon OK les annulerait.
            if (_pluginRun == null) AdoptPluginSettings();
            var current = _settings.Clone();
            current.Brightness = (int)Math.Round(PictureLevel("brightness"));
            current.Contrast = (int)Math.Round(PictureLevel("contrast"));
            current.Saturation = (int)Math.Round(PictureLevel("saturation"));

            var dialog = new PreferencesWindow(current) { Owner = this, AudioOutputs = AudioOutput.Parse(_player.GetProperty("audio-device-list")) };
            _preferences = dialog;
            if (_pluginRun != null) dialog.LockPlugin(_pluginMeasuring);
            else dialog.PreviewPlugin = folder => _correction.Use(folder);
            bool? accepted = dialog.ShowDialog();
            _preferences = null;
            if (accepted != true)
            {
                ApplyAudioPlugin();   // l'aperçu s'arrête
                return;
            }

            bool hwdecChanged = (dialog.Result.HardwareDecoding ? "auto-copy" : "no") != _activeHwdec;
            bool languageChanged = dialog.Result.Language != _settings.Language;
            bool audioChanged = dialog.Result.AudioLanguage != _settings.AudioLanguage;
            if (dialog.IsPluginLocked)
            {
                dialog.Result.AudioPluginEnabled = _settings.AudioPluginEnabled;
                dialog.Result.AudioPluginPath = _settings.AudioPluginPath;
                dialog.Result.AudioPluginProfile = _settings.AudioPluginProfile;
            }
            _settings = dialog.Result;
            AdoptPluginSettings();
            if (dialog.WasReset) _pictureLevels["gamma"] = 0;   // réglable seulement au clavier
            _settings.Save();
            _bindings = BuildBindings();
            if (!_settings.RememberRecents)
            {
                _recents.Clear();
                _recent = null;
            }
            UpdateRecentsButton();
            if (languageChanged)
            {
                Localization.Lang.Use(_settings.Language);
                OnPropertyChanged("chapter-list", _player.GetProperty("chapter-list"));   // « Chapitre 3 », « Chapter 3 »
            }

            Topmost = _settings.AlwaysOnTop || _pip;
            ApplyPlaylistVisibility();
            ApplyScreenshotDirectory();
            ApplyPlayerSettings();
            RefreshHdrFrame();
            if (audioChanged) AudioPreference.Apply(_player, _settings.AudioLanguage, force: true);
            UpdateAutoSubtitles();

            if (hwdecChanged)
                MessageBox.Show(this, T("prefs.hwdec.restart"),
                                "wiina", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>Envoie à mpv les réglages de lecture et de sous-titres.</summary>
        private void ApplyPlayerSettings()
        {
            ApplyAudioDevice();
            SetExclusiveAudio(_settings.ExclusiveAudio);
            ApplyAudioPlugin();
            ApplyMediaKeys();
            _player.SetProperty("loop-file", _settings.LoopFile ? "inf" : "no");
            _player.SetProperty("sub-font-size", _settings.SubtitleFontSize.ToString(CultureInfo.InvariantCulture));
            _player.SetProperty("alang", AudioPreference.ToAlang(_settings.AudioLanguage));
            _player.SetProperty("slang", _settings.SubtitleLanguage ?? "");
            // Sinon, des sous-titres coupés sur un film le resteraient sur les suivants, sans choix automatique.
            _player.SetProperty("reset-on-next-file", _settings.AutoSubtitles ? "sid" : "");

            // Qualité vidéo (filtres compatibles avec le rendu logiciel)
            _player.SetProperty("deinterlace", _settings.Deinterlace ? "auto" : "no");
            _pictureLevels["brightness"] = _settings.Brightness;
            _pictureLevels["contrast"] = _settings.Contrast;
            _pictureLevels["saturation"] = _settings.Saturation;
            ApplyVideoFilters();
        }

        // ---- Réglages du plugin VST3 pendant la lecture ----

        private AudioPlugin _pluginRun;    // sa fenêtre est ouverte, ou il est en cours de mesure
        private bool _pluginMeasuring;
        private bool _closed;
        private PreferencesWindow _preferences;   // ouvertes en ce moment

        private void EnableAudioPlugin(bool on)
        {
            if (_settings.AudioPluginEnabled == on) return;
            _settings.AudioPluginEnabled = on;
            _settings.Save();
            ApplyAudioPlugin();
        }

        /// <summary>Ouvre la fenêtre du plugin sans bloquer le lecteur. Ses réglages sont gardés quand on la ferme.</summary>
        private async void OpenPluginSettings()
        {
            if (_pluginRun != null)
            {
                _pluginRun.BringToFront(Topmost);
                return;
            }
            AdoptPluginSettings();
            string path = _settings.AudioPluginPath;
            using var run = _pluginRun = new AudioPlugin();
            var result = await run.Configure(path, _settings.AudioPluginProfile, Topmost,
                step =>
                {
                    _pluginMeasuring = step == "mesure";
                    if (_pluginMeasuring && _preferences?.IsPluginLocked == true) _preferences.LockPlugin(measuring: true);
                },
                folder => { if (!_closed) _correction.Use(folder); });
            _pluginRun = null;
            _pluginMeasuring = false;

            if (_closed)
            {
                // Le lecteur est fermé, et une autre fenêtre a pu s'ouvrir depuis : on ne change que ce réglage-là.
                var saved = AppSettings.Load();
                if (result?.Profile != null && saved.AudioPluginEnabled && saved.AudioPluginPath == path)
                {
                    saved.AudioPluginProfile = result.Profile;
                    saved.Save();
                }
                Application.Current.Shutdown();
                return;
            }
            if (result?.Profile != null)
            {
                _settings.AudioPluginProfile = result.Profile;
                _settings.Save();
            }
            ApplyAudioPlugin();   // en cas d'échec, l'effet d'avant revient
            if (_preferences?.IsPluginLocked == true)
            {
                _preferences.UnlockPlugin(_settings.AudioPluginProfile);
                _preferences.PreviewPlugin = folder => _correction.Use(folder);
            }
            if (result?.Error != null) ShowMessage(AudioPlugin.Explain(result.Error, AudioPlugin.NameOf(path)));
        }

        /// <summary>wiina se ferme avec le plugin ouvert : sans fenêtre, il finit d'enregistrer ses réglages avant de s'arrêter.</summary>
        private void FinishPluginSettings()
        {
            _closed = true;
            if (_pluginRun == null) return;
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _pluginRun.Finish();
            var limit = new DispatcherTimer { Interval = TimeSpan.FromSeconds(40) };
            limit.Tick += (_, __) => _pluginRun?.Dispose();
            limit.Start();
        }

        /// <summary>Une fenêtre fermée juste avant l'ouverture de celle-ci a pu finir d'enregistrer les réglages du plugin depuis.</summary>
        private void AdoptPluginSettings()
        {
            var saved = AppSettings.Load();
            // Un profil porte sa date : le plus récent l'emporte.
            if (saved.AudioPluginPath == _settings.AudioPluginPath && AudioPlugin.FolderOf(saved.AudioPluginProfile) != null
                && string.CompareOrdinal(saved.AudioPluginProfile, _settings.AudioPluginProfile) > 0)
                _settings.AudioPluginProfile = saved.AudioPluginProfile;
        }

        private void ApplyAudioPlugin()
        {
            if (_pluginRun != null) return;   // ses réglages sont ouverts : on garde ce qu'on entend
            AdoptPluginSettings();
            string folder = _settings.AudioPluginEnabled ? AudioPlugin.FolderOf(_settings.AudioPluginProfile) : null;
            if (!_correction.Use(folder) || (_settings.AudioPluginEnabled && folder == null))
                ShowMessage(T("vst.failed", AudioPlugin.NameOf(_settings.AudioPluginPath)));
            AudioPlugin.Clean(_settings.AudioPluginProfile);
        }

        private void ApplyScreenshotDirectory()
        {
            string dir = string.IsNullOrWhiteSpace(_settings.ScreenshotDirectory)
                ? Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
                : _settings.ScreenshotDirectory;
            _player.SetProperty("screenshot-directory", dir);
        }

        // ---- Fullscreen and window ----

        private void SetFullscreen(bool on)
        {
            if (on == _fullscreen) return;
            CloseMenus();
            if (on && _pip) SetPip(false);
            _fullscreen = on;

            if (on)
            {
                // Plein écran réel : la fenêtre couvre l'écran, sans barre ni playlist, vidéo bord à bord.
                EnterVideoOnly();
                var bounds = ToDips(CurrentScreen().Bounds);
                Left = bounds.Left;
                Top = bounds.Top;
                Width = bounds.Width;
                Height = bounds.Height;

                FloatControlBar(true);
                var cursor = System.Windows.Forms.Cursor.Position;
                _lastMouse = new System.Windows.Point(cursor.X, cursor.Y);
                _idleTimer.Start();
            }
            else
            {
                _idleTimer.Stop();
                Cursor = null;
                FloatControlBar(false);
                LeaveVideoOnly();
            }
        }

        // En plein écran, la souris et la barre disparaissent quand on ne bouge plus.
        private readonly DispatcherTimer _idleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        private System.Windows.Point _lastMouse;   // en pixels d'écran

        /// <summary>Pose la barre par-dessus le bas de la vidéo (plein écran), ou la remet sous la vidéo.</summary>
        private void FloatControlBar(bool floating)
        {
            System.Windows.Controls.Grid.SetRow(ControlBar, floating ? 0 : 1);
            System.Windows.Controls.Grid.SetRowSpan(ControlBar, floating ? 2 : 1);
            ControlBar.VerticalAlignment = floating ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
            ControlBar.Margin = floating ? new Thickness(16) : new Thickness(4, 0, 4, 8);
            ControlBar.CornerRadius = new CornerRadius(floating ? 8 : 0);
            // Sur un film, une barre claire éblouit : en plein écran elle est sombre, ses menus aussi, quel que soit le thème.
            if (floating) IinaWindows.Interop.ThemeManager.UseDark(ControlBar.Resources);
            else ControlBar.Resources.Clear();
            if (floating) ControlBar.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "PanelBrush");
            else ControlBar.Background = Brushes.Transparent;
        }

        private void Window_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (!_fullscreen) return;

            // WPF signale aussi des mouvements quand la mise en page change sous une souris immobile.
            var point = PointToScreen(e.GetPosition(this));
            if (Math.Abs(point.X - _lastMouse.X) < 3 && Math.Abs(point.Y - _lastMouse.Y) < 3) return;

            _lastMouse = point;
            Cursor = null;
            ControlBar.Visibility = Visibility.Visible;
            _idleTimer.Stop();
            _idleTimer.Start();
        }

        private void HideControlsIfIdle()
        {
            if (!_fullscreen) return;
            // Pas pendant qu'on s'en sert : souris posée dessus, menu ouvert ou curseur en train de glisser.
            if (ControlBar.IsMouseOver || IsMenuOpen || Mouse.Captured != null) return;

            _idleTimer.Stop();
            if (ControlBar.IsKeyboardFocusWithin) Focus();   // un élément masqué ne reçoit plus les touches
            ControlBar.Visibility = Visibility.Collapsed;
            Cursor = Cursors.None;
        }

        /// <summary>Masque la barre et la playlist, après avoir retenu l'état de la fenêtre.</summary>
        private void EnterVideoOnly()
        {
            _stateBeforeFullscreen = WindowState;
            _windowedBounds = new System.Windows.Rect(Left, Top, Width, Height);
            _videoMarginBeforeFullscreen = VideoBorder.Margin;
            _videoRadiusBeforeFullscreen = VideoBorder.CornerRadius;

            WindowState = WindowState.Normal;
            ControlBar.Visibility = Visibility.Collapsed;
            PlaylistBorder.Visibility = Visibility.Collapsed;
            PlaylistColumn.Width = new GridLength(0);
            VideoBorder.Margin = new Thickness(0);
            VideoBorder.CornerRadius = new CornerRadius(0);
        }

        /// <summary>Rétablit la fenêtre telle qu'elle était avant EnterVideoOnly.</summary>
        private void LeaveVideoOnly()
        {
            ControlBar.Visibility = Visibility.Visible;
            PlaylistBorder.Visibility = Visibility.Visible;
            VideoBorder.Margin = _videoMarginBeforeFullscreen;
            VideoBorder.CornerRadius = _videoRadiusBeforeFullscreen;
            ApplyPlaylistVisibility();

            WindowState = WindowState.Normal;
            Left = _windowedBounds.Left;
            Top = _windowedBounds.Top;
            Width = _windowedBounds.Width;
            Height = _windowedBounds.Height;
            if (_stateBeforeFullscreen == WindowState.Maximized)
                WindowState = WindowState.Maximized;
        }

        private System.Windows.Forms.Screen CurrentScreen() =>
            System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle);

        /// <summary>Convertit des pixels d'écran en unités WPF (mise à l'échelle de Windows).</summary>
        private System.Windows.Rect ToDips(System.Drawing.Rectangle r)
        {
            var toDips = PresentationSource.FromVisual(this).CompositionTarget.TransformFromDevice;
            return new System.Windows.Rect(
                toDips.Transform(new System.Windows.Point(r.Left, r.Top)),
                toDips.Transform(new System.Windows.Point(r.Right, r.Bottom)));
        }

        // ---- Mode PiP : petite fenêtre vidéo, toujours au premier plan ----

        private const double PipWidth = 400;
        private const double PipMaxHeight = 400;
        private const double PipMargin = 16;
        private bool _pip;
        private bool _pipResized;   // à la souris : sa largeur est alors gardée d'une vidéo à l'autre
        private double _minWidthBeforePip, _minHeightBeforePip;

        private double VideoAspect => _videoW > 0 && _videoH > 0 ? (double)_videoW / _videoH : 16.0 / 9.0;

        private void PipButton_Click(object sender, RoutedEventArgs e) => SetPip(!_pip);

        private void VideoArea_MouseEnter(object sender, MouseEventArgs e)
        {
            if (_pip && !_music) PipControls.Visibility = Visibility.Visible;
        }

        private void VideoArea_MouseLeave(object sender, MouseEventArgs e) => PipControls.Visibility = Visibility.Collapsed;

        private void SetPip(bool on)
        {
            if (on == _pip) return;
            CloseMenus();
            if (on && _fullscreen) SetFullscreen(false);
            _pip = on;

            if (on)
            {
                EnterVideoOnly();
                _minWidthBeforePip = MinWidth;
                _minHeightBeforePip = MinHeight;
                Topmost = true;

                // En bas à droite de l'écran courant, au-dessus de la barre des tâches.
                var area = ToDips(CurrentScreen().WorkingArea);
                ApplyPipShape(keepCorner: false);
                Left = area.Right - Width - PipMargin;
                Top = area.Bottom - Height - PipMargin;
            }
            else
            {
                PipControls.Visibility = Visibility.Collapsed;
                MaxWidth = MaxHeight = double.PositiveInfinity;
                MinWidth = _minWidthBeforePip;
                MinHeight = _minHeightBeforePip;
                NoticeBadge.Margin = _noticeMargin;
                Topmost = _settings.AlwaysOnTop;
                LeaveVideoOnly();
            }
            LayoutMusic();
            if (on) UpdateMiniPosition(SeekSlider.Value);
        }

        /// <summary>Petite fenêtre vidéo, ou mini-lecteur si c'est de la musique.</summary>
        private void ApplyPipShape(bool keepCorner)
        {
            double right = Left + Width, bottom = Top + Height;
            _pipResized = false;
            var area = ToDips(CurrentScreen().WorkingArea);
            // La souris est peut-être déjà dessus : elle n'y « entrera » pas de nouveau.
            PipControls.Visibility = keepCorner && !_music && VideoBorder.IsMouseOver ? Visibility.Visible : Visibility.Collapsed;
            MinWidth = MinHeight = 0;
            MaxWidth = _music ? MiniMaxWidth : double.PositiveInfinity;
            MaxHeight = _music ? MiniHeight : double.PositiveInfinity;
            if (_music)
            {
                Width = MiniWidth;
                Height = MiniHeight;
            }
            else ResizePip(PipWidth, keepCorner: false);
            MinWidth = _music ? MiniMinWidth : 160;
            MinHeight = _music ? MiniHeight : 90;
            NoticeBadge.Margin = _music ? new Thickness(8) : _noticeMargin;
            if (keepCorner) PlaceCorner(right, bottom, area);
        }

        private readonly Thickness _noticeMargin = new Thickness(12, 12, 12, 84);

        /// <summary>Donne à la petite fenêtre les proportions de la vidéo, en gardant au besoin son coin bas droit.</summary>
        private void ResizePip(double width, bool keepCorner)
        {
            double right = Left + Width, bottom = Top + Height;
            var area = ToDips(CurrentScreen().WorkingArea);
            double height = width / VideoAspect;
            if (height > PipMaxHeight)
            {
                height = PipMaxHeight;
                width = height * VideoAspect;
            }
            Width = Math.Max(MinWidth, width);
            Height = Math.Max(MinHeight, height);
            if (keepCorner) PlaceCorner(right, bottom, area);
        }

        /// <summary>Garde le coin bas droit en place, sans sortir par le haut ou la gauche de l'écran.</summary>
        private void PlaceCorner(double right, double bottom, System.Windows.Rect area)
        {
            Left = Math.Max(area.Left, right - Width);
            Top = Math.Max(area.Top, bottom - Height);
        }

        private const int WmSizing = 0x0214;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct NativeRect { public int Left, Top, Right, Bottom; }

        /// <summary>Pendant un redimensionnement en PiP, garde les proportions de la vidéo (pas de bandes noires).</summary>
        private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WmSizing || !_pip || _music) return IntPtr.Zero;

            _pipResized = true;
            var r = System.Runtime.InteropServices.Marshal.PtrToStructure<NativeRect>(lParam);
            int edge = (int)wParam;   // 1 gauche, 2 droite, 3 haut, 4-5 coins hauts, 6 bas, 7-8 coins bas
            if (edge == 3 || edge == 6)
                r.Right = r.Left + (int)Math.Round((r.Bottom - r.Top) * VideoAspect);
            else
            {
                int height = (int)Math.Round((r.Right - r.Left) / VideoAspect);
                if (edge == 4 || edge == 5) r.Top = r.Bottom - height;
                else r.Bottom = r.Top + height;
            }
            System.Runtime.InteropServices.Marshal.StructureToPtr(r, lParam, false);
            handled = true;
            return new IntPtr(1);
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            ClosingStarted?.Invoke();

            // Remember the window size (only when not maximized or fullscreen) and the current volume.
            if (WindowState == WindowState.Normal && !_fullscreen && !_pip)
            {
                _settings.WindowWidth = Width;
                _settings.WindowHeight = Height;
            }
            _settings.Volume = VolumeSlider.Value;
            AdoptPluginSettings();
            RememberPosition();
            _settings.Save();

            _player.SetProperty("save-position-on-quit", _settings.ResumePlayback && CanResume() ? "yes" : "no");

            // La reprise de lecture ne retient que les sous-titres choisis à la main ; les autres seront recalculés.
            if (_autoSubtitles.IsAutomatic(_player)) _player.Command("change-list", "watch-later-options", "remove", "sid");

            _prefetchCts?.Cancel();
            _thumbs?.Dispose();
            _media?.Dispose();
            _media = null;
            _player.Dispose();
            DismountIsos();   // après l'arrêt de mpv, qui lit le DVD depuis ce lecteur
            FinishPluginSettings();
        }
    }
}
