using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace IinaWindows.Playlist
{
    /// <summary>Fichiers M3U et PLS. mpv les lit lui-même ; on complète ici ce qu'il ne fait pas.</summary>
    public static class PlaylistFile
    {
        private static readonly string[] Extensions = { ".m3u", ".m3u8", ".pls" };

        private static readonly HashSet<string> ImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".tif", ".tiff", ".heic", ".heif", ".avif", ".jxl",
            ".jp2", ".j2k", ".qoi", ".svg", ".tga"
        };

        /// <summary>wiina n'est pas une visionneuse : une image ne sert que de pochette, que mpv trouve seul.</summary>
        public static bool IsImage(string path) => ImageExtensions.Contains(Path.GetExtension(path));

        /// <summary>
        /// Vrai si le fichier est une liste de titres. Un .m3u8 peut aussi décrire un flux vidéo découpé en
        /// morceaux (HLS) : il se lit alors comme une vidéo.
        /// </summary>
        public static bool IsTitleList(string path)
        {
            if (!Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)) return false;
            try { return !File.ReadLines(path).Take(100).Any(x => x.StartsWith("#EXT-X-", StringComparison.Ordinal)); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
        }

        /// <summary>
        /// Donne à <paramref name="load"/> un fichier que mpv sait lire. mpv exige « #EXTM3U » seul en première ligne ;
        /// les listes de chaînes y ajoutent des attributs et d'autres l'omettent : on passe alors par une copie corrigée.
        /// </summary>
        public static bool WithReadablePath(string path, Func<string, bool> load)
        {
            string copy = null;
            try
            {
                if (!Path.GetExtension(path).Equals(".pls", StringComparison.OrdinalIgnoreCase)
                    && File.ReadLines(path).FirstOrDefault()?.Trim() != "#EXTM3U")
                {
                    string folder = Path.GetDirectoryName(Path.GetFullPath(path));
                    var lines = ReadText(path).TrimStart('\uFEFF').Split('\n').Select(x => x.Trim())
                        .Where(x => x.Length > 0 && !x.StartsWith("#EXTM3U", StringComparison.Ordinal))
                        .Select(x => x[0] == '#' || x.Contains("://") ? x : Path.GetFullPath(x, folder));
                    string target = Path.Combine(Path.GetTempPath(), "wiina-" + Guid.NewGuid().ToString("N") + ".m3u8");
                    copy = target;
                    File.WriteAllLines(target, lines.Prepend("#EXTM3U"));
                }
                return load(copy ?? path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) { return false; }
            finally
            {
                try { if (copy != null) File.Delete(copy); }
                catch (IOException) { }   // resté dans le dossier temporaire, que Windows nettoie
            }
        }

        /// <summary>Titres d'un PLS (TitleN), dans l'ordre de ses FileN ; null pour un autre format.</summary>
        public static List<string> PlsTitles(string path)
        {
            if (!Path.GetExtension(path).Equals(".pls", StringComparison.OrdinalIgnoreCase)) return null;
            try
            {
                var titles = new Dictionary<string, string>();
                var order = new List<string>();
                foreach (string line in ReadText(path).Split('\n'))
                {
                    var match = Regex.Match(line, @"^\s*(File|Title)(\d+)\s*=\s*(.*?)\s*$", RegexOptions.IgnoreCase);
                    if (!match.Success) continue;
                    if (match.Groups[1].Value.Equals("File", StringComparison.OrdinalIgnoreCase)) order.Add(match.Groups[2].Value);
                    else titles[match.Groups[2].Value] = match.Groups[3].Value;
                }
                return order.Select(n => titles.TryGetValue(n, out var title) ? title : "").ToList();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return null; }
        }

        /// <summary>UTF-8, sinon l'encodage occidental des anciens fichiers.</summary>
        private static string ReadText(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes); }
            catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); }
        }
    }
}
