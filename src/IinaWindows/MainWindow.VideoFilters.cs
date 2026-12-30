using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using IinaWindows.Mpv;

namespace IinaWindows
{
    // Les filtres d'image. Le rendu logiciel de mpv ne sait ni convertir le HDR, ni redresser une vidéo de téléphone,
    // ni appliquer luminosité, contraste, saturation et gamma : c'est fait ici, avant l'affichage.
    public partial class MainWindow
    {
        // Luminosité, contraste, saturation et gamma, de -100 à 100. mpv n'en sait rien : son filtre HDR les appliquerait
        // avant de convertir l'image, avec un résultat faux et des sauts de lumière.
        private readonly Dictionary<string, double> _pictureLevels = new Dictionary<string, double>
        {
            { "brightness", 0 }, { "contrast", 0 }, { "saturation", 0 }, { "gamma", 0 }
        };

        private string _hdrFilter = "";        // vide si le film n'est pas en HDR
        private string _thumbHdrFilter = "";
        private bool? _hdrSupported;           // la carte graphique sait le convertir ; essayé au premier film HDR
        private bool _isRgb;                   // image PNG ou GIF, pochette, certaines captures d'écran filmées
        private int _rotation;                 // degrés, tels que la vidéo les demande
        private string _filterChain = "";      // celles en place dans le lecteur et dans les aperçus
        private string _thumbFilterChain = "";

        /// <summary>L'image du fichier a changé de nature : HDR ou non, tournée ou non.</summary>
        /// <param name="source">Propriété video-params de mpv, en JSON.</param>
        private void UpdateVideoSource(string source)
        {
            string filter = "", thumbFilter = "";
            using (var json = JsonDocument.Parse(source))
            {
                var video = json.RootElement;
                // Incomplet entre deux fichiers : on garde alors les filtres, le suivant en aura peut-être besoin.
                if (video.ValueKind != JsonValueKind.Object || !video.TryGetProperty("gamma", out var gamma)) return;

                _isRgb = video.TryGetProperty("colormatrix", out var matrix) && matrix.GetString() == "rgb";
                _rotation = video.TryGetProperty("rotate", out var rotate) ? rotate.GetInt32() : 0;
                if ((gamma.GetString() == "pq" || gamma.GetString() == "hlg") && video.TryGetProperty("dw", out var dw) && video.TryGetProperty("dh", out var dh))
                {
                    int width = dw.GetInt32(), height = dh.GetInt32();
                    if (_rotation % 180 == 90) (width, height) = (height, width);   // ce filtre redresse aussi l'image

                    // Inutile de dépasser le plus grand écran : renvoyer une image 4K depuis la carte coûte cher.
                    var screens = System.Windows.Forms.Screen.AllScreens;
                    filter = HdrFilter(width, height, screens.Max(x => x.Bounds.Width), screens.Max(x => x.Bounds.Height));
                    thumbFilter = HdrFilter(width, height, ThumbW, ThumbH);
                }
            }

            // Le filtre « gpu » fait planter mpv si Vulkan manque. « libplacebo », qui a les mêmes besoins, échoue
            // proprement ; mais il ralentit trop les sauts pour servir à la lecture.
            if (filter != "" && _hdrSupported == null)
            {
                _hdrSupported = _player.Command("vf", "set", "lavfi=[libplacebo]");
                _filterChain = null;   // à remettre
            }
            if (_hdrSupported == false) filter = thumbFilter = "";

            // Le filtre dessine lui-même les sous-titres, et oublie de le signaler quand on l'enlève : le film suivant
            // n'en aurait plus. Le filtre « sub », lui, rend la main à l'affichage normal en partant.
            if (filter == "" && _hdrFilter != "") _player.Command("vf", "set", "sub");

            _hdrFilter = filter;
            _thumbHdrFilter = thumbFilter;
            ApplyVideoFilters();
        }

        private static string HdrFilter(int width, int height, int maxW, int maxH)
        {
            var (w, h) = MpvPlayer.FitSize(width, height, maxW, maxH);
            return $"gpu=w={w}:h={h}";
        }

        /// <summary>Met en place les filtres voulus, s'ils ont changé.</summary>
        private void ApplyVideoFilters()
        {
            string chain = VideoFilterChain();
            if (chain != _filterChain)
            {
                _filterChain = chain;
                _player.SetProperty("vf", chain);
            }

            string thumbChain = Join(_thumbHdrFilter, _thumbHdrFilter == "" ? RotationFilter() : "");
            if (_thumbs == null || thumbChain == _thumbFilterChain) return;
            _thumbFilterChain = thumbChain;
            _thumbs.SetProperty("vf", thumbChain);

            // Les premiers aperçus ont pu être préparés sans le bon filtre.
            _prefetchCts?.Cancel();
            _thumbCache.Clear();
            if (_prefetchDuration > 0) StartPrefetch();
        }

        private string VideoFilterChain()
        {
            var filters = new List<string>();
            if (_settings.Denoise == 1) filters.Add("hqdn3d=1.5:1.5:6:6");
            else if (_settings.Denoise == 2) filters.Add("hqdn3d=4:3:6:4.5");
            if (_settings.Sharpen == 1) filters.Add("unsharp=5:5:0.6:5:5:0");
            else if (_settings.Sharpen == 2) filters.Add("unsharp=5:5:1.2:5:5:0");
            string levels = LevelsFilter();
            if (levels != "") filters.Add(levels);
            // ffmpeg convertirait le RVB, que sort aussi le filtre HDR, avec la matrice de la vidéo SD : couleurs décalées.
            if ((_hdrFilter != "" || _isRgb) && filters.Count > 0) filters.Insert(0, "scale=out_color_matrix=bt709:out_range=tv,format=yuv444p");
            // Et mpv éclaircirait les noirs d'une image qui n'est plus en RVB mais reste marquée sRVB.
            if (_hdrFilter == "" && _isRgb && filters.Count > 0) filters.Insert(1, "setparams=color_trc=bt709");

            string quality = filters.Count == 0 ? "" : "lavfi=[" + string.Join(",", filters) + "]";
            return Join(_hdrFilter, quality, _hdrFilter == "" ? RotationFilter() : "");
        }

        private static string Join(params string[] filters) => string.Join(",", filters.Where(x => x != ""));

        /// <summary>Redresse une vidéo de téléphone. L'angle est remis à zéro, sinon les captures seraient tournées deux fois.</summary>
        private string RotationFilter()
        {
            string filter = _rotation switch { 90 => "transpose=clock", 180 => "hflip,vflip", 270 => "transpose=cclock", _ => "" };
            return filter == "" ? "" : "lavfi=[" + filter + "],format=rotate=0";
        }

        private double PictureLevel(string name) => _pictureLevels[name];

        /// <summary>Exécute une commande comme « add brightness 1 » ou « set gamma 0 » ; false si c'en est une autre.</summary>
        private bool TryChangePictureLevel(string command)
        {
            var words = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length != 3 || (words[0] != "add" && words[0] != "set") || !_pictureLevels.ContainsKey(words[1])) return false;
            if (!double.TryParse(words[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double value)) return false;

            if (words[0] == "add") value += _pictureLevels[words[1]];
            _pictureLevels[words[1]] = Math.Clamp(value, -100, 100);
            ApplyVideoFilters();
            RefreshHdrFrame();
            ShowOsdProperty(words[1]);
            return true;
        }

        /// <summary>Luminosité, contraste, saturation et gamma, avec les mêmes formules que mpv ; vide s'ils sont tous à zéro.</summary>
        private string LevelsFilter()
        {
            string Text(double value) => value.ToString("0.#####", CultureInfo.InvariantCulture);

            double brightness = PictureLevel("brightness") / 100, contrast = 1 + PictureLevel("contrast") / 100, saturation = 1 + PictureLevel("saturation") / 100;
            double gamma = Math.Exp(Math.Log(8) * PictureLevel("gamma") / 100);
            if (brightness == 0 && contrast == 1 && saturation == 1 && gamma == 1) return "";

            string light = $"clip((val-minval)/(maxval-minval)*{Text(contrast)}+{Text(brightness)},0,1)";
            if (gamma != 1) light = $"pow({light},{Text(1 / gamma)})";
            string color = $"(minval+maxval)/2+(val-(minval+maxval)/2)*{Text(contrast * saturation)}";
            // « lutyuv » suppose une plage limitée (16 à 235). Celle des téléphones est souvent pleine : on convertit avant.
            return $"scale=out_range=tv,lutyuv=y='minval+(maxval-minval)*{light}':u='{color}':v='{color}'";
        }

        /// <summary>
        /// En pause, un changement de sous-titres ou de filtre ne se voit sur un film HDR que si l'image repasse par le filtre.
        /// </summary>
        private void RefreshHdrFrame()
        {
            if (_hdrFilter != "" && _player.GetProperty("pause") == "yes") _player.Command("seek", "0", "relative+exact");
        }

        /// <summary>Le filtre HDR a déjà dessiné les sous-titres dans l'image : on les masque le temps de la capture.</summary>
        private async void ScreenshotHdrWithoutSubtitles(string command)
        {
            _player.SetProperty("sub-visibility", "no");
            RefreshHdrFrame();
            await Task.Delay(300);   // que l'image sans sous-titres arrive jusqu'à l'affichage
            bool done = _player.CommandString("no-osd " + command);
            _player.SetProperty("sub-visibility", "yes");
            RefreshHdrFrame();
            ShowOsdFor(command, done);
        }
    }
}
