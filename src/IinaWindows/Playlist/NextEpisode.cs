using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace IinaWindows.Playlist
{
    /// <summary>
    /// Trouve l'épisode qui suit une vidéo dans son dossier, d'après les noms de fichiers. Dans le doute, rien :
    /// mieux vaut s'arrêter que lancer une autre série ou sauter un épisode manquant.
    /// </summary>
    public static class NextEpisode
    {
        private static readonly HashSet<string> VideoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".mkv", ".avi", ".mov", ".webm", ".flv", ".wmv", ".m4v", ".ts", ".m2ts", ".mts",
            ".mpg", ".mpeg", ".vob", ".ogv", ".ogm", ".divx"
        };

        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;

        // « s » la saison, « e » l'épisode, « last » le dernier d'un fichier double (S01E03E04, S01E03-04).
        private static readonly Regex[] Tags =
        {
            new Regex(@"(?<![a-z0-9])s(?<s>\d{1,2})[ ._-]*e(?<e>\d{1,3})(?!\d)(?:[ ._-]*e(?<last>\d{1,3})|-(?<last>\d{2,3}))?(?:v\d)?(?![a-z0-9])", Options),
            new Regex(@"(?<![a-z0-9])(?<s>\d{1,2})x(?<e>\d{2,3})(?:v\d)?(?![a-z0-9])", Options),
            new Regex(@"(?<![\p{L}\p{M}])(?:saison|season)[ ._-]*(?<s>\d{1,2})[ ._,-]*(?:épisode|episode|ep|e)[ ._-]*(?<e>\d{1,4})(?:v\d)?(?![a-z0-9])", Options),
            new Regex(@"(?<![\p{L}\p{M}])(?:épisode|episode|ep|e)[ ._-]*(?<e>(?!(?:19|20)\d\d)\d{1,4})(?:v\d)?(?![a-z0-9])", Options),
        };

        // Un numéro seul : trois chiffres au plus (ni année, ni photo IMG_0012), sans lettre collée (720p, x264).
        // Quatre seulement après un tiret, « One Piece - 1071 ». Un « v2 » collé est une version corrigée.
        private static readonly Regex PlainNumber = new Regex(
            @"(?<![a-z0-9])(?:\d{1,3}|(?<= - )(?!19|20)\d{4})(?=(?:v\d)?(?![a-z0-9]))", Options);
        private static readonly Regex Version = new Regex(@"^v\d", Options);
        private static readonly Regex ListSeparator = new Regex(@"^\s*[-._)\]]", Options);
        private static readonly Regex FilmRelease = new Regex(@"(?<!\d)(?:19|20)\d\d(?!\d)|\d{3,4}p", Options);
        private static readonly Regex DateOrTime = new Regex(
            @"(?<!\d)(?:(?:19|20)\d\d[-._ ]\d{1,2}[-._ ]\d{1,2}|\d{1,2}[-._ ]\d{1,2}[-._ ](?:19|20)\d\d|\d{1,2}[-._]\d\d[-._]\d\d)(?!\d)", Options);
        private static readonly Regex DvdPart = new Regex(@"^VTS_\d\d_\d$", Options);
        private static readonly Regex Part = new Regex(@"(?<![\p{L}\p{M}])(?:partie|part|pt|cd)[ ._-]?(?<n>\d{1,2})(?![a-z0-9])", Options);
        private static readonly string[] Articles = { "le", "la", "les", "des", "the" };
        private static readonly string[] Extracts = { "sample", "trailer" };

        /// <summary>Chemin de l'épisode suivant, ou null. Lit le dossier : à appeler hors du thread de l'interface.</summary>
        public static string Find(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path) || !IsVideo(path)) return null;

                string full = Path.GetFullPath(path), folder = Path.GetDirectoryName(full);
                string next = Pick(Path.GetFileName(full), Directory.EnumerateFiles(folder).Select(Path.GetFileName));
                return next == null ? null : Path.Combine(folder, next);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                return null;   // dossier devenu inaccessible, clé retirée…
            }
        }

        /// <summary>Choisit parmi des noms de fichiers celui qui suit <paramref name="current"/>, ou null.</summary>
        public static string Pick(string current, IEnumerable<string> names)
        {
            var others = names.Where(n => IsVideo(n) && n[0] != '.' && !n.Equals(current, StringComparison.OrdinalIgnoreCase)
                                           && !Words(n).Intersect(Extracts).Except(Words(current)).Any()).ToList();
            string stem = Path.GetFileNameWithoutExtension(current);

            var episode = ParseTag(stem);

            // Un film ou un épisode en plusieurs morceaux (CD1, Partie 1) : le morceau suivant d'abord. Sauf si un
            // numéro suit, « Python Partie 1 - 02 » : c'est alors lui qui compte.
            var part = Part.Match(stem);
            if (part.Success && (episode != null ? episode.Index < part.Index : !Numbers(stem).Any(m => m.Index > part.Groups["n"].Index)))
            {
                string rest = NextPart(current, stem, part, others);
                if (rest != null) return rest;
            }

            if (episode != null)
            {
                // Le même genre de numérotation, la même série.
                var series = others.Select(n => (Name: n, Tag: ParseTag(Path.GetFileNameWithoutExtension(n))))
                                   .Where(x => x.Tag != null && x.Tag.Series == episode.Series && x.Tag.HasSeason == episode.HasSeason).ToList();

                var next = series.Where(x => x.Tag.Season == episode.Season && x.Tag.First == episode.Last + 1).Select(x => x.Name).ToList();
                bool seasonOver = !series.Any(x => x.Tag.Season == episode.Season && x.Tag.First > episode.Last);
                if (next.Count == 0 && episode.HasSeason && seasonOver)
                    next = series.Where(x => x.Tag.Season == episode.Season + 1 && x.Tag.First == 1).Select(x => x.Name).ToList();
                return Closest(current, next);
            }

            return PickByNumber(current, stem, others);
        }

        /// <summary>
        /// Sans marque d'épisode : « Série - 03 », « 01 Intro », « VTS_01_2 »… On essaie chaque numéro du nom,
        /// en partant du dernier.
        /// </summary>
        private static string PickByNumber(string current, string stem, List<string> others)
        {
            var untagged = others.Select(n => (Name: n, Stem: Path.GetFileNameWithoutExtension(n)))
                                 .Where(x => ParseTag(x.Stem) == null).ToList();
            bool counterEnded = false;   // un numéro plus à droite comptait les épisodes, et on en est au dernier

            foreach (Match number in Enumerable.Reverse(Numbers(stem)))
            {
                string series = Normalize(stem.Substring(0, number.Index));
                if (Articles.Contains(series)) continue;   // « Les 3 Frères » n'est pas suivi des « 4 Fantastiques »

                // « 8 Mile » n'est pas l'épisode 8, mais « 10 Titre » est le dixième si le dossier a un « 09 Titre ».
                bool padded = series.Length == 0 && untagged.Any(x => Numbers(x.Stem).Any(m =>
                    m.Index == number.Index && m.Length == number.Length && m.Value[0] == '0'));
                if (series.Length == 0 && !padded && !IsListed(stem, number)) continue;

                // Les fichiers au même début de nom, avec leur numéro à cet endroit et celui qui suit.
                int value = int.Parse(number.Value, CultureInfo.InvariantCulture);
                var siblings = new List<(string Name, int Value, int? Following)>();
                foreach (var (name, other) in untagged)
                {
                    var numbers = Numbers(other);
                    int at = numbers.FindIndex(m => Normalize(other.Substring(0, m.Index)) == series
                        && (series.Length > 0 || IsListed(other, m) || ((padded || number.Value[0] == '0') && m.Length == number.Length)));
                    if (at < 0) continue;
                    int? following = at + 1 < numbers.Count ? int.Parse(numbers[at + 1].Value, CultureInfo.InvariantCulture) : (int?)null;
                    siblings.Add((name, int.Parse(numbers[at].Value, CultureInfo.InvariantCulture), following));
                }

                var next = siblings.Where(x => x.Value == value + 1).ToList();
                // « Saison 1 - 10 » continue avec « Saison 2 - 01 », jamais avec « Saison 2 - 10 ».
                if (counterEnded) next = next.Where(x => x.Following == null || x.Following == 1).ToList();
                else if (next.Any(x => x.Following == 1)) next = next.Where(x => x.Following == 1).ToList();
                if (next.Count > 0) return Closest(current, next.Select(x => x.Name).ToList());

                if (siblings.Any(x => x.Value > value)) return null;   // il manque un épisode
                if (siblings.Any(x => x.Value < value)) counterEnded = true;
                if (DvdPart.IsMatch(stem)) return null;   // VTS_02 est un autre titre du DVD, pas la suite
            }
            if (counterEnded) return null;

            var part = Part.Match(stem);
            return part.Success ? NextPart(current, stem, part, untagged.Select(x => x.Name)) : null;
        }

        /// <summary>Le morceau suivant du même film : même début de nom, numéro de plus un.</summary>
        private static string NextPart(string current, string stem, Match part, IEnumerable<string> others)
        {
            string start = Normalize(stem.Substring(0, part.Index));
            int wanted = int.Parse(part.Groups["n"].Value, CultureInfo.InvariantCulture) + 1;
            return Closest(current, others.Where(n =>
            {
                string other = Path.GetFileNameWithoutExtension(n);
                var m = Part.Match(other);
                return m.Success && int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture) == wanted
                    && Normalize(other.Substring(0, m.Index)) == start;
            }).ToList());
        }

        /// <summary>Les numéros d'un nom qui peuvent compter des épisodes : ni date, ni heure, ni année.</summary>
        private static List<Match> Numbers(string stem)
        {
            var dates = DateOrTime.Matches(stem).Cast<Match>().ToList();
            return PlainNumber.Matches(stem).Cast<Match>()
                .Where(m => !dates.Any(d => m.Index >= d.Index && m.Index < d.Index + d.Length)).ToList();
        }

        /// <summary>Un numéro en tête de nom est-il celui d'une liste (« 01 Intro », « 3. Suite », « 4 ») ou un mot du titre ?</summary>
        private static bool IsListed(string stem, Match number)
        {
            string after = Version.Replace(stem.Substring(number.Index + number.Length), "", 1);
            if (after.Trim().Length == 0 || number.Value[0] == '0') return true;
            // « 12.Angry.Men.1957.1080p » : le point y remplace l'espace.
            if (after[0] == '.' && after.Length > 1 && char.IsLetter(after[1]) && FilmRelease.IsMatch(after)) return false;
            return ListSeparator.IsMatch(after);
        }

        private sealed class EpisodeTag
        {
            public string Series;
            public bool HasSeason;
            public int Season, First, Last, Index;
        }

        private static EpisodeTag ParseTag(string stem)
        {
            foreach (var pattern in Tags)
            {
                var match = pattern.Match(stem);
                if (!match.Success) continue;

                int Number(string group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);
                int first = Number("e"), last = first;
                if (match.Groups["last"].Success && Number("last") > first && Number("last") <= first + 5) last = Number("last");
                bool season = match.Groups["s"].Success;
                return new EpisodeTag
                {
                    Series = Normalize(stem.Substring(0, match.Index)),
                    HasSeason = season, Season = season ? Number("s") : 0, First = first, Last = last, Index = match.Index
                };
            }
            return null;
        }

        /// <summary>Entre plusieurs versions du même épisode, celle qui ressemble le plus au fichier en cours (VF, 1080p…).</summary>
        private static string Closest(string current, List<string> candidates)
        {
            // Un épisode en deux morceaux commence par le premier.
            int PartOf(string n)
            {
                var m = Part.Match(Path.GetFileNameWithoutExtension(n));
                return m.Success ? int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture) : 0;
            }
            if (candidates.Any(n => PartOf(n) == 1)) candidates = candidates.Where(n => PartOf(n) <= 1).ToList();

            return candidates.OrderByDescending(n => SharedWords(current, n))
                      .ThenBy(n => Words(n).Except(Words(current)).Count())
                      .ThenBy(n => n, StringComparer.OrdinalIgnoreCase)
                      .FirstOrDefault();
        }

        private static int SharedWords(string a, string b) => Words(a).Intersect(Words(b)).Count();

        private static IEnumerable<string> Words(string name) =>
            Regex.Split(name.ToLowerInvariant(), @"[^\p{L}\p{Nd}]+").Where(w => w.Length > 0);

        /// <summary>Lettres et chiffres seulement, sans casse ni accents : « The.Show » et « the show » se valent.</summary>
        private static string Normalize(string text)
        {
            var result = new StringBuilder();
            foreach (char c in text.Normalize(NormalizationForm.FormD))
                if (char.IsLetterOrDigit(c)) result.Append(char.ToLowerInvariant(c));
            return result.ToString();
        }

        private static bool IsVideo(string name) => VideoExtensions.Contains(Path.GetExtension(name));
    }
}
