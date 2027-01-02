using System;
using System.Globalization;
using System.IO;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using IinaWindows.Interop;

namespace IinaWindows
{
    // Touches multimédia, et ce que Windows affiche de la lecture à côté du volume et sur l'écran de verrouillage.
    public partial class MainWindow
    {
        private MediaControls _media;
        private object _mediaShown;   // ce que Windows affiche déjà

        private void ApplyMediaKeys()
        {
            if (_settings.MediaKeys == (_media != null)) return;
            if (!_settings.MediaKeys)
            {
                _media.Dispose();
                _media = null;
                return;
            }
            _media = MediaControls.TryCreate(new WindowInteropHelper(this).Handle);
            if (_media == null) return;
            _media.Pressed += key => Dispatcher.BeginInvoke(new Action(() => OnMediaKey(key)));
            _mediaShown = null;
            UpdateMediaState();
            UpdateMediaInfo();
        }

        private void OnMediaKey(MediaKey key)
        {
            if (_media == null || _player.GetProperty("idle-active") == "yes") return;
            switch (key)
            {
                case MediaKey.Play:
                    _player.SetProperty("pause", "no");
                    break;
                case MediaKey.Pause:
                case MediaKey.Stop:   // celui de mpv viderait la liste
                    _player.SetProperty("pause", "yes");
                    break;
                case MediaKey.Next:
                    RunCommand("playlist-next");
                    break;
                case MediaKey.Previous:
                    RunCommand("playlist-prev");
                    break;
            }
        }

        private void UpdateMediaState()
        {
            if (_media == null) return;
            if (_player.GetProperty("idle-active") != "no" || !int.TryParse(_player.GetProperty("playlist-pos"), out int index) || index < 0)
            {
                _media.Hide();
                return;
            }
            int.TryParse(_player.GetProperty("playlist-count"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int count);
            _media.SetState(_player.GetProperty("pause") != "yes", previous: index > 0, next: index < count - 1);
        }

        /// <summary>Titre et artiste ; la pochette aussi pour la musique, mais pas d'image d'un film.</summary>
        private void UpdateMediaInfo()
        {
            if (_media == null || _player.GetProperty("idle-active") != "no") return;
            string title = CurrentTitle(), artist = CurrentArtist();
            var cover = _music && _hasCover && _coverDrawn ? MusicCover.Source as BitmapSource : null;
            var shown = (_music, title, artist, cover);
            if (shown.Equals(_mediaShown)) return;
            _mediaShown = shown;
            _media.Show(_music, title, artist, cover);
        }

        private string CurrentTitle()
        {
            string title = _player.GetProperty("media-title") ?? "";
            return title.Length > 0 && title == _player.GetProperty("filename") ? Path.GetFileNameWithoutExtension(title) : title;
        }

        private string CurrentTag(string name) => _player.GetProperty("metadata/by-key/" + name)?.Trim() ?? "";

        private string CurrentArtist()
        {
            string artist = CurrentTag("artist");
            return artist == "" ? CurrentTag("album_artist") : artist;
        }
    }
}
