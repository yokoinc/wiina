using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using static IinaWindows.Localization.Lang;

namespace IinaWindows.Mpv
{
    /// <summary>Une piste audio ou sous-titres du fichier en cours, telle que mpv la décrit (track-list).</summary>
    public sealed class MediaTrack
    {
        public string Type { get; private set; }
        public string Id { get; private set; }
        public bool Selected { get; private set; }

        /// <summary>Langue sur deux lettres (fr, en, ja…), vide si le fichier ne l'indique pas.</summary>
        public string Language { get; private set; }

        public string Title { get; private set; }

        /// <summary>Marquée « langue originale » dans le fichier.</summary>
        public bool IsOriginal { get; private set; }

        public bool IsCommentary { get; private set; }

        public bool IsForced { get; private set; }

        public bool IsHearingImpaired { get; private set; }

        /// <summary>Vrai pour un fichier séparé (.srt…), faux pour une piste contenue dans la vidéo.</summary>
        public bool IsExternal { get; private set; }

        /// <summary>Nom principal : langue et titre, ou « Piste N » si le fichier n'indique rien.</summary>
        public string Name { get; private set; }

        /// <summary>Précisions : codec, canaux, forcé, fichier externe.</summary>
        public string Details { get; private set; }

        // Codes ISO 639-2 « bibliographiques », fréquents dans les MKV mais inconnus de .NET.
        private static readonly Dictionary<string, string> LegacyCodes = new Dictionary<string, string>
        {
            { "fre", "fr" }, { "ger", "de" }, { "dut", "nl" }, { "chi", "zh" }, { "cze", "cs" },
            { "gre", "el" }, { "rum", "ro" }, { "per", "fa" }, { "slo", "sk" }, { "ice", "is" },
            { "alb", "sq" }, { "arm", "hy" }, { "baq", "eu" }, { "geo", "ka" }, { "mac", "mk" },
            { "may", "ms" }, { "wel", "cy" }, { "bur", "my" }, { "tib", "bo" }
        };

        public static List<MediaTrack> ReadAll(MpvPlayer player)
        {
            var tracks = new List<MediaTrack>();
            int.TryParse(player.GetProperty("track-list/count"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int count);

            for (int i = 0; i < count; i++)
            {
                string prefix = "track-list/" + i.ToString(CultureInfo.InvariantCulture) + "/";
                string Get(string name) => player.GetProperty(prefix + name);

                string type = Get("type");
                if (type != "audio" && type != "sub") continue;

                string id = Get("id");
                string lang = Get("lang"), title = Get("title");
                var name = new[] { LanguageName(lang), title }.Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();

                var details = new List<string>();
                string codec = Get("codec");
                if (!string.IsNullOrEmpty(codec)) details.Add(CodecName(codec));
                if (type == "audio") details.Add(ChannelName(Get("demux-channel-count")));
                if (Get("forced") == "yes") details.Add(T("tracks.forced"));
                if (Get("external") == "yes") details.Add(T("tracks.external"));

                tracks.Add(new MediaTrack
                {
                    Type = type,
                    Id = id,
                    Selected = Get("selected") == "yes",
                    Language = TwoLetterCode(lang),
                    Title = title,
                    IsOriginal = Get("original") == "yes",
                    IsCommentary = Get("commentary") == "yes",
                    IsForced = Get("forced") == "yes",
                    IsHearingImpaired = Get("hearing-impaired") == "yes",
                    IsExternal = Get("external") == "yes",
                    Name = name.Length > 0 ? string.Join(" · ", name) : T("tracks.n", id),
                    Details = string.Join(", ", details.Where(x => x.Length > 0))
                });
            }
            return tracks;
        }

        private static string LanguageName(string code)
        {
            if (string.IsNullOrWhiteSpace(code) || code == "und") return "";
            var culture = FindCulture(code);
            if (culture == null) return code;

            string label = culture.DisplayName;
            return char.ToUpper(label[0], CultureInfo.CurrentCulture) + label.Substring(1);
        }

        /// <summary>Ramène fre, fra ou fr-CA à fr ; vide si la langue est absente ou inconnue.</summary>
        public static string TwoLetterCode(string code) => FindCulture(code) is { } culture ? Localization.Lang.TwoLetterCode(culture) : "";

        private static CultureInfo FindCulture(string code)
        {
            if (string.IsNullOrWhiteSpace(code) || code == "und") return null;
            string key = code.ToLowerInvariant();
            if (LegacyCodes.TryGetValue(key, out var modern)) key = modern;

            CultureInfo culture = CultureInfo.GetCultures(CultureTypes.NeutralCultures).FirstOrDefault(c =>
                c.Name.Length > 0 && (c.Name.Equals(key, StringComparison.OrdinalIgnoreCase)
                || (key.Length == 3 && c.ThreeLetterISOLanguageName == key)));
            if (culture == null)
            {
                // Code régional, par exemple fr-CA : .NET sait le nommer s'il le connaît.
                try { culture = CultureInfo.GetCultureInfo(key, predefinedOnly: true); }
                catch (CultureNotFoundException) { return null; }
            }
            return culture;
        }

        private static string CodecName(string codec)
        {
            switch (codec)
            {
                case "subrip": return "SRT";
                case "hdmv_pgs_subtitle": return "PGS";
                case "dvd_subtitle": return "VobSub";
                case "mov_text": return T("tracks.mp4text");
                case "eac3": return "E-AC3";
                default: return codec.StartsWith("pcm_", StringComparison.Ordinal) ? "PCM" : codec.ToUpperInvariant();
            }
        }

        private static string ChannelName(string count)
        {
            switch (count)
            {
                case "1": return T("tracks.mono");
                case "2": return T("tracks.stereo");
                case "6": return "5.1";
                case "8": return "7.1";
                default: return string.IsNullOrEmpty(count) ? "" : T("tracks.channels", count);
            }
        }
    }
}
