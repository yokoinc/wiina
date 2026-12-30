using System;
using System.Collections.Generic;
using System.Text.Json;
using static IinaWindows.Localization.Lang;

namespace IinaWindows.Mpv
{
    /// <summary>Un chapitre du fichier ou du titre de DVD en cours.</summary>
    public sealed class Chapter
    {
        public double Time { get; private set; }

        public string Name { get; private set; }

        /// <summary>Lit la propriété « chapter-list » de mpv (JSON).</summary>
        public static List<Chapter> Parse(string json)
        {
            var chapters = new List<Chapter>();
            if (string.IsNullOrEmpty(json)) return chapters;

            using var document = JsonDocument.Parse(json);
            foreach (var item in document.RootElement.EnumerateArray())
            {
                string title = item.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString().Trim() : "";
                double time = item.TryGetProperty("time", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetDouble() : 0;
                chapters.Add(new Chapter
                {
                    Time = Math.Max(0, time),
                    Name = title.Length > 0 ? title : T("chapter.n", chapters.Count + 1)
                });
            }
            return chapters;
        }

        /// <summary>Chapitre en cours à une position donnée ; null avant le premier.</summary>
        public static Chapter At(IReadOnlyList<Chapter> chapters, double time)
        {
            Chapter found = null;
            foreach (var chapter in chapters)
                if (chapter.Time <= time) found = chapter;
            return found;
        }
    }
}
