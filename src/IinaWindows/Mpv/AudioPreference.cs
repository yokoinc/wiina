using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace IinaWindows.Mpv
{
    /// <summary>
    /// Langue audio choisie d'office à l'ouverture d'un fichier.
    /// Valeurs : "" (choix du fichier), "vo" (version originale) ou un code de langue (fr, en…).
    /// </summary>
    public static class AudioPreference
    {
        public const string Original = "vo";

        private static readonly Regex OriginalTitle = new Regex(@"\b(vo|vost\w*|original\w*)\b", RegexOptions.IgnoreCase);

        /// <summary>Valeur de l'option alang de mpv ; il ne connaît pas la notion de VO.</summary>
        public static string ToAlang(string preference) =>
            string.IsNullOrEmpty(preference) || preference == Original ? "" : preference;

        /// <summary>Piste à activer, ou null s'il faut garder celle de mpv.</summary>
        public static MediaTrack Pick(IEnumerable<MediaTrack> tracks, string preference)
        {
            if (string.IsNullOrEmpty(preference)) return null;
            var audio = tracks.Where(t => t.Type == "audio" && !t.IsCommentary).ToList();

            if (preference != Original)
            {
                // Si la piste active est déjà dans la bonne langue, on n'y touche pas.
                var matching = audio.Where(t => t.Language == preference).ToList();
                return matching.Any(t => t.Selected) ? null : matching.FirstOrDefault();
            }

            // VO, du plus sûr au moins sûr : marqueur du fichier, titre de la piste, première piste non française.
            var pick = audio.FirstOrDefault(t => t.IsOriginal)
                ?? audio.FirstOrDefault(t => OriginalTitle.IsMatch(t.Title ?? ""))
                ?? audio.FirstOrDefault(t => t.Language != "" && t.Language != "fr");
            return pick == null || pick.Selected ? null : pick;
        }

        /// <summary>
        /// Applique la préférence au fichier en cours. À l'ouverture (<paramref name="force"/> faux), une piste
        /// déjà choisie pour ce fichier (reprise de lecture) est respectée.
        /// </summary>
        public static void Apply(MpvPlayer player, string preference, bool force)
        {
            if (string.IsNullOrEmpty(preference)) return;
            if (!force && player.GetProperty("options/aid") != "auto") return;

            var track = Pick(MediaTrack.ReadAll(player), preference);
            if (track != null) player.SetProperty("aid", track.Id);
        }
    }
}
