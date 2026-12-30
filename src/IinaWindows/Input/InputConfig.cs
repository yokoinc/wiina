using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Input;
using static IinaWindows.Localization.Lang;

namespace IinaWindows.Input
{
    /// <summary>
    /// Parses mpv/IINA-style input.conf files ("KEY command args") and maps
    /// WPF key events to the same canonical key names.
    ///
    /// Mac-to-Windows mapping: "Meta" (the Command key on macOS) becomes "Ctrl".
    /// Lines starting with "#@iina" are IINA-only features and are ignored for now.
    /// </summary>
    public static class InputConfig
    {
        private static readonly Dictionary<Key, string> NamedKeys = new Dictionary<Key, string>
        {
            { Key.Space, "SPACE" }, { Key.Left, "LEFT" }, { Key.Right, "RIGHT" },
            { Key.Up, "UP" }, { Key.Down, "DOWN" }, { Key.Enter, "ENTER" },
            { Key.Escape, "ESC" }, { Key.Tab, "TAB" }, { Key.Back, "BS" },
            { Key.Delete, "DEL" }, { Key.Insert, "INS" }, { Key.Home, "HOME" },
            { Key.End, "END" }, { Key.PageUp, "PGUP" }, { Key.PageDown, "PGDWN" },
            // Pavé numérique (noms de mpv)
            { Key.Multiply, "KP_MULTIPLY" }, { Key.Divide, "KP_DIVIDE" }, { Key.Add, "KP_ADD" },
            { Key.Subtract, "KP_SUBTRACT" }, { Key.Decimal, "KP_DEC" },
        };

        /// <summary>
        /// Nom affiché d'une touche canonique. La forme canonique distingue « j » de « J » (Maj+J) :
        /// on l'écrit en toutes lettres, sinon les deux se liraient « J ».
        /// </summary>
        public static string DisplayName(string canonical)
        {
            int split = canonical.Length > 1 ? canonical.LastIndexOf('+', canonical.Length - 2) : -1;
            string mods = canonical.Substring(0, split + 1).ToUpperInvariant().Replace("SHIFT+", T("key.SHIFT") + "+");
            string key = canonical.Substring(split + 1);

            if (key.Length == 1 && char.IsLetter(key[0]))
                return mods + (char.IsUpper(key[0]) ? T("key.SHIFT") + "+" : "") + key.ToUpperInvariant();

            switch (key)
            {
                case "SPACE": return mods + T("key.SPACE");
                case "LEFT": return mods + "←";
                case "RIGHT": return mods + "→";
                case "UP": return mods + "↑";
                case "DOWN": return mods + "↓";
                case "ENTER": return mods + T("key.ENTER");
                case "ESC": return mods + T("key.ESC");
                case "BS": return mods + T("key.BS");
                case "DEL": return mods + T("key.DEL");
                case "INS": return mods + T("key.INS");
                case "HOME": return mods + T("key.HOME");
                case "END": return mods + T("key.END");
                case "PGUP": return mods + T("key.PGUP");
                case "PGDWN": return mods + T("key.PGDWN");
                case "KP_MULTIPLY": return mods + T("key.KP") + " *";
                case "KP_DIVIDE": return mods + T("key.KP") + " /";
                case "KP_ADD": return mods + T("key.KP") + " +";
                case "KP_SUBTRACT": return mods + T("key.KP") + " -";
                case "KP_DEC": return mods + T("key.KP") + " .";
            }
            if (key.Length == 3 && key.StartsWith("KP", StringComparison.Ordinal)) return mods + T("key.KP") + " " + key[2];
            return mods + key;
        }

        // OEM keys: (unshifted, shifted) on a US layout. Only a fallback: see LayoutChar.
        private static readonly Dictionary<Key, (char Plain, char Shifted)> OemKeys =
            new Dictionary<Key, (char, char)>
            {
                { Key.OemComma, (',', '<') }, { Key.OemPeriod, ('.', '>') },
                { Key.OemMinus, ('-', '_') }, { Key.OemPlus, ('=', '+') },
                { Key.OemOpenBrackets, ('[', '{') }, { Key.OemCloseBrackets, (']', '}') },
                { Key.OemPipe, ('\\', '|') }, { Key.OemSemicolon, (';', ':') },
                { Key.OemQuotes, ('\'', '"') }, { Key.OemQuestion, ('/', '?') },
                { Key.OemTilde, ('`', '~') },
            };

        private const string ShiftedDigits = ")!@#$%^&*(";

        /// <summary>Parses input.conf text into a map of canonical key -> command.</summary>
        public static Dictionary<string, string> Parse(IEnumerable<string> lines)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;

                int sep = line.IndexOfAny(new[] { ' ', '\t' });
                if (sep <= 0) continue;

                string key = line.Substring(0, sep);
                string command = WithoutComment(line.Substring(sep + 1)).Trim();
                if (command.Length == 0) continue;

                map[Normalize(key)] = command;   // later lines override earlier ones
            }
            return map;
        }

        /// <summary>Coupe le commentaire en fin de ligne : un « # » en début de mot, hors des guillemets.</summary>
        private static string WithoutComment(string command)
        {
            char quote = '\0';
            for (int i = 0; i < command.Length; i++)
            {
                char c = command[i];
                bool wordStart = i == 0 || char.IsWhiteSpace(command[i - 1]);
                if (quote != '\0')
                {
                    if (c == '\\' && quote == '"') i++;   // caractère échappé
                    else if (c == quote) quote = '\0';
                }
                else if (wordStart && (c == '"' || c == '\'')) quote = c;
                else if (wordStart && c == '#') return command.Substring(0, i);
            }
            return command;
        }

        /// <summary>Builds the canonical name used as dictionary key for a WPF key press.</summary>
        public static string FromKeyEvent(Key key, ModifierKeys modifiers)
        {
            bool shift = (modifiers & ModifierKeys.Shift) != 0;
            string name = KeyName(key, shift);

            // Ponctuation : on prend le caractère réellement produit par le clavier (AZERTY, QWERTY…).
            bool altGr = (modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == (ModifierKeys.Control | ModifierKeys.Alt);
            bool digitRow = key >= Key.D0 && key <= Key.D9;
            if (altGr && (digitRow || IsOem(key)) && LayoutChar(key, shift, altGr: true) is char special)
            {
                name = special.ToString();   // AltGr+5 donne « [ » sur un AZERTY : ce n'est pas Ctrl+Alt+5
                modifiers = ModifierKeys.None;
                shift = false;
            }
            else if (IsOem(key) || (digitRow && shift))
            {
                // La rangée des chiffres sans Maj reste « 0 » à « 9 », même si l'AZERTY y met des accents.
                if (LayoutChar(key, shift, altGr: false) is char typed) name = typed.ToString();
            }
            if (name == null) return null;

            var sb = new System.Text.StringBuilder();
            if ((modifiers & ModifierKeys.Control) != 0) sb.Append("Ctrl+");
            if ((modifiers & ModifierKeys.Alt) != 0) sb.Append("Alt+");
            if (shift) sb.Append("Shift+");
            sb.Append(name);
            return Normalize(sb.ToString());
        }

        /// <summary>
        /// Canonical form: modifiers in the order Ctrl, Alt, Shift, and the key name.
        /// A single letter with Shift becomes uppercase without the Shift prefix (mpv style).
        /// </summary>
        public static string Normalize(string raw)
        {
            string keyPart;
            string modsPart;

            if (raw == "+")
            {
                keyPart = "+";
                modsPart = "";
            }
            else if (raw.Length >= 2 && raw.EndsWith("++"))
            {
                keyPart = "+";
                modsPart = raw.Substring(0, raw.Length - 2);
            }
            else
            {
                int idx = raw.LastIndexOf('+');
                keyPart = idx >= 0 ? raw.Substring(idx + 1) : raw;
                modsPart = idx > 0 ? raw.Substring(0, idx) : "";
            }

            bool ctrl = false, alt = false, shift = false;
            foreach (var m in modsPart.Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries))
            {
                switch (m.ToLowerInvariant())
                {
                    case "ctrl":
                    case "meta":   // macOS Command key -> Ctrl on Windows
                    case "cmd":
                        ctrl = true; break;
                    case "alt":
                    case "option":
                        alt = true; break;
                    case "shift":
                        shift = true; break;
                }
            }

            if (keyPart.Equals("SHARP", StringComparison.OrdinalIgnoreCase)) keyPart = "#";   // « # » seul ouvre un commentaire

            if (keyPart.Length == 1)
            {
                char c = keyPart[0];
                if (char.IsLetter(c))
                {
                    if (shift || char.IsUpper(c))   // « J » et « Shift+j » sont la même touche
                    {
                        keyPart = char.ToUpperInvariant(c).ToString();
                        shift = false;
                    }
                    else
                    {
                        keyPart = char.ToLowerInvariant(c).ToString();
                    }
                }
                else
                {
                    shift = false;   // the character already encodes Shift
                }
            }
            else
            {
                keyPart = keyPart.ToUpperInvariant();
            }

            var sb = new System.Text.StringBuilder();
            if (ctrl) sb.Append("Ctrl+");
            if (alt) sb.Append("Alt+");
            if (shift) sb.Append("Shift+");
            sb.Append(keyPart);
            return sb.ToString();
        }

        private static bool IsOem(Key key) => OemKeys.ContainsKey(key) || key == Key.OemBackslash || key == Key.Oem8;

        /// <summary>Caractère produit par une touche avec la disposition active ; null si aucun.</summary>
        private static char? LayoutChar(Key key, bool shift, bool altGr)
        {
            uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
            var state = new byte[256];
            if (shift) state[0x10] = 0x80;
            if (altGr) state[0x11] = state[0x12] = 0x80;

            IntPtr layout = GetKeyboardLayout(0);
            var buffer = new char[8];
            const uint keepKeyboardState = 4;   // ne perturbe pas les touches mortes (^, ¨)
            int count = ToUnicodeEx(vk, MapVirtualKeyEx(vk, 0, layout), state, buffer, buffer.Length, keepKeyboardState, layout);
            return count != 0 && buffer[0] > ' ' ? buffer[0] : (char?)null;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetKeyboardLayout(uint thread);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKeyEx(uint code, uint mapType, IntPtr layout);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int ToUnicodeEx(uint vk, uint scanCode, byte[] state, [Out] char[] buffer, int size, uint flags, IntPtr layout);

        private static string KeyName(Key key, bool shift)
        {
            if (key >= Key.A && key <= Key.Z)
            {
                char c = (char)('a' + (key - Key.A));
                return c.ToString();   // Shift is folded in by Normalize
            }
            if (key >= Key.D0 && key <= Key.D9)
            {
                int d = key - Key.D0;
                return shift ? ShiftedDigits[d].ToString() : d.ToString();
            }
            if (key >= Key.NumPad0 && key <= Key.NumPad9)
                return "KP" + (key - Key.NumPad0);
            if (key >= Key.F1 && key <= Key.F24)
                return "F" + (key - Key.F1 + 1);
            if (NamedKeys.TryGetValue(key, out var named))
                return named;
            if (OemKeys.TryGetValue(key, out var oem))
                return (shift ? oem.Shifted : oem.Plain).ToString();
            return null;   // pure modifiers and unsupported keys
        }
    }
}
