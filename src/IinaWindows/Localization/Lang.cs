using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Data;
using System.Windows.Markup;

namespace IinaWindows.Localization
{
    /// <summary>
    /// Textes de l'interface, un fichier JSON par langue dans ce dossier. Pour en ajouter une : copier en.json sous
    /// son code (es.json, pt-BR.json) et le traduire, rien d'autre. Voir TRANSLATING.md.
    /// </summary>
    public sealed class Lang : INotifyPropertyChanged
    {
        private const string Prefix = "lang.", Suffix = ".json";
        private const string Fallback = "en";

        /// <summary>Codes des langues disponibles : les fichiers JSON inclus dans le programme.</summary>
        public static readonly string[] Languages = typeof(Lang).Assembly.GetManifestResourceNames()
            .Where(x => x.StartsWith(Prefix, StringComparison.Ordinal) && x.EndsWith(Suffix, StringComparison.Ordinal))
            .Select(x => x.Substring(Prefix.Length, x.Length - Prefix.Length - Suffix.Length))
            .OrderBy(NativeName, StringComparer.InvariantCultureIgnoreCase)
            .ToArray();

        // Lue avant qu'on y touche : c'est la langue d'affichage de Windows.
        private static readonly CultureInfo WindowsLanguage = CultureInfo.CurrentUICulture;
        private static readonly Dictionary<string, string> FallbackTexts = Read(Fallback);

        public static Lang Current { get; } = new Lang();

        private volatile Dictionary<string, string> _texts;

        private Lang() => Select("");

        /// <summary>Langue affichée, sur deux lettres.</summary>
        public string Code => TwoLetterCode(Culture);

        /// <summary>Pour écrire les nombres : 1,5 ou 1.5.</summary>
        public CultureInfo Culture { get; private set; }

        public event PropertyChangedEventHandler PropertyChanged;

        public string this[string key] =>
            _texts.TryGetValue(key, out var text) || FallbackTexts.TryGetValue(key, out text) ? text : key;

        /// <summary>Texte traduit, avec ses valeurs à la place de {0}, {1}…</summary>
        public static string T(string key, params object[] values)
        {
            if (values.Length == 0) return Current[key];
            try { return string.Format(Current.Culture, Current[key], values); }
            catch (FormatException) { return string.Format(Current.Culture, FallbackTexts[key], values); }   // {0} mal recopié
        }

        /// <summary>Nom d'une langue dans cette langue : « Français », « Português (Brasil) ».</summary>
        public static string NativeName(string code)
        {
            var culture = CultureInfo.GetCultureInfo(code);
            string name = culture.NativeName;
            return name.Substring(0, 1).ToUpper(culture) + name.Substring(1);
        }

        /// <summary>.NET distingue nb (norvégien bokmål) de no ; les fichiers vidéo, non.</summary>
        public static string TwoLetterCode(CultureInfo culture) =>
            culture.TwoLetterISOLanguageName == "nb" ? "no" : culture.TwoLetterISOLanguageName;

        /// <summary>Change la langue ; vide pour suivre Windows. Les fenêtres ouvertes se mettent à jour.</summary>
        public static void Use(string code)
        {
            Current.Select(code);
            Current.PropertyChanged?.Invoke(Current, new PropertyChangedEventArgs(Binding.IndexerName));
        }

        private void Select(string code)
        {
            if (Array.IndexOf(Languages, code) < 0) code = Closest(WindowsLanguage);

            try { _texts = Read(code); }
            catch (JsonException)
            {
                // Une traduction abîmée ne doit pas empêcher wiina de démarrer.
                code = Fallback;
                _texts = FallbackTexts;
            }
            Culture = CultureInfo.GetCultureInfo(code);
            // .NET nomme les langues des pistes (« Français », « French ») d'après celle-ci.
            CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture = Culture;
        }

        /// <summary>« fr-CA » prend fr-CA s'il existe, sinon fr, sinon une autre variante du français, sinon l'anglais.</summary>
        private static string Closest(CultureInfo wanted)
        {
            for (var culture = wanted; culture.Name != ""; culture = culture.Parent)
            {
                string same = Languages.FirstOrDefault(x => x.Equals(culture.Name, StringComparison.OrdinalIgnoreCase));
                if (same != null) return same;
            }
            return Languages.FirstOrDefault(x => TwoLetterCode(CultureInfo.GetCultureInfo(x)) == TwoLetterCode(wanted)) ?? Fallback;
        }

        private static Dictionary<string, string> Read(string code)
        {
            using var stream = typeof(Lang).Assembly.GetManifestResourceStream(Prefix + code + Suffix);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
        }
    }

    /// <summary>Texte traduit dans le XAML : <c>Text="{l:T prefs}"</c>. Suit les changements de langue.</summary>
    [MarkupExtensionReturnType(typeof(object))]
    public sealed class TExtension : MarkupExtension
    {
        private readonly string _key;

        public TExtension(string key) => _key = key;

        public override object ProvideValue(IServiceProvider services) =>
            new Binding("[" + _key + "]") { Source = Lang.Current, Mode = BindingMode.OneWay }.ProvideValue(services);
    }
}
