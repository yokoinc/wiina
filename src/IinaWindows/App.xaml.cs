using System;
using System.IO;
using System.Linq;
using System.Windows;
using IinaWindows.Interop;

namespace IinaWindows
{
    public partial class App : Application
    {
        private SingleInstance _instance;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            ErrorReporter.Start(this);
            Localization.Lang.Use(Settings.AppSettings.Load().Language);

            string[] files = e.Args.Select(FullPath).ToArray();
            if (!SingleInstance.TryStart(files, OnFilesReceived, out _instance))
            {
                Shutdown();   // la fenêtre déjà ouverte s'en charge
                return;
            }

            ThemeManager.Start();
            var window = new MainWindow(files);
            MainWindow = window;
            window.ClosingStarted = () => _instance?.Dispose();
            window.Show();
        }

        private void OnFilesReceived(string[] files) =>
            Dispatcher.BeginInvoke(new Action(() => (MainWindow as MainWindow)?.OpenFromOutside(files)));

        /// <summary>L'autre fenêtre n'a pas le même dossier courant : les chemins doivent être complets.</summary>
        private static string FullPath(string path)
        {
            try { return Path.GetFullPath(path); }
            catch (Exception) { return path; }
        }
    }
}
