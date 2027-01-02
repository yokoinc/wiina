using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using static IinaWindows.Localization.Lang;

namespace IinaWindows.Settings
{
    /// <summary>
    /// Les plugins VST3 installés, et wiina-vst.exe, le programme à part qui ouvre leur fenêtre et mesure leur effet.
    /// Chaque mesure a son dossier dans vst, sous celui des réglages : la précédente sert encore pendant ce temps.
    /// </summary>
    public sealed class AudioPlugin : IDisposable
    {
        private static string HostPath => Path.Combine(AppContext.BaseDirectory, "wiina-vst.exe");

        /// <summary>Faux si wiina a été compilé sans ce programme.</summary>
        public static bool IsAvailable => File.Exists(HostPath);

        private static string ProfilesPath => Path.Combine(AppSettings.FolderPath, "vst");

        /// <summary>Dossier d'une mesure ; null si elle n'existe pas.</summary>
        public static string FolderOf(string profile)
        {
            if (string.IsNullOrEmpty(profile) || profile != Path.GetFileName(profile)) return null;
            string folder = Path.Combine(ProfilesPath, profile);
            return Directory.Exists(folder) ? folder : null;
        }

        public static string NameOf(string plugin) => Path.GetFileNameWithoutExtension(plugin);

        /// <summary>Plugins des dossiers prévus par le format VST3. Un plugin est un fichier, ou un dossier du même nom.</summary>
        public static List<string> Installed()
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 };
            return new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), "VST3"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Common", "VST3")
            }
            .Where(Directory.Exists)
            .SelectMany(root => Directory.EnumerateFileSystemEntries(root, "*.vst3", options))
            // Dans un dossier « X.vst3 » se cache un fichier « X.vst3 » : c'est le même plugin.
            .Where(path => !Path.GetDirectoryName(path).Contains(".vst3", StringComparison.OrdinalIgnoreCase))
            .OrderBy(NameOf, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        }

        /// <summary>Efface les mesures qui ne servent plus.</summary>
        public static void Clean(string profileInUse)
        {
            if (!Directory.Exists(ProfilesPath)) return;
            // Réglages absents ou illisibles : ces mesures peuvent encore servir, rien ne dit qu'elles sont de trop.
            if (string.IsNullOrEmpty(profileInUse)) return;
            // Les aperçus du profil gardé ne servent plus non plus.
            string kept = FolderOf(profileInUse);
            var old = Directory.GetDirectories(ProfilesPath).Where(x => Path.GetFileName(x) != profileInUse);
            if (kept != null) old = old.Concat(Directory.GetDirectories(kept, "apercu-*"));
            foreach (string folder in old)
            {
                try
                {
                    File.Delete(Path.Combine(folder, LockName));   // refusé tant qu'on y mesure, même depuis une autre fenêtre
                    Directory.Delete(folder, recursive: true);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }   // la prochaine fois
            }
        }

        /// <summary>Résultat d'une mesure : le nom de son dossier, ou la raison de l'échec (« pref.vst.error.… »).</summary>
        public sealed record Result(string Profile, string Error);

        /// <summary>Explique un échec à l'utilisateur.</summary>
        public static string Explain(string error, string name)
        {
            string reason = "pref.vst.error." + error;
            return T(T(reason) == reason ? "pref.vst.error.chargement" : reason, name);
        }

        private const string LockName = "en-cours";

        private FileStream _lock;
        private Process _process;
        private bool _disposed;
        private bool _finish;   // demandé, peut-être avant même que le programme soit lancé

        internal static bool WithoutWindow = false;   // pour les essais

        /// <summary>
        /// Ouvre la fenêtre du plugin, avec les réglages de <paramref name="previousProfile"/>, puis le mesure une fois
        /// celle-ci fermée. <paramref name="step"/> reçoit « fenetre », puis « mesure » ; <paramref name="preview"/>, un
        /// dossier à appliquer aussitôt, à chaque changement fait dans la fenêtre. Rend null si on a annulé.
        /// <paramref name="inFront"/> : wiina est toujours au premier plan, et cacherait cette fenêtre.
        /// </summary>
        public async Task<Result> Configure(string plugin, string previousProfile, bool inFront, Action<string> step, Action<string> preview)
        {
            string profile = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
            var start = new ProcessStartInfo(HostPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,    // la fermer arrête le programme, même si wiina plante
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            start.ArgumentList.Add(plugin);
            start.ArgumentList.Add(Path.Combine(ProfilesPath, profile));
            string previous = FolderOf(previousProfile);
            if (previous != null) start.ArgumentList.Add(Path.Combine(previous, "etat.bin"));
            if (inFront) start.ArgumentList.Add("--devant");
            if (WithoutWindow) start.ArgumentList.Add("--sans-fenetre");

            string error = null;   // toujours rien à la fin : le programme a planté
            bool done = false;
            try
            {
                string folder = Directory.CreateDirectory(Path.Combine(ProfilesPath, profile)).FullName;
                _lock = new FileStream(Path.Combine(folder, LockName), FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
                _process = Process.Start(start);
                AllowSetForegroundWindow(_process.Id);
                if (_finish) Finish();
                string line;
                while (!done && error == null && (line = await _process.StandardOutput.ReadLineAsync()) != null)
                {
                    if (_disposed) return null;
                    if (!line.StartsWith("wiina:", StringComparison.Ordinal)) continue;   // un plugin bavard
                    var words = line.Substring("wiina:".Length).Split(' ', 2);
                    if (words[0] == "ok") done = true;
                    else if (words[0] == "erreur" && words.Length > 1) error = words[1];
                    else if (words[0] == "apercu" && words.Length > 1) preview(words[1]);
                    else step(words[0]);
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is IOException || ex is UnauthorizedAccessException)
            {
                if (!_disposed) error = "fichier";
            }
            finally
            {
                _process?.Dispose();
                _process = null;
                _lock?.Dispose();
            }
            if (_disposed) return null;
            return done ? new Result(profile, null) : new Result(null, error ?? "plantage");
        }

        /// <summary>Ferme la fenêtre du plugin, comme si on l'avait fait à la main : la mesure commence.</summary>
        public void Finish()
        {
            _finish = true;
            try { _process?.StandardInput.Write('f'); _process?.StandardInput.Flush(); }
            catch (Exception ex) when (ex is InvalidOperationException || ex is IOException) { }   // déjà fini
        }

        /// <summary>Ramène la fenêtre du plugin devant les autres, même si wiina y est toujours (<paramref name="inFront"/>).</summary>
        public void BringToFront(bool inFront)
        {
            try
            {
                _process?.Refresh();
                IntPtr window = _process?.MainWindowHandle ?? IntPtr.Zero;
                if (window == IntPtr.Zero) return;
                if (IsIconic(window)) ShowWindow(window, 9);   // SW_RESTORE
                SetWindowPos(window, new IntPtr(inFront ? -1 : -2), 0, 0, 0, 0, 3);   // HWND_TOPMOST ou NOTOPMOST, sans la déplacer
                SetForegroundWindow(window);
            }
            catch (InvalidOperationException) { }   // déjà fini
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(int processId);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr window, int command);

        public void Dispose()
        {
            _disposed = true;
            try { _process?.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception) { }   // déjà fini
            _lock?.Dispose();
        }
    }
}
