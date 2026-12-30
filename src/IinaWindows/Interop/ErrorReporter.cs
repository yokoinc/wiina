using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using IinaWindows.Settings;
using static IinaWindows.Localization.Lang;

namespace IinaWindows.Interop
{
    /// <summary>Remplace la fermeture brutale par un message clair, et garde le détail dans un journal.</summary>
    public static class ErrorReporter
    {
        private const long MaxLogSize = 1 << 20;

        private static readonly object Lock = new object();
        private static bool _showing;
        private static DateTime _lastShown;

        public static string LogPath => Path.Combine(AppSettings.FolderPath, "erreurs.log");

        public static void Start(Application app)
        {
            app.DispatcherUnhandledException += OnInterfaceError;
            AppDomain.CurrentDomain.UnhandledException += (_, e) => OnFatalError(e.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (_, e) => { Log(e.Exception); e.SetObserved(); };
        }

        private static void OnInterfaceError(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Log(e.Exception);
            e.Handled = true;

            // Sans fenêtre à l'écran, continuer laisserait un wiina invisible.
            var window = Application.Current.MainWindow;
            if (window == null || !window.IsVisible)
            {
                Show(T("error.start"), e.Exception, MessageBoxImage.Error);
                Application.Current.Shutdown(1);
                return;
            }

            // Une erreur qui se répète à chaque image ne doit pas empiler les messages.
            if (_showing || DateTime.UtcNow - _lastShown < TimeSpan.FromSeconds(30)) return;
            _showing = true;
            try
            {
                Show(T("error.continue"), e.Exception, MessageBoxImage.Warning);
            }
            finally
            {
                _showing = false;
                _lastShown = DateTime.UtcNow;
            }
        }

        private static void OnFatalError(Exception ex)
        {
            Log(ex);
            Show(T("error.fatal"), ex, MessageBoxImage.Error);
        }

        private static void Show(string title, Exception ex, MessageBoxImage image) =>
            MessageBox.Show(title + "\n\n" + (ex?.Message ?? T("error.unknown")) + "\n\n" + T("error.log") + "\n" + LogPath,
                            "wiina", MessageBoxButton.OK, image);

        public static void Log(Exception ex)
        {
            try
            {
                lock (Lock)
                {
                    Directory.CreateDirectory(AppSettings.FolderPath);
                    if (File.Exists(LogPath) && new FileInfo(LogPath).Length > MaxLogSize) File.Delete(LogPath);
                    File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + ex + Environment.NewLine + Environment.NewLine);
                }
            }
            catch (Exception)
            {
                // Journal inaccessible : le message à l'écran suffit.
            }
        }
    }
}
