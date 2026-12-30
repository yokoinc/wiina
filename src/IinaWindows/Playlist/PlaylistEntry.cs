using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace IinaWindows.Playlist
{
    /// <summary>Un élément de la playlist de mpv ; l'identifiant est celui que mpv lui donne.</summary>
    public sealed class PlaylistEntry
    {
        public PlaylistEntry(long id, string displayName)
        {
            Id = id;
            DisplayName = displayName;
        }

        public long Id { get; }

        public string DisplayName { get; }

        /// <summary>Nom affiché : le titre donné par la playlist, sinon le nom du fichier ou la fin de l'adresse.</summary>
        public static string NameFor(string path, string title)
        {
            if (!string.IsNullOrWhiteSpace(title)) return title.Trim();

            if (path.Contains("://") && Uri.TryCreate(path, UriKind.Absolute, out var uri))
            {
                string last = Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath.TrimEnd('/')));
                return last.Length > 0 ? last : uri.Host.Length > 0 ? uri.Host : path;
            }

            string name = Path.GetFileName(path.TrimEnd('\\', '/'));
            return name.Length > 0 ? name : path;
        }

        /// <summary>
        /// Lit la propriété « playlist » de mpv (JSON). <paramref name="current"/> reçoit la position
        /// de l'élément en cours, ou -1.
        /// </summary>
        public static List<PlaylistEntry> Parse(string json, out int current)
        {
            current = -1;
            var entries = new List<PlaylistEntry>();
            if (string.IsNullOrEmpty(json)) return entries;

            using var document = JsonDocument.Parse(json);
            foreach (var item in document.RootElement.EnumerateArray())
            {
                string Text(string key) => item.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";

                if (item.TryGetProperty("current", out var flag) && flag.ValueKind == JsonValueKind.True) current = entries.Count;
                entries.Add(new PlaylistEntry(item.GetProperty("id").GetInt64(), NameFor(Text("filename"), Text("title"))));
            }
            return entries;
        }
    }
}
