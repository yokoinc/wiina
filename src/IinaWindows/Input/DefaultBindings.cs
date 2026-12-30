using System;
using System.Collections.Generic;

namespace IinaWindows.Input
{
    /// <summary>
    /// Raccourcis par défaut : ceux de mpv (etc/input.conf, lignes commentées = défauts).
    /// Les commandes "app:" sont gérées par la fenêtre, car mpv n'a pas d'équivalent.
    /// Une lettre majuscule s'écrit "Shift+x" : c'est la forme que la comparaison attend.
    /// </summary>
    public static class DefaultBindings
    {
        /// <summary>
        /// Touche et commande ; le libellé des préférences est le texte « cmd.<commande> » de Localization. Une commande peut revenir
        /// avec une autre touche : les préférences réunissent alors ses touches sur une ligne.
        /// </summary>
        public static readonly (string Key, string Command)[] Entries =
        {
            // Lecture et navigation
            ("SPACE", "cycle pause"),
            ("LEFT", "seek -5"),
            ("RIGHT", "seek 5"),
            ("UP", "seek 60"),
            ("DOWN", "seek -60"),
            ("Shift+LEFT", "no-osd seek -1 exact"),
            ("Shift+RIGHT", "no-osd seek 1 exact"),
            ("Shift+UP", "no-osd seek 5 exact"),
            ("Shift+DOWN", "no-osd seek -5 exact"),
            ("Shift+PGUP", "seek 600"),
            ("Shift+PGDWN", "seek -600"),
            ("HOME", "seek 0 absolute"),
            ("PGUP", "add chapter 1"),
            ("PGDWN", "add chapter -1"),
            ("Shift+BS", "revert-seek"),
            (".", "frame-step"),
            (",", "frame-back-step"),
            (">", "playlist-next"),
            ("<", "playlist-prev"),

            // Vitesse
            ("[", "multiply speed 1/1.1"),
            ("]", "multiply speed 1.1"),
            ("{", "multiply speed 0.5"),
            ("}", "multiply speed 2.0"),
            ("BS", "set speed 1"),

            // Son
            ("m", "cycle mute"),
            ("0", "add volume 2"),
            ("KP_MULTIPLY", "add volume 2"),
            ("9", "add volume -2"),
            ("KP_DIVIDE", "add volume -2"),

            // Sous-titres
            ("j", "cycle sub"),
            ("Shift+j", "cycle sub down"),
            ("v", "cycle sub-visibility"),
            ("Ctrl+LEFT", "no-osd sub-seek -1"),
            ("Ctrl+RIGHT", "no-osd sub-seek 1"),
            ("z", "add sub-delay -0.1"),
            ("x", "add sub-delay 0.1"),
            ("r", "add sub-pos -1"),
            ("t", "add sub-pos +1"),
            ("Shift+g", "add sub-scale 0.1"),
            ("Shift+f", "add sub-scale -0.1"),

            // Image
            ("1", "add contrast -1"),
            ("2", "add contrast 1"),
            ("3", "add brightness -1"),
            ("4", "add brightness 1"),
            ("5", "add gamma -1"),
            ("6", "add gamma 1"),
            ("7", "add saturation -1"),
            ("8", "add saturation 1"),
            ("b", "cycle deband"),
            ("d", "cycle deinterlace"),

            // Fenêtre et affichage
            ("f", "cycle fullscreen"),
            ("ESC", "set fullscreen no"),
            ("Ctrl+p", "app:pip"),
            ("Shift+t", "cycle ontop"),
            ("o", "show-progress"),
            ("Shift+l", "cycle-values loop-file inf no"),
            ("l", "ab-loop"),

            // Captures
            ("s", "screenshot"),
            ("Shift+s", "screenshot video"),
            ("Ctrl+s", "screenshot window"),

            // Application
            ("q", "app:quit"),
            ("Ctrl+o", "app:open"),
            ("Ctrl+,", "app:preferences"),
        };

        /// <summary>Construit la table touche canonique → commande.</summary>
        public static Dictionary<string, string> Map()
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in Entries)
                map[Input.InputConfig.Normalize(entry.Key)] = entry.Command;
            return map;
        }
    }
}
