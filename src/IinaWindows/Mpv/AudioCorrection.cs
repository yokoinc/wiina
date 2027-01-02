using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace IinaWindows.Mpv
{
    /// <summary>
    /// Applique au son l'effet d'un plugin VST3, tel que wiina-vst.exe l'a mesuré (voir AudioPlugin) : un fichier par
    /// fréquence, avec ce que devient une impulsion à gauche, puis à droite. Le plugin lui-même n'est plus nécessaire.
    /// Appelée par la fenêtre et par le thread d'événements de mpv.
    /// </summary>
    public sealed class AudioCorrection
    {
        private const string Label = "@wiina-vst";

        private readonly MpvPlayer _player;
        private readonly object _lock = new object();
        private SortedDictionary<int, Measure> _measures = new SortedDictionary<int, Measure>();
        private int _wanted = 48000;   // fréquence du son en cours
        private bool _exclusive;
        private string _applied;       // filtre en place, ou null

        /// <summary>Une mesure : son retard à rattraper, en échantillons, et ce que le plugin amplifie au plus.</summary>
        public sealed record Measure(string Path, int Delay, double Gain);

        public AudioCorrection(MpvPlayer player) => _player = player;

        /// <summary>Change de mesure ; null pour ne plus rien appliquer. False si elle ne convient pas.</summary>
        public bool Use(string folder)
        {
            lock (_lock)
            {
                _measures = Find(folder);
                // Un input.conf a pu vider la liste des filtres de mpv.
                if (_applied != null && _player.GetProperty("af")?.Contains(Label) != true) _applied = null;
                return Apply() && (folder == null || _measures.Count > 0);
            }
        }

        /// <summary>Le son change de fréquence : la mesure faite à celle-ci prend le relais, sans jamais le convertir pour rien.</summary>
        public void SetRate(int rate)
        {
            lock (_lock)
            {
                if (rate <= 0 || rate == _wanted) return;
                _wanted = rate;
                Apply();
            }
        }

        /// <summary>
        /// En mode exclusif, mpv convertit le son au format de la carte avant d'appliquer le volume : ce que le plugin
        /// amplifie saturerait, même à bas volume. On baisse alors le tout d'autant.
        /// </summary>
        public void SetExclusive(bool on)
        {
            lock (_lock)
            {
                _exclusive = on;
                Apply();
            }
        }

        /// <summary>Fréquence de la première piste audio, d'après la propriété track-list de mpv ; 0 si elle est inconnue.</summary>
        public static int RateOf(string trackList)
        {
            if (string.IsNullOrEmpty(trackList)) return 0;
            using var json = JsonDocument.Parse(trackList);
            foreach (var track in json.RootElement.EnumerateArray())
            {
                if (track.TryGetProperty("type", out var type) && type.GetString() == "audio"
                    && track.TryGetProperty("demux-samplerate", out var rate) && rate.TryGetInt32(out int value)) return value;
            }
            return 0;
        }

        /// <summary>Les mesures d'un dossier, par fréquence : correction-48000-0-1250.wav. Aucune s'il a disparu.</summary>
        public static SortedDictionary<int, Measure> Find(string folder)
        {
            var measures = new SortedDictionary<int, Measure>();
            if (folder == null || !Directory.Exists(folder)) return measures;
            foreach (string path in Directory.GetFiles(folder, "correction-*.wav"))
            {
                var parts = Path.GetFileNameWithoutExtension(path).Split('-');
                if (parts.Length == 4 && int.TryParse(parts[1], out int rate) && int.TryParse(parts[2], out int delay)
                    && int.TryParse(parts[3], out int gain) && IsComplete(path)) measures[rate] = new Measure(path, delay, gain / 1000.0);
            }
            return measures;
        }

        /// <summary>mpv accepterait un fichier abîmé, puis ne jouerait plus rien.</summary>
        private static bool IsComplete(string path)
        {
            try
            {
                using var reader = new BinaryReader(File.OpenRead(path));
                return reader.BaseStream.Length > 44 && reader.ReadUInt32() == 0x46464952   // « RIFF »
                    && reader.ReadUInt32() + 8L == reader.BaseStream.Length;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
        }

        private bool Apply()
        {
            string filter = Filter();
            if (filter == _applied) return true;
            _applied = filter;
            if (filter == null) return _player.Command("af", "remove", Label);
            if (_player.Command("af", "add", filter)) return true;

            _applied = null;
            _player.Command("af", "remove", Label);   // celui d'avant ne conviendrait plus
            return false;
        }

        private string Filter()
        {
            if (_measures.Count == 0) return null;
            // Fréquence sans mesure, comme 32 kHz : celle juste au-dessus, sinon la plus haute.
            int rate = _measures.Keys.Where(x => x >= _wanted).DefaultIfEmpty(_measures.Keys.Last()).First();
            var measure = _measures[rate];

            string before = "", after = "";
            if (measure.Delay > 0)
            {
                before = $",apad=pad_len={measure.Delay}";
                after = $",atrim=start_sample={measure.Delay},asetpts=PTS-{measure.Delay}/{rate}/TB";
            }
            if (_exclusive && measure.Gain > 1)
                after += ",volume=" + (1 / measure.Gain).ToString("0.####", CultureInfo.InvariantCulture) + ":precision=float";

            // Quatre chemins : de chaque voie d'entrée vers chaque voie de sortie. irnorm=-1 garde le niveau mesuré.
            string graph = $"aformat=sample_fmts=fltp:sample_rates={rate}:channel_layouts=stereo{before},pan=4.0|c0=c0|c1=c0|c2=c1|c3=c1[sound];"
                + $"amovie={Escape(measure.Path)},aformat=channel_layouts=4.0[response];"
                + $"[sound][response]afir=irnorm=-1:irfmt=input,pan=stereo|c0=c0+c2|c1=c1+c3{after}";
            // %n% : longueur en octets, pour que mpv ne cherche pas à lire le chemin.
            return $"{Label}:lavfi=graph=%{Encoding.UTF8.GetByteCount(graph)}%{graph}";
        }

        /// <summary>Un chemin dans un graphe de FFmpeg : protégé une fois pour l'option, une fois pour le graphe.</summary>
        private static string Escape(string path)
        {
            string option = Protect(path.Replace('\\', '/'), "\\':");
            return Protect(option, "\\'[],;");

            static string Protect(string text, string special) =>
                string.Concat(text.Select(x => special.Contains(x) ? "\\" + x : x.ToString()));
        }
    }
}
