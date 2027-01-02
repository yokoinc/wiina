using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using static IinaWindows.Localization.Lang;

namespace IinaWindows
{
    // Le mode audio : pochette, titre et artiste à la place de l'image, et un mini-lecteur à la place du PiP.
    // Il suit le fichier en cours, sans réglage ni bouton.
    public partial class MainWindow
    {
        private const double MiniWidth = 380, MiniMinWidth = 320, MiniMaxWidth = 640, MiniHeight = 104;
        private const double ShortMusic = 20 * 60;   // au-delà, sans doute un livre audio ou un podcast

        private bool _music;
        private bool _hasCover;     // le fichier a une pochette
        private bool _coverDrawn;   // et mpv l'a dessinée : avant, l'image est encore celle du fichier précédent

        /// <summary>Les pistes ont changé : le fichier est-il de la musique, et a-t-il une pochette ?</summary>
        /// <param name="trackList">Propriété track-list de mpv, en JSON.</param>
        private void UpdateMusicMode(string trackList)
        {
            bool audio = false, video = false, cover = false, imageOn = false;
            string audioOn = null;
            using (var json = JsonDocument.Parse(trackList))
            {
                if (json.RootElement.ValueKind != JsonValueKind.Array) return;
                foreach (var track in json.RootElement.EnumerateArray())
                {
                    bool Is(string name) => track.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
                    string type = track.GetProperty("type").GetString();
                    if (type == "audio" && Is("selected")) audioOn = track.GetProperty("id").ToString();
                    if (type == "video") imageOn |= Is("selected");
                    if (type == "audio") audio = true;
                    else if (type == "video" && Is("albumart")) cover |= Is("selected");
                    else if (type == "video") video = true;
                }
            }
            if (!audio && !video) return;   // entre deux fichiers : on attend de connaître le suivant

            bool coverBefore = _music && _hasCover;
            _hasCover = cover;
            if (!coverBefore) _coverDrawn = false;
            SetMusicMode(audio && !video && !_player.IsDisc);
            // La pochette a pu être dessinée avant que les pistes soient connues.
            if (_music && cover && !_coverDrawn && _videoW > 0 && _drawnSincePath) OnCoverDrawn();
            LayoutMusic();
            if (audio) CheckAudioOutput(audioOn, imageOn);
        }

        private void SetMusicMode(bool on)
        {
            if (on == _music) return;
            _music = on;

            VideoImage.Visibility = on ? Visibility.Hidden : Visibility.Visible;
            ThumbImage.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            // Des liaisons, pour que le texte suive un changement de langue.
            void Label(DependencyProperty property, string key) =>
                PipButton.SetBinding(property, new Binding("[" + key + "]") { Source = Current, Mode = BindingMode.OneWay });
            Label(ToolTipProperty, on ? "mini.key" : "pip.key");
            Label(System.Windows.Automation.AutomationProperties.NameProperty, on ? "mini" : "pip");

            if (on)
            {
                // Pas d'aperçus à préparer pour de la musique.
                _prefetchCts?.Cancel();
                _thumbs?.Command("stop");
                UpdateMusicTexts();
            }
            else
            {
                LoadThumbs(_player.GetProperty("path"), null);
                OnPropertyChanged("duration", SeekSlider.Maximum);
            }
            if (_pip) ApplyPipShape(keepCorner: true);
            LayoutMusic();
        }

        /// <summary>Titre, artiste et album, tels que le fichier ou la radio les donne.</summary>
        private void UpdateMusicTexts()
        {
            if (!_music) return;
            string Tag(string name) => _player.GetProperty("metadata/by-key/" + name)?.Trim() ?? "";

            string title = _player.GetProperty("media-title") ?? "";
            if (title.Length > 0 && title == _player.GetProperty("filename")) title = Path.GetFileNameWithoutExtension(title);
            string artist = Tag("artist"), album = Tag("album");
            if (artist == "") artist = Tag("album_artist");
            string details = string.Join(" · ", new[] { artist, album }.Where(x => x != ""));

            MusicTitle.Text = MiniTitle.Text = title;
            MusicDetails.Text = MiniDetails.Text = details;
            MusicDetails.Visibility = MiniDetails.Visibility = details == "" ? Visibility.Collapsed : Visibility.Visible;
            MiniTitle.ToolTip = details == "" ? title : title + "\n" + details;
        }

        /// <summary>Une image vient d'être copiée : c'est la pochette, qui sert aussi de fond, très floue.</summary>
        private void OnCoverDrawn()
        {
            _coverDrawn = true;
            var cover = VideoImage.Source;
            MusicCover.Source = MiniCover.Source = cover;

            var visual = new DrawingVisual { Effect = new BlurEffect { Radius = 30, RenderingBias = RenderingBias.Quality } };
            using (var context = visual.RenderOpen()) context.DrawImage(cover, new Rect(-32, -32, 160, 160));   // déborde : le flou n'assombrit pas les bords
            var blurred = new RenderTargetBitmap(96, 96, 96, 96, PixelFormats.Pbgra32);
            blurred.Render(visual);
            blurred.Freeze();
            MusicBackdrop.Source = blurred;
            LayoutMusic();
        }

        /// <summary>Place la pochette selon la fenêtre, et montre la vue qui convient.</summary>
        private void LayoutMusic()
        {
            bool cover = _hasCover && _coverDrawn;
            MusicLayer.Visibility = _music ? Visibility.Visible : Visibility.Collapsed;
            MusicView.Visibility = _pip ? Visibility.Collapsed : Visibility.Visible;
            MiniView.Visibility = _pip ? Visibility.Visible : Visibility.Collapsed;
            MusicBackdrop.Visibility = MusicCover.Visibility = MiniCover.Visibility = cover ? Visibility.Visible : Visibility.Collapsed;
            MusicNote.Visibility = MiniNote.Visibility = cover ? Visibility.Collapsed : Visibility.Visible;
            if (!_music) return;

            // Mêmes coins arrondis que le cadre de la vidéo, qui ne coupe pas ce qu'il contient.
            double corner = VideoBorder.CornerRadius.TopLeft;
            MusicLayer.Clip = new RectangleGeometry(new Rect(0, 0, VideoHost.ActualWidth, VideoHost.ActualHeight), corner, corner);

            double aspect = cover && _videoW > 0 && _videoH > 0 ? (double)_videoW / _videoH : 1;
            double side = Math.Clamp(Math.Min(VideoHost.ActualHeight * 0.58, VideoHost.ActualWidth * 0.6), 80, 520);
            Fit(MusicCoverBox, MusicCover, side, aspect, 8);
            MusicNote.FontSize = Math.Round(side * 0.3);
            MusicTitle.MaxWidth = MusicDetails.MaxWidth = Math.Max(80, VideoHost.ActualWidth - 64);
            Fit(MiniCoverBox, MiniCover, MiniHeight - 24, aspect, 6);
        }

        /// <summary>Donne au cadre les proportions de la pochette, dans un carré, avec des coins arrondis.</summary>
        private static void Fit(FrameworkElement box, UIElement image, double side, double aspect, double radius)
        {
            box.Width = Math.Round(aspect >= 1 ? side : side * aspect);
            box.Height = Math.Round(aspect >= 1 ? side / aspect : side);
            image.Clip = new RectangleGeometry(new Rect(0, 0, box.Width, box.Height), radius, radius);
        }

        /// <summary>Une chanson repart du début ; un livre audio reprend où il en était, comme un film.</summary>
        private bool IsShortMusic(double duration) => _music && duration < ShortMusic;

        // ---- Mini-lecteur ----

        private void UpdateMiniPosition(double position)
        {
            if (!_music || !_pip) return;
            double duration = SeekSlider.Maximum;
            bool known = _player.GetProperty("duration") != null;   // une radio n'a pas de durée
            MiniTime.Text = FormatTime(position) + (known ? " / " + FormatTime(duration) : "");
            MiniBar.Visibility = known ? Visibility.Visible : Visibility.Hidden;
            if (MiniBar.IsMouseCaptured) return;   // le trait suit la souris
            MiniFill.Width = known && duration > 0 ? MiniBar.ActualWidth * Math.Clamp(position / duration, 0, 1) : 0;
        }

        private void UpdateMiniButtons()
        {
            int.TryParse(_player.GetProperty("playlist-pos"), out int index);
            MiniPrevious.IsEnabled = index > 0;
            MiniNext.IsEnabled = index >= 0 && index < _playlist.Count - 1;
        }

        private void MiniPrevious_Click(object sender, RoutedEventArgs e) => RunCommand("playlist-prev");

        private void MiniNext_Click(object sender, RoutedEventArgs e) => RunCommand("playlist-next");

        // Un clic sur un bouton grisé irait à la fenêtre : deux de suite fermeraient le mini-lecteur.
        private void MiniButtons_MouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

        private void MiniBar_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateMiniPosition(SeekSlider.Value);

        private void MiniBar_MouseDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;   // sinon la fenêtre partirait avec la souris
            MiniBar.CaptureMouse();
            MiniFill.Width = MiniBar.ActualWidth * MiniBarPart(e);
        }

        private void MiniBar_MouseMove(object sender, MouseEventArgs e)
        {
            if (MiniBar.IsMouseCaptured) MiniFill.Width = MiniBar.ActualWidth * MiniBarPart(e);
        }

        /// <summary>Saute au relâchement seulement : en glissant jusqu'au bout, on passerait plusieurs chansons.</summary>
        private void MiniBar_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!MiniBar.IsMouseCaptured) return;
            double part = MiniBarPart(e);
            MiniBar.ReleaseMouseCapture();
            _player.Command("seek", (part * SeekSlider.Maximum).ToString(CultureInfo.InvariantCulture), "absolute");
        }

        private double MiniBarPart(MouseEventArgs e) =>
            MiniBar.ActualWidth <= 0 ? 0 : Math.Clamp(e.GetPosition(MiniBar).X / MiniBar.ActualWidth, 0, 1);
    }
}
