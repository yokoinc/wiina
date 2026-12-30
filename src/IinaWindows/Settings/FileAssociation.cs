using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using static IinaWindows.Localization.Lang;

namespace IinaWindows.Settings
{
    /// <summary>
    /// Enregistre wiina comme application capable de lire les formats vidéo, audio, ISO et playlists.
    /// Tout est écrit dans HKCU (pas besoin d'administrateur).
    /// Windows 10 et 11 interdisent de choisir le lecteur par défaut par programme (le choix est
    /// protégé par une signature) : wiina apparaît donc dans Paramètres > Applications par défaut,
    /// où l'utilisateur le choisit lui-même.
    /// </summary>
    public static class FileAssociation
    {
        public const string ProgId = "wiina.Media";
        private const string AppName = "wiina";
        private const string CapabilitiesKey = @"Software\wiina\Capabilities";

        public static readonly string[] Extensions =
        {
            ".mp4", ".mkv", ".avi", ".mov", ".webm", ".flv", ".wmv", ".m4v", ".ts", ".mpg", ".mpeg",
            ".mp3", ".flac", ".wav", ".ogg", ".m4a", ".opus", ".aac", ".iso",
            ".m3u", ".m3u8", ".pls"
        };

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        public static void Register()
        {
            string exe = Environment.ProcessPath;
            const string classes = @"Software\Classes\";

            // Type de fichier wiina : icône et commande d'ouverture.
            using (var prog = Registry.CurrentUser.CreateSubKey(classes + ProgId))
            {
                prog.SetValue("", T("assoc.type"));
                using (var icon = prog.CreateSubKey("DefaultIcon"))
                    icon.SetValue("", "\"" + exe + "\",0");
                using (var cmd = prog.CreateSubKey(@"shell\open\command"))
                    cmd.SetValue("", "\"" + exe + "\" \"%1\"");
            }

            // Entrée d'application : nom affiché et commande d'ouverture.
            using (var app = Registry.CurrentUser.CreateSubKey(classes + @"Applications\wiina.exe"))
            {
                app.SetValue("FriendlyAppName", AppName);
                using (var cmd = app.CreateSubKey(@"shell\open\command"))
                    cmd.SetValue("", "\"" + exe + "\" \"%1\"");
                using (var types = app.CreateSubKey("SupportedTypes"))
                {
                    foreach (string ext in Extensions)
                        types.SetValue(ext, "");
                }
            }

            // Ajout à « Ouvrir avec » pour chaque extension.
            foreach (string ext in Extensions)
            {
                using (var key = Registry.CurrentUser.CreateSubKey(classes + ext + @"\OpenWithProgids"))
                    key.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.None);
            }

            // Enregistrement officiel : c'est ce qui fait apparaître wiina dans
            // Paramètres > Applications > Applications par défaut.
            using (var caps = Registry.CurrentUser.CreateSubKey(CapabilitiesKey))
            {
                caps.SetValue("ApplicationName", AppName);
                caps.SetValue("ApplicationDescription", T("assoc.description"));
                using (var fa = caps.CreateSubKey("FileAssociations"))
                {
                    foreach (string ext in Extensions)
                        fa.SetValue(ext, ProgId);
                }
            }
            using (var reg = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
                reg.SetValue(AppName, CapabilitiesKey);

            const int SHCNE_ASSOCCHANGED = 0x08000000;
            SHChangeNotify(SHCNE_ASSOCCHANGED, 0, IntPtr.Zero, IntPtr.Zero);
        }

        /// <summary>Extensions pour lesquelles wiina est actuellement le lecteur par défaut.</summary>
        public static List<string> ExtensionsUsingWiina()
        {
            var result = new List<string>();
            foreach (string ext in Extensions)
            {
                // On demande à Windows le type réellement utilisé, plutôt que de lire ses clés internes.
                var buffer = new StringBuilder(260);
                uint length = (uint)buffer.Capacity;
                if (AssocQueryString(0, AssocStrProgId, ext, null, buffer, ref length) != 0) continue;

                string progId = buffer.ToString();
                if (progId == ProgId || progId.Equals(@"Applications\wiina.exe", StringComparison.OrdinalIgnoreCase))
                    result.Add(ext);
            }
            return result;
        }

        /// <summary>Ouvre la page de wiina dans Paramètres > Applications par défaut (Windows 11) ; la liste générale sinon.</summary>
        public static void OpenWindowsSettings()
        {
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=" + AppName) { UseShellExecute = true });
        }

        private const int AssocStrProgId = 20;

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, EntryPoint = "AssocQueryStringW")]
        private static extern int AssocQueryString(int flags, int str, string assoc, string extra, StringBuilder output, ref uint length);
    }
}
