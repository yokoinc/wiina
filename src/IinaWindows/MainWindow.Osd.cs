using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using IinaWindows.Mpv;
using static IinaWindows.Localization.Lang;

namespace IinaWindows
{
    // L'OSD : une pastille sur la vidéo qui montre un instant l'effet d'un raccourci ou de la molette.
    public partial class MainWindow
    {
        private static class Glyph
        {
            public const string Play = "\uE768", Pause = "\uE769", Position = "\uE823", Speed = "\uEC4A", Mute = "\uE74F",
                Subtitles = "\uE7F0", Audio = "\uE8D6", Brightness = "\uE706", Contrast = "\uE7A1", Color = "\uE790",
                Chapter = "\uE8A4", Camera = "\uE722", Loop = "\uE8EE", Pin = "\uE718", Unpin = "\uE77A", Video = "\uE714";

            public static string Volume(double value) => value <= 0 ? "\uE992" : value < 34 ? "\uE993" : value < 67 ? "\uE994" : "\uE995";
        }

        private readonly DispatcherTimer _osdTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        private bool _osdFollowsPosition;   // la pastille montre la position : elle suit la lecture

        private void InitializeOsd() => _osdTimer.Tick += (_, __) => FadeOsd();

        /// <summary>Affiche la pastille, à la place de la précédente. <paramref name="level"/>, de 0 à 1, ajoute une petite barre.
        /// <paramref name="widest"/> est le texte le plus long du même genre : la pastille en prend la largeur, et ne bouge plus.</summary>
        private void ShowOsd(string glyph, string text, double? level = null, string widest = null)
        {
            _osdFollowsPosition = false;
            if (!_settings.ShowOsd) return;
            // Le mini-lecteur montre déjà la lecture, la position et le titre.
            if (_pip && _music && (glyph == Glyph.Play || glyph == Glyph.Pause || glyph == Glyph.Position || glyph == Glyph.Video)) return;

            // Même réglage changé plusieurs fois de suite : la pastille ne rétrécit pas entre deux.
            double width = OsdBadge.IsVisible && OsdIcon.Text == glyph ? OsdText.ActualWidth : 0;
            OsdText.MinWidth = Math.Max(width, widest == null ? 0 : TextWidth(OsdText, widest));
            OsdIcon.Text = glyph;
            OsdText.Text = text;
            OsdBar.Visibility = level.HasValue ? Visibility.Visible : Visibility.Collapsed;
            OsdFill.Width = OsdBar.Width * Math.Clamp(level ?? 0, 0, 1);

            OsdBadge.VerticalAlignment = _pip && !_music ? VerticalAlignment.Bottom : VerticalAlignment.Top;   // en PiP, les boutons sont en haut
            OsdBadge.Margin = new Thickness(_pip && _music ? 8 : 16);
            OsdBadge.BeginAnimation(OpacityProperty, null);
            OsdBadge.Visibility = Visibility.Visible;
            _osdTimer.Stop();
            _osdTimer.Start();
        }

        private void FadeOsd()
        {
            _osdTimer.Stop();
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
            fade.Completed += (_, __) =>
            {
                if (_osdTimer.IsEnabled) return;   // une autre pastille est arrivée entre-temps
                OsdBadge.Visibility = Visibility.Collapsed;
                _osdFollowsPosition = false;
            };
            OsdBadge.BeginAnimation(OpacityProperty, fade);
        }

        private void ShowOsdPosition()
        {
            if (_player.GetProperty("path") == null || _dvdMenu) return;
            double position = Number("time-pos"), duration = Number("duration");
            string text = FormatTime(position) + (duration > 0 ? " / " + FormatTime(duration) : "");
            ShowOsd(Glyph.Position, text, duration > 0 ? position / duration : (double?)null,
                duration > 0 ? FormatTime(duration) + " / " + FormatTime(duration) : null);
            _osdFollowsPosition = true;
        }

        /// <summary>Un saut n'aboutit qu'un peu après la commande : la pastille se met à jour quand la position arrive.</summary>
        private void UpdateOsdPosition(double position)
        {
            if (!_osdFollowsPosition) return;
            double duration = SeekSlider.Maximum;
            OsdText.Text = FormatTime(position) + (OsdBar.IsVisible ? " / " + FormatTime(duration) : "");
            if (duration > 0) OsdFill.Width = OsdBar.Width * Math.Clamp(position / duration, 0, 1);
        }

        private void ShowOsdVolume()
        {
            double volume = Number("volume");
            if (_player.GetProperty("mute") == "yes") ShowOsd(Glyph.Mute, T("osd.muted"));
            else ShowOsd(Glyph.Volume(volume), T("osd.volume", Math.Round(volume)), volume / VolumeSlider.Maximum, T("osd.volume", 100));
        }

        /// <summary>Montre l'effet d'une commande de mpv qui vient d'être exécutée ; rien si elle n'a pas d'équivalent ici.</summary>
        private void ShowOsdFor(string command, bool succeeded)
        {
            var words = command.Split(';')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0 || words[0] == "no-osd") return;

            switch (words[0])
            {
                case "seek":
                case "revert-seek":
                case "frame-step":
                case "frame-back-step":
                case "show-progress":
                    ShowOsdPosition();
                    break;
                case "screenshot":
                    if (_player.GetProperty("path") != null)
                        ShowOsd(Glyph.Camera, T(succeeded ? "osd.shot" : "osd.shot.failed"));
                    break;
                case "ab-loop":
                    ShowOsdLoopPoints();
                    break;
                case "add":
                case "set":
                case "cycle":
                case "multiply":
                    if (words.Length > 1) ShowOsdProperty(words[1]);
                    break;
                case "cycle-values":
                    string name = words.Skip(1).FirstOrDefault(x => x != "!reverse");
                    if (name != null) ShowOsdProperty(name);
                    break;
            }
        }

        private void ShowOsdProperty(string name)
        {
            string value = _player.GetProperty(name);
            switch (name)
            {
                case "pause":
                    if (_player.GetProperty("path") == null) return;
                    ShowOsd(value == "yes" ? Glyph.Pause : Glyph.Play, T(value == "yes" ? "osd.pause" : "osd.play"));
                    break;
                case "volume":
                case "mute":
                    ShowOsdVolume();
                    break;
                case "time-pos":
                case "percent-pos":
                    ShowOsdPosition();
                    break;
                case "speed":
                    ShowOsd(Glyph.Speed, T("osd.speed", Number(name).ToString("0.##", Current.Culture)));
                    break;
                case "chapter":
                    if (int.TryParse(value, out int chapter) && chapter >= 0 && chapter < _chapters.Count)
                        ShowOsd(Glyph.Chapter, (chapter + 1) + " / " + _chapters.Count + "   " + _chapters[chapter].Name);
                    break;
                case "aid":
                case "audio":
                    ShowOsdTrack("audio", "osd.audio", "osd.none", Glyph.Audio);
                    break;
                case "sid":
                case "sub":
                    ShowOsdTrack("sub", "osd.subs", "osd.off", Glyph.Subtitles);
                    break;
                case "sub-visibility":
                    ShowOsd(Glyph.Subtitles, T(value == "yes" ? "osd.subs.shown" : "osd.subs.hidden"));
                    break;
                case "sub-delay":
                    ShowOsd(Glyph.Subtitles, T("osd.subs.delay", Signed(Number(name), "0.0##")));
                    break;
                case "audio-delay":
                    ShowOsd(Glyph.Audio, T("osd.audio.delay", Signed(Number(name), "0.0##")));
                    break;
                case "sub-pos":
                    ShowOsd(Glyph.Subtitles, T("osd.subs.position", Math.Round(Number(name))));
                    break;
                case "sub-scale":
                    ShowOsd(Glyph.Subtitles, T("osd.subs.scale", Math.Round(Number(name) * 100)));
                    break;
                case "contrast":
                    ShowOsdAdjustment(name, Glyph.Contrast);
                    break;
                case "brightness":
                case "gamma":
                    ShowOsdAdjustment(name, Glyph.Brightness);
                    break;
                case "saturation":
                    ShowOsdAdjustment(name, Glyph.Color);
                    break;
                case "deband":
                case "deinterlace":
                    ShowOsd(Glyph.Video, T("osd." + name + (value == "no" ? ".off" : value == "auto" ? ".auto" : ".on")));
                    break;
                case "loop-file":
                    ShowOsd(Glyph.Loop, T(value == "no" ? "osd.loop.off" : "osd.loop.on"));
                    break;
                default:   // propriété choisie dans un input.conf : son nom et sa valeur, comme le ferait mpv
                    if (value != null) ShowOsd(Glyph.Video, name + " : " + value);
                    break;
            }
        }

        private void ShowOsdTrack(string type, string label, string none, string glyph)
        {
            if (_player.GetProperty("path") == null) return;
            var track = MediaTrack.ReadAll(_player).FirstOrDefault(t => t.Type == type && t.Selected);
            ShowOsd(glyph, T(label, track?.Name ?? T(none)));
        }

        /// <summary>Réglages d'image, de -100 à 100.</summary>
        private void ShowOsdAdjustment(string name, string glyph)
        {
            double value = PictureLevel(name);
            ShowOsd(glyph, T("osd." + name, Signed(value, "0")), (value + 100) / 200, T("osd." + name, "+100"));
        }

        private void ShowOsdLoopPoints()
        {
            if (_player.GetProperty("path") == null) return;
            string a = _player.GetProperty("ab-loop-a"), b = _player.GetProperty("ab-loop-b");
            if (a == null || a == "no") ShowOsd(Glyph.Loop, T("osd.ab.off"));
            else if (b == null || b == "no") ShowOsd(Glyph.Loop, T("osd.ab.a", FormatTime(Number("ab-loop-a"))));
            else ShowOsd(Glyph.Loop, T("osd.ab.b", FormatTime(Number("ab-loop-a")), FormatTime(Number("ab-loop-b"))));
        }

        private static string Signed(double value, string format)
        {
            string text = value.ToString(format, Current.Culture);
            return value > 0 ? "+" + text : text;
        }

        /// <summary>Valeur numérique d'une propriété de mpv ; 0 si elle n'est pas disponible.</summary>
        private double Number(string property) =>
            double.TryParse(_player.GetProperty(property), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : 0;
    }
}
