using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using IinaWindows.Input;
using IinaWindows.Settings;
using WinForms = System.Windows.Forms;
using static IinaWindows.Localization.Lang;

namespace IinaWindows
{
    public partial class PreferencesWindow : Window
    {
        /// <summary>The edited settings; valid when the dialog returns true.</summary>
        public AppSettings Result { get; private set; }

        private readonly AppSettings _current;

        /// <summary>Touche canonique → commande, tel qu'édité dans la fenêtre.</summary>
        private Dictionary<string, string> _keys;

        /// <summary>Commande dont on attend la nouvelle touche, ou null.</summary>
        private string _capturing;

        /// <summary>Touche que la capture remplace, ou null si l'action n'en avait aucune.</summary>
        private string _capturedKey;

        public PreferencesWindow(AppSettings current)
        {
            InitializeComponent();
            // Fond Mica et barre de titre sombre (Windows 11)
            SourceInitialized += (_, __) =>
            {
                IinaWindows.Interop.WindowEffects.ApplyMica(this, IinaWindows.Interop.ThemeManager.IsDark);
                IinaWindows.Interop.WindowEffects.RoundCorners(this);
            };
            _current = current;
            _keys = current.KeyBindings != null && current.KeyBindings.Count > 0
                ? new Dictionary<string, string>(current.KeyBindings)
                : DefaultBindings.Map();
            foreach (string code in Languages)
                LanguagePanel.Children.Add(new RadioButton { Tag = code, Content = NativeName(code) });
            LoadFrom(current);
            BuildKeyRows();
            CategoryList.SelectedIndex = 0;
            Activated += (_, __) => ShowFormats();   // à jour au retour des paramètres Windows
            SubSizeSlider.ValueChanged += (_, __) => SubSizeText.Text = ((int)SubSizeSlider.Value).ToString();
            foreach (var slider in new[] { DenoiseSlider, SharpenSlider, BrightSlider, ContrastSlider, SatSlider })
                slider.ValueChanged += (_, __) => UpdateQualityLabels();
            PreviewKeyDown += OnKeyCapture;
        }

        /// <summary>« Réinitialiser » a été utilisé.</summary>
        public bool WasReset { get; private set; }

        /// <summary>Remplit les contrôles avec les réglages donnés.</summary>
        private void LoadFrom(AppSettings s)
        {
            foreach (var choice in LanguagePanel.Children.OfType<RadioButton>())
                choice.IsChecked = (string)choice.Tag == (s.Language ?? "");
            OsdCheck.IsChecked = s.ShowOsd;
            RecentsCheck.IsChecked = s.RememberRecents;

            ResumeCheck.IsChecked = s.ResumePlayback;
            LoopCheck.IsChecked = s.LoopFile;
            NextEpisodeCheck.IsChecked = s.AutoNextEpisode;
            MuteCheck.IsChecked = s.StartMuted;
            HwDecCheck.IsChecked = s.HardwareDecoding;
            TopmostCheck.IsChecked = s.AlwaysOnTop;
            VolumeSlider.Value = s.Volume;
            SubSizeSlider.Value = s.SubtitleFontSize;
            SubSizeText.Text = s.SubtitleFontSize.ToString();
            SubLangBox.Text = s.SubtitleLanguage;
            AutoSubsCheck.IsChecked = s.AutoSubtitles;
            foreach (var choice in AudioLangPanel.Children.OfType<RadioButton>())
                choice.IsChecked = (string)choice.Tag == (s.AudioLanguage ?? "");
            ScreenshotBox.Text = s.ScreenshotDirectory;

            DeinterlaceCheck.IsChecked = s.Deinterlace;
            DenoiseSlider.Value = s.Denoise;
            SharpenSlider.Value = s.Sharpen;
            BrightSlider.Value = s.Brightness;
            ContrastSlider.Value = s.Contrast;
            SatSlider.Value = s.Saturation;
            UpdateQualityLabels();
        }

        /// <summary>Affiche la valeur courante de chaque réglage de qualité à droite de son curseur.</summary>
        private void UpdateQualityLabels()
        {
            DenoiseText.Text = T("pref.level." + (int)DenoiseSlider.Value);
            SharpenText.Text = T("pref.level." + (int)SharpenSlider.Value);
            BrightText.Text = ((int)BrightSlider.Value).ToString();
            ContrastText.Text = ((int)ContrastSlider.Value).ToString();
            SatText.Text = ((int)SatSlider.Value).ToString();
        }

        /// <summary>Page Fichiers : pour quels formats wiina est déjà le lecteur par défaut, et lesquels restent.</summary>
        private void ShowFormats()
        {
            string Names(IEnumerable<string> list) => string.Join(", ", list.Select(x => x.TrimStart('.').ToUpperInvariant()));

            var current = FileAssociation.ExtensionsUsingWiina();
            var others = FileAssociation.Extensions.Except(current).ToList();
            DefaultStatusText.Text = current.Count == 0
                ? T("pref.files.none")
                : T("pref.files.current", Names(current));
            FormatsText.Text = others.Count == 0 ? "" : T("pref.files.others", Names(others));
        }

        // ---- Fenêtre sans cadre ----

        private void DragWindow_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.LeftButton == System.Windows.Input.MouseButtonState.Pressed) DragMove();
        }

        // ---- Catégories ----

        /// <summary>Affiche la page correspondant à la catégorie choisie à gauche.</summary>
        private void CategoryList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            var pages = new[] { PaneGeneral, PaneLecture, PaneVideo, PaneQuality, PaneAudio, PaneSubs, PaneKeys, PaneFiles, PaneShots };
            int index = CategoryList.SelectedIndex;
            for (int i = 0; i < pages.Length; i++)
                pages[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---- Raccourcis clavier ----

        /// <summary>Reconstruit la liste : une ligne par action, avec un bouton pour chacune de ses touches.</summary>
        private void BuildKeyRows()
        {
            KeysPanel.Children.Clear();
            foreach (var entry in DefaultBindings.Entries.GroupBy(x => x.Command).Select(g => g.First()))
            {
                var keys = _keys.Where(kv => kv.Value == entry.Command).Select(kv => kv.Key).ToList();
                if (keys.Count == 0) keys.Add(null);   // action sans touche : un bouton « Aucune »

                // Colonne de largeur fixe, partagée entre les touches de l'action.
                var buttons = new System.Windows.Controls.Primitives.UniformGrid
                {
                    Rows = 1, Width = 158, VerticalAlignment = VerticalAlignment.Center
                };
                foreach (string key in keys)
                    buttons.Children.Add(KeyButton(entry.Command, key, compact: keys.Count > 1));
                DockPanel.SetDock(buttons, Dock.Right);

                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                row.Children.Add(buttons);
                row.Children.Add(new TextBlock
                {
                    Text = T("cmd." + entry.Command),
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = (Brush)FindResource("TextBrush")
                });
                KeysPanel.Children.Add(row);
            }
        }

        private Button KeyButton(string command, string key, bool compact)
        {
            bool waiting = _capturing == command && _capturedKey == key;
            string text = waiting ? T(compact ? "pref.keys.wait.short" : "pref.keys.wait")
                : key == null ? T("pref.keys.none") : InputConfig.DisplayName(key);
            var button = new Button
            {
                Padding = new Thickness(4),
                Margin = new Thickness(8, 0, 0, 0),
                Background = (Brush)FindResource("CardBrush"),
                Content = text
            };
            button.Click += (_, __) => { _capturing = command; _capturedKey = key; BuildKeyRows(); };
            return button;
        }

        /// <summary>Capture la prochaine touche pour l'action en cours d'édition.</summary>
        private void OnKeyCapture(object sender, KeyEventArgs e)
        {
            if (_capturing == null) return;

            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            e.Handled = true;

            if (key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
            {
                _capturing = null;
                BuildKeyRows();
                return;
            }

            string canonical = InputConfig.FromKeyEvent(key, Keyboard.Modifiers);
            if (canonical == null) return;   // touche de modificateur seule : on attend la suivante

            // Seule la touche choisie est remplacée (les autres touches de l'action restent), et une
            // touche n'appelle qu'une action. On reconstruit la table pour garder l'ordre d'affichage.
            var updated = new Dictionary<string, string>();
            foreach (var kv in _keys)
            {
                if (kv.Key == _capturedKey) updated[canonical] = _capturing;
                else if (kv.Key != canonical) updated[kv.Key] = kv.Value;
            }
            updated[canonical] = _capturing;
            _keys = updated;
            _capturing = null;
            BuildKeyRows();
        }

        private void ResetKeys_Click(object sender, RoutedEventArgs e)
        {
            _keys = DefaultBindings.Map();
            _capturing = null;
            BuildKeyRows();
        }

        private void Browse_Click(object sender, RoutedEventArgs e)
        {
            using var dialog = new WinForms.FolderBrowserDialog
            {
                Description = T("pref.shots.choose"),
                UseDescriptionForTitle = true,
                SelectedPath = ScreenshotBox.Text
            };
            if (dialog.ShowDialog() == WinForms.DialogResult.OK)
                ScreenshotBox.Text = dialog.SelectedPath;
        }

        private void Associate_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Windows réserve le choix final à l'utilisateur : on enregistre wiina, puis on ouvre sa page.
                FileAssociation.Register();
                FileAssociation.OpenWindowsSettings();
            }
            catch (Exception ex)
            {
                AssociateStatus.Text = T("pref.files.failed", ex.Message);
            }
        }

        /// <summary>Remet les réglages par défaut dans les contrôles (rien n'est enregistré avant OK).</summary>
        private void Reset_Click(object sender, RoutedEventArgs e)
        {
            var defaults = new AppSettings
            {
                // On garde la taille de fenêtre et le dossier de captures actuels
                WindowWidth = _current.WindowWidth,
                WindowHeight = _current.WindowHeight
            };
            LoadFrom(defaults);
            WasReset = true;
            ResetKeys_Click(sender, e);
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            Result = _current.Clone();   // keeps window size and other untouched fields
            Result.Language = (string)LanguagePanel.Children.OfType<RadioButton>().FirstOrDefault(x => x.IsChecked == true)?.Tag ?? "";
            Result.ShowOsd = OsdCheck.IsChecked == true;
            Result.RememberRecents = RecentsCheck.IsChecked == true;
            Result.ResumePlayback = ResumeCheck.IsChecked == true;
            Result.LoopFile = LoopCheck.IsChecked == true;
            Result.AutoNextEpisode = NextEpisodeCheck.IsChecked == true;
            Result.StartMuted = MuteCheck.IsChecked == true;
            Result.HardwareDecoding = HwDecCheck.IsChecked == true;
            Result.AlwaysOnTop = TopmostCheck.IsChecked == true;
            Result.Volume = VolumeSlider.Value;
            Result.SubtitleFontSize = (int)SubSizeSlider.Value;
            Result.SubtitleLanguage = SubLangBox.Text.Trim();
            Result.AutoSubtitles = AutoSubsCheck.IsChecked == true;
            var audioChoice = AudioLangPanel.Children.OfType<RadioButton>().FirstOrDefault(x => x.IsChecked == true);
            if (audioChoice != null) Result.AudioLanguage = (string)audioChoice.Tag;   // sinon : langue saisie à la main, gardée
            Result.ScreenshotDirectory = ScreenshotBox.Text.Trim();
            Result.Deinterlace = DeinterlaceCheck.IsChecked == true;
            Result.Denoise = (int)DenoiseSlider.Value;
            Result.Sharpen = (int)SharpenSlider.Value;
            Result.Brightness = (int)BrightSlider.Value;
            Result.Contrast = (int)ContrastSlider.Value;
            Result.Saturation = (int)SatSlider.Value;

            // Raccourcis par défaut : on n'enregistre rien, pour suivre les évolutions des défauts.
            var defaults = DefaultBindings.Map();
            bool isDefault = defaults.Count == _keys.Count
                && defaults.All(kv => _keys.TryGetValue(kv.Key, out var v) && v == kv.Value);
            Result.KeyBindings = isDefault ? new Dictionary<string, string>() : new Dictionary<string, string>(_keys);

            DialogResult = true;
        }
    }
}
