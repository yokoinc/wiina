using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace IinaWindows.Mpv
{
    /// <summary>
    /// Active les sous-titres de la langue de l'utilisateur quand l'audio est dans une autre langue, et les
    /// retire si l'audio revient dans sa langue. Un choix fait à la main pour ce fichier n'est jamais remplacé.
    /// </summary>
    public sealed class AutoSubtitles
    {
        // Sous-titres partiels (répliques étrangères, panneaux, chansons), parfois sans marqueur dans le fichier.
        private static readonly Regex PartialTitle = new Regex(@"\b(forc[eé]e?s?|forced|signs?|songs?)\b", RegexOptions.IgnoreCase);
        private static readonly Regex HearingTitle = new Regex(@"\b(sdh|cc|malentendants?|sourds?)\b", RegexOptions.IgnoreCase);

        private string _path;       // fichier pour lequel les deux valeurs suivantes sont valables
        private string _applied;    // dernière valeur de sid posée ici : si elle a changé, l'utilisateur a choisi
        private string _original;   // ce que mpv avait choisi avant nous

        /// <summary>Langue visée : la première des langues de sous-titres préférées, sinon celle de wiina.</summary>
        public static string TargetLanguage(string preferred)
        {
            string first = (preferred ?? "").Split(',')[0].Trim();
            if (first.Length == 0) return Localization.Lang.Current.Code;
            string code = MediaTrack.TwoLetterCode(first);
            return code.Length > 0 ? code : first;
        }

        /// <summary>À appeler quand un fichier est chargé, quand la piste audio change et quand les réglages changent.</summary>
        public void Update(MpvPlayer player, string language, bool enabled)
        {
            string path = player.GetProperty("path");
            if (path == null || player.IsDisc) return;   // le menu du DVD décide

            bool ours = IsAutomatic(player);
            if (!ours && player.GetProperty("options/sid") != "auto") return;

            var tracks = MediaTrack.ReadAll(player);
            var audio = tracks.FirstOrDefault(t => t.Type == "audio" && t.Selected);
            if (audio == null || audio.Language == "") return;   // langue inconnue : on ne devine pas

            string wanted;
            if (enabled && audio.Language != language)
            {
                var pick = Pick(tracks, language);
                if (pick == null) return;
                if (!ours)
                {
                    // mpv a pu choisir lui-même la bonne piste : au retour dans la langue, il n'en faut plus que les répliques forcées.
                    var before = tracks.FirstOrDefault(t => t.Type == "sub" && t.Selected);
                    if (before != null && before.Id == pick.Id)
                        before = tracks.FirstOrDefault(t => t.Type == "sub" && t.Language == language && t.IsForced);
                    _original = before?.Id ?? "no";
                }
                wanted = pick.Id;
            }
            else
            {
                if (!ours) return;
                wanted = _original;
            }

            if (ours && wanted == _applied) return;
            _path = path;
            _applied = wanted;
            player.SetProperty("sid", wanted);
        }

        /// <summary>Vrai si les sous-titres du fichier en cours sont ceux posés ici, et non un choix de l'utilisateur.</summary>
        public bool IsAutomatic(MpvPlayer player) =>
            _applied != null && player.GetProperty("path") == _path && player.GetProperty("options/sid") == _applied;

        /// <summary>Meilleure piste dans la langue demandée (celle qui est active si elle convient), ou null.</summary>
        private static MediaTrack Pick(IEnumerable<MediaTrack> tracks, string language)
        {
            var subs = tracks.Where(t => t.Type == "sub").ToList();
            var active = subs.FirstOrDefault(t => t.Selected);

            // Un .srt posé à côté de la vidéo n'indique pas toujours sa langue : on le garde.
            if (active != null && active.IsExternal && active.Language == "") return null;

            var full = subs.Where(t => t.Language == language && !t.IsCommentary && !IsPartial(t)).ToList();
            if (active != null && full.Contains(active)) return active;
            return full.FirstOrDefault(t => !IsForHearingImpaired(t)) ?? full.FirstOrDefault();
        }

        private static bool IsPartial(MediaTrack t) => t.IsForced || PartialTitle.IsMatch(t.Title ?? "");

        private static bool IsForHearingImpaired(MediaTrack t) => t.IsHearingImpaired || HearingTitle.IsMatch(t.Title ?? "");
    }
}
