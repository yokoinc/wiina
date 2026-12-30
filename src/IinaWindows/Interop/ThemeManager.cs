using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace IinaWindows.Interop
{
    /// <summary>
    /// Thème clair ou sombre, suivant le réglage de Windows (Paramètres > Couleurs).
    /// Change la couleur des pinceaux partagés de App.xaml : toute l'interface se met à jour.
    /// </summary>
    public static class ThemeManager
    {
        private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        /// <summary>Vrai en thème sombre (valeur par défaut).</summary>
        public static bool IsDark { get; private set; } = true;

        /// <summary>Levée après chaque changement de thème.</summary>
        public static event Action ThemeChanged;

        private sealed class Palette
        {
            public string Bg, Card, Panel, Border, Edge, Text, Muted, Accent, Selection, Hover, Track, Tooltip;
        }

        private static readonly Palette Dark = new Palette
        {
            Bg = "#FF0B0B0C", Card = "#E62C2C2C", Panel = "#E81E1E1E", Border = "#14FFFFFF",
            Edge = "#14FFFFFF", Text = "#FFF3F3F3", Muted = "#FFA0A0A8", Accent = "#FF4CC2FF",
            Selection = "#FF23405F", Hover = "#17FFFFFF", Track = "#FF45454B", Tooltip = "#FF2C2C2C"
        };

        private static readonly Palette Light = new Palette
        {
            Bg = "#FFF3F3F3", Card = "#E6FFFFFF", Panel = "#E8F6F6F6", Border = "#14000000",
            Edge = "#14000000", Text = "#FF1B1B1F", Muted = "#FF5F5F68", Accent = "#FF0067C0",
            Selection = "#FFCCE4F7", Hover = "#0F000000", Track = "#FFB0B0B8", Tooltip = "#FFFFFFFF"
        };

        /// <summary>Applique le thème du système et suit ensuite ses changements.</summary>
        public static void Start()
        {
            Apply(ReadSystemIsDark());

            Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e) =>
            {
                if (e.Category != UserPreferenceCategory.General) return;
                Application.Current.Dispatcher.BeginInvoke(new Action(() => Apply(ReadSystemIsDark())));
            };
        }

        private static bool ReadSystemIsDark()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey))
                {
                    object light = key?.GetValue("AppsUseLightTheme");
                    return !(light is int value && value != 0);
                }
            }
            catch (Exception)
            {
                return true;   // lecture impossible : on reste sur le thème sombre
            }
        }

        public static void Apply(bool dark)
        {
            IsDark = dark;
            Fill(Application.Current.Resources, dark ? Dark : Light);
            ThemeChanged?.Invoke();
        }

        /// <summary>Met le thème sombre dans une partie de l'interface, quel que soit celui de Windows.</summary>
        public static void UseDark(ResourceDictionary resources) => Fill(resources, Dark);

        private static void Fill(ResourceDictionary resources, Palette p)
        {
            Set(resources, "BgBrush", p.Bg);
            Set(resources, "CardBrush", p.Card);
            Set(resources, "PanelBrush", p.Panel);
            Set(resources, "BorderBrush0", p.Border);
            Set(resources, "EdgeBrush", p.Edge);
            Set(resources, "TextBrush", p.Text);
            Set(resources, "MutedBrush", p.Muted);
            Set(resources, "AccentBrush", p.Accent);
            Set(resources, "SelectionBrush", p.Selection);
            Set(resources, "HoverBrush", p.Hover);
            Set(resources, "TrackBrush", p.Track);
            Set(resources, "TooltipBrush", p.Tooltip);
        }

        /// <summary>
        /// Remplace le pinceau de la ressource. Les pinceaux de App.xaml sont figés (non modifiables),
        /// donc on en crée un nouveau : les éléments en {DynamicResource} se mettent à jour.
        /// </summary>
        private static void Set(ResourceDictionary resources, string key, string hex)
        {
            Color color = (Color)ColorConverter.ConvertFromString(hex);
            resources[key] = new SolidColorBrush(color);
        }
    }
}
