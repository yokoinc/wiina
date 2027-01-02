using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace IinaWindows.Interop
{
    public enum MediaKey { Play = 0, Pause = 1, Stop = 2, Next = 6, Previous = 7 }   // valeurs de Windows

    /// <summary>
    /// Les touches multimédia, même quand wiina est en arrière-plan, et ce que Windows affiche de la lecture à côté du
    /// volume (SystemMediaTransportControls). Les interfaces WinRT sont appelées par leur numéro de méthode, dans l'ordre
    /// de windows.media.h : la bibliothèque qui éviterait cela pèse 25 Mo.
    /// À n'utiliser que depuis le thread de la fenêtre. <see cref="Pressed"/> arrive d'un autre.
    /// </summary>
    public sealed unsafe class MediaControls : IDisposable
    {
        private IntPtr _controls, _display;
        private long _token;
        private readonly Handler _handler;
        private IntPtr _handlerPointer;

        public event Action<MediaKey> Pressed;

        private MediaControls() => _handler = new Handler(this);

        /// <summary>Null si Windows ne les fournit pas.</summary>
        public static MediaControls TryCreate(IntPtr window)
        {
            var controls = new MediaControls();
            try
            {
                controls.Open(window);
                return controls;
            }
            catch (Exception ex) when (ex is COMException || ex is DllNotFoundException || ex is EntryPointNotFoundException
                                       || ex is InvalidCastException || ex is NotImplementedException || ex is UnauthorizedAccessException)
            {
                controls.Dispose();
                return null;
            }
        }

        private void Open(IntPtr window)
        {
            IntPtr factory = Factory("Windows.Media.SystemMediaTransportControls", new Guid("ddb0472d-c911-4a1f-86d9-dc3d71a95f5a"));
            try
            {
                var id = new Guid("99fa3ff4-1742-42a6-902e-087d41f965ec");
                IntPtr result;
                Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)Method(factory, 6))(factory, window, &id, &result));
                _controls = result;
            }
            finally { Marshal.Release(factory); }

            _display = Get(_controls, 8);
            _handlerPointer = Marshal.GetComInterfaceForObject(_handler, typeof(IButtonHandler));
            long token;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, long*, int>)Method(_controls, 32))(_controls, _handlerPointer, &token));
            _token = token;
            Put(_controls, 13, true);   // lecture
            Put(_controls, 15, true);   // stop
            Put(_controls, 17, true);   // pause
        }

        /// <summary>Rien à lire : Windows n'affiche plus rien, et les touches reviennent aux autres applications.</summary>
        public void Hide() => Try(() =>
        {
            Put(_controls, 7, 0);
            Put(_controls, 11, false);
        });

        public void SetState(bool playing, bool previous, bool next) => Try(() =>
        {
            Put(_controls, 11, true);
            Put(_controls, 25, previous);
            Put(_controls, 27, next);
            Put(_controls, 7, playing ? 3 : 4);
        });

        /// <summary>Ce que Windows affiche. Sans pochette, il montre l'icône de wiina.</summary>
        public void Show(bool music, string title, string artist, BitmapSource cover) => Try(() =>
        {
            Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Method(_display, 16))(_display));   // ClearAll
            Put(_display, 7, music ? 1 : 2);
            IntPtr properties = Get(_display, music ? 12 : 13);
            try
            {
                Put(properties, 7, title);
                if (music) Put(properties, 11, artist);
            }
            finally { Marshal.Release(properties); }
            if (cover != null) PutCover(cover);
            Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Method(_display, 17))(_display));   // Update
        });

        private void PutCover(BitmapSource cover)
        {
            double scale = Math.Min(1, 300.0 / Math.Max(cover.PixelWidth, cover.PixelHeight));
            var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
            encoder.Frames.Add(BitmapFrame.Create(new TransformedBitmap(cover, new ScaleTransform(scale, scale))));
            using var file = new MemoryStream();
            encoder.Save(file);

            IntPtr stream = IntPtr.Zero, random = IntPtr.Zero, factory = IntPtr.Zero, reference = IntPtr.Zero;
            try
            {
                stream = SHCreateMemStream(file.ToArray(), (int)file.Length);
                if (stream == IntPtr.Zero) return;
                var id = new Guid("905a0fe1-bc53-11df-8c49-001e4fc686da");   // IRandomAccessStream
                Check(CreateRandomAccessStreamOverStream(stream, 0, id, out random));
                factory = Factory("Windows.Storage.Streams.RandomAccessStreamReference", new Guid("857309dc-3fbf-4e7d-986f-ef3b1a07a964"));
                IntPtr result;
                Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Method(factory, 8))(factory, random, &result));
                reference = result;
                Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Method(_display, 11))(_display, reference));
            }
            finally
            {
                foreach (IntPtr pointer in new[] { reference, factory, random, stream })
                    if (pointer != IntPtr.Zero) Marshal.Release(pointer);
            }
        }

        public void Dispose()
        {
            if (_token != 0)
            {
                Hide();
                ((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Method(_controls, 33))(_controls, _token);
                _token = 0;
            }
            foreach (IntPtr pointer in new[] { _display, _controls, _handlerPointer })
                if (pointer != IntPtr.Zero) Marshal.Release(pointer);
            _display = _controls = _handlerPointer = IntPtr.Zero;
        }

        /// <summary>L'affichage de Windows est un plus : s'il tombe en panne, la lecture continue.</summary>
        private void Try(Action action)
        {
            if (_controls == IntPtr.Zero) return;
            try { action(); }
            catch (Exception ex) when (ex is ExternalException || ex is InvalidCastException || ex is NotSupportedException
                                       || ex is ArgumentException || ex is InvalidOperationException) { }
        }

        // ---- Appel des méthodes par leur numéro ----

        private static void* Method(IntPtr instance, int slot) => (*(void***)instance)[slot];

        private static void Check(int result) => Marshal.ThrowExceptionForHR(result);

        private static IntPtr Get(IntPtr instance, int slot)
        {
            IntPtr value;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Method(instance, slot))(instance, &value));
            return value;
        }

        private static void Put(IntPtr instance, int slot, int value) =>
            Check(((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Method(instance, slot))(instance, value));

        private static void Put(IntPtr instance, int slot, bool value) =>
            Check(((delegate* unmanaged[Stdcall]<IntPtr, byte, int>)Method(instance, slot))(instance, value ? (byte)1 : (byte)0));

        private static void Put(IntPtr instance, int slot, string value)
        {
            value ??= "";
            Check(WindowsCreateString(value, value.Length, out IntPtr text));
            try { Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Method(instance, slot))(instance, text)); }
            finally { WindowsDeleteString(text); }
        }

        private static IntPtr Factory(string name, Guid id)
        {
            Check(WindowsCreateString(name, name.Length, out IntPtr text));
            try
            {
                Check(RoGetActivationFactory(text, id, out IntPtr factory));
                return factory;
            }
            finally { WindowsDeleteString(text); }
        }

        /// <summary>TypedEventHandler&lt;SystemMediaTransportControls, SystemMediaTransportControlsButtonPressedEventArgs&gt;.</summary>
        [ComVisible(true), Guid("0557e996-7b23-5bae-aa81-ea0d671143a4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IButtonHandler
        {
            void Invoke(IntPtr sender, IntPtr args);
        }

        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        public sealed class Handler : IButtonHandler
        {
            private readonly MediaControls _owner;

            internal Handler(MediaControls owner) => _owner = owner;

            public void Invoke(IntPtr sender, IntPtr args)
            {
                int button;
                Check(((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Method(args, 6))(args, &button));
                _owner.Pressed?.Invoke((MediaKey)button);
            }
        }

        [DllImport("combase.dll")]
        private static extern int RoGetActivationFactory(IntPtr name, in Guid id, out IntPtr factory);

        [DllImport("combase.dll", CharSet = CharSet.Unicode)]
        private static extern int WindowsCreateString(string text, int length, out IntPtr result);

        [DllImport("combase.dll")]
        private static extern int WindowsDeleteString(IntPtr text);

        [DllImport("shlwapi.dll")]
        private static extern IntPtr SHCreateMemStream(byte[] data, int length);

        [DllImport("shcore.dll")]
        private static extern int CreateRandomAccessStreamOverStream(IntPtr stream, int options, in Guid id, out IntPtr result);
    }
}
