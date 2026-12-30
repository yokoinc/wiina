using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace IinaWindows.Interop
{
    /// <summary>
    /// Effets de fond de Windows 11 (Mica) via l'API DWM. Sur une version plus ancienne,
    /// les appels sont ignorés et la fenêtre garde son fond uni.
    /// </summary>
    public static class WindowEffects
    {
        private const int DwmwaUseImmersiveDarkMode = 20;
        private const int DwmwaSystemBackdropType = 38;
        private const int DwmsbtMainWindow = 2;   // Mica

        [StructLayout(LayoutKind.Sequential)]
        private struct Margins
        {
            public int Left, Right, Top, Bottom;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

        /// <summary>Coins arrondis système de Windows 11 (pour les fenêtres sans coins arrondis par défaut).</summary>
        public static void RoundCorners(Window window)
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            const int DwmwaWindowCornerPreference = 33;
            const int DwmwcpRound = 2;
            int corner = DwmwcpRound;
            DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));
        }

        /// <summary>Active le fond Mica et le mode clair ou sombre (à appeler après SourceInitialized).</summary>
        public static void ApplyMica(Window window, bool dark)
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            int darkValue = dark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref darkValue, sizeof(int));

            // Étend le cadre sur toute la fenêtre : le fond système devient visible derrière le contenu.
            var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);

            int backdrop = DwmsbtMainWindow;
            DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref backdrop, sizeof(int));
        }
    }
}
