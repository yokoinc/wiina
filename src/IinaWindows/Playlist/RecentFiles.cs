using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using IinaWindows.Settings;

namespace IinaWindows.Playlist
{
    /// <summary>Une vidéo ouverte récemment, et l'endroit où elle a été quittée.</summary>
    public sealed class RecentFile
    {
        /// <summary>Tel que mpv l'a ouvert : il retrouve la position d'après ce chemin, à la lettre près.</summary>
        public string Path { get; set; } = "";

        public string Name { get; set; } = "";

        public double Position { get; set; }

        public double Duration { get; set; }

        /// <summary>Regardée jusqu'au bout.</summary>
        public bool Finished { get; set; }
    }

    /// <summary>Les dernières vidéos ouvertes, la plus récente d'abord, dans recents.json.</summary>
    public sealed class RecentFiles
    {
        private const int Limit = 20;

        private static string FilePath => System.IO.Path.Combine(AppSettings.FolderPath, "recents.json");

        private List<RecentFile> _items = Load();

        public IReadOnlyList<RecentFile> Items => _items;

        /// <summary>Met une vidéo en tête de liste, en gardant ce qu'on savait d'elle.</summary>
        public RecentFile Add(string path, string name)
        {
            var item = _items.FirstOrDefault(x => Same(x.Path, path)) ?? new RecentFile();
            item.Path = path;
            item.Name = name;
            _items.Remove(item);
            _items.Insert(0, item);
            if (_items.Count > Limit) _items.RemoveRange(Limit, _items.Count - Limit);
            Save();
            return item;
        }

        public void Remove(RecentFile item)
        {
            if (_items.Remove(item)) Save();
        }

        public void Clear()
        {
            _items.Clear();
            try { File.Delete(FilePath); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Save(); }
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(AppSettings.FolderPath);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(_items, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // Liste non retenue cette fois : la lecture n'a pas à en souffrir.
            }
        }

        private static List<RecentFile> Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var items = JsonSerializer.Deserialize<List<RecentFile>>(File.ReadAllText(FilePath));
                    if (items != null) return items.Where(x => !string.IsNullOrEmpty(x?.Path) && !PlaylistFile.IsImage(x.Path)).Take(Limit).ToList();
                }
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException)
            {
                // Fichier abîmé : on repart d'une liste vide.
            }
            return new List<RecentFile>();
        }

        private static bool Same(string a, string b) =>
            a.Replace('/', '\\').Equals(b.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);
    }
}
