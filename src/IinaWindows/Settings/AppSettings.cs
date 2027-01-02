using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace IinaWindows.Settings
{
    /// <summary>
    /// User preferences, stored as JSON in %APPDATA%\IINA-Windows\settings.json.
    /// </summary>
    public sealed class AppSettings
    {
        public double Volume { get; set; } = 100;
        public bool PlaylistVisible { get; set; } = true;
        public bool HardwareDecoding { get; set; } = true;
        public bool AlwaysOnTop { get; set; } = false;

        /// <summary>Langue de l'interface : vide pour celle de Windows, sinon le nom d'un fichier de Localization (fr, en…).</summary>
        public string Language { get; set; } = "";

        /// <summary>Montre un instant sur la vidéo l'effet des raccourcis et de la molette.</summary>
        public bool ShowOsd { get; set; } = true;

        /// <summary>Retient les dernières vidéos ouvertes, dans recents.json.</summary>
        public bool RememberRecents { get; set; } = true;

        /// <summary>Reprend la lecture à la position de la dernière fois (mpv save-position-on-quit).</summary>
        public bool ResumePlayback { get; set; } = true;

        /// <summary>Rejoue le fichier en boucle (mpv loop-file).</summary>
        public bool LoopFile { get; set; } = false;

        /// <summary>À la fin d'une vidéo, lance l'épisode suivant du même dossier.</summary>
        public bool AutoNextEpisode { get; set; } = true;

        /// <summary>Touches multimédia, et lecture en cours affichée par Windows.</summary>
        public bool MediaKeys { get; set; } = true;

        /// <summary>Démarre sans son.</summary>
        public bool StartMuted { get; set; } = false;

        /// <summary>
        /// Désentrelace les vidéos signalées comme entrelacées, les DVD surtout (mpv deinterlace=auto).
        /// Le nom dans le fichier a changé : la 0.0.0.1 enregistrait « décoché » sans qu'on l'ait choisi.
        /// </summary>
        [JsonPropertyName("AutoDeinterlace")]
        public bool Deinterlace { get; set; } = true;

        /// <summary>Réduction du bruit : 0 aucune, 1 légère, 2 forte (filtre hqdn3d).</summary>
        public int Denoise { get; set; } = 0;

        /// <summary>Netteté : 0 aucune, 1 légère, 2 forte (filtre unsharp).</summary>
        public int Sharpen { get; set; } = 0;

        /// <summary>Luminosité, contraste et saturation, de -100 à 100 (mpv).</summary>
        public int Brightness { get; set; } = 0;
        public int Contrast { get; set; } = 0;
        public int Saturation { get; set; } = 0;

        /// <summary>Taille des sous-titres en points (mpv sub-font-size, 55 par défaut).</summary>
        public int SubtitleFontSize { get; set; } = 55;

        /// <summary>Langue audio choisie d'office : vide (choix du fichier), vo, ou un code comme fr ou en.</summary>
        public string AudioLanguage { get; set; } = "";

        /// <summary>Sortie audio choisie : son nom pour mpv, vide pour celle de Windows, et celui à afficher. Voir AudioOutput.</summary>
        public string AudioDevice { get; set; } = "";
        public string AudioDeviceName { get; set; } = "";

        /// <summary>WASAPI exclusif : le son va droit à la carte, sans le mélangeur de Windows.</summary>
        public bool ExclusiveAudio { get; set; } = false;

        /// <summary>Applique au son l'effet d'un plugin VST3, comme une correction de casque. Voir AudioPlugin.</summary>
        public bool AudioPluginEnabled { get; set; } = false;

        /// <summary>Le plugin choisi, et la mesure de son effet : un dossier de vst.</summary>
        public string AudioPluginPath { get; set; } = "";
        public string AudioPluginProfile { get; set; } = "";

        /// <summary>Active les sous-titres d'office quand l'audio est dans une autre langue.</summary>
        public bool AutoSubtitles { get; set; } = true;

        /// <summary>Langue de sous-titres préférée, par exemple fr ou en. Vide = aucune préférence.</summary>
        public string SubtitleLanguage { get; set; } = "";

        /// <summary>Empty means the Pictures folder.</summary>
        public string ScreenshotDirectory { get; set; } = "";

        /// <summary>Raccourcis personnalisés (touche canonique → commande). Vide = raccourcis par défaut.</summary>
        public Dictionary<string, string> KeyBindings { get; set; } = new Dictionary<string, string>();

        public double WindowWidth { get; set; } = 960;
        public double WindowHeight { get; set; } = 600;

        public static string FolderPath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "IINA-Windows");

        public static string FilePath => Path.Combine(FolderPath, "settings.json");

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath));
                    if (loaded != null) return loaded;
                }
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException)
            {
                // Corrupt or unreadable file: fall back to defaults rather than refusing to start.
            }
            return new AppSettings();
        }

        public void Save()
        {
            Directory.CreateDirectory(FolderPath);
            var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(FilePath, json);
        }

        public AppSettings Clone()
        {
            return (AppSettings)MemberwiseClone();
        }
    }
}
