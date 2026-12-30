using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace IinaWindows.Interop
{
    /// <summary>Rythme de l'écran, tel que Windows compose l'affichage.</summary>
    internal static class ScreenClock
    {
        /// <summary>
        /// Balayages par seconde. Windows mesure celui qu'il suit, à 1 % près ; la valeur exacte est celle de l'écran
        /// qui s'en approche le plus.
        /// </summary>
        public static double RefreshRate
        {
            get
            {
                var info = new TimingInfo { Size = Marshal.SizeOf<TimingInfo>() };
                double measured = DwmGetCompositionTimingInfo(IntPtr.Zero, ref info) >= 0 && info.RateDenominator != 0
                    ? (double)info.RateNumerator / info.RateDenominator
                    : 60;
                if (measured < 20 || measured > 1000) measured = 60;

                double best = ScreenRates().Append(0).MinBy(x => Math.Abs(x - measured));
                return Math.Abs(best - measured) < measured * 0.03 ? best : measured;
            }
        }

        /// <summary>Fréquence exacte de chaque écran allumé : 59,94 et non 59.</summary>
        private static double[] ScreenRates()
        {
            if (GetDisplayConfigBufferSizes(OnlyActivePaths, out uint paths, out uint modes) != 0) return Array.Empty<double>();
            var path = new DisplayPath[paths];
            if (QueryDisplayConfig(OnlyActivePaths, ref paths, path, ref modes, new DisplayModeInfo[modes], IntPtr.Zero) != 0) return Array.Empty<double>();
            return path.Take((int)paths).Where(x => x.RateDenominator != 0).Select(x => (double)x.RateNumerator / x.RateDenominator).ToArray();
        }

        /// <summary>Attend le prochain balayage. Écran éteint, Windows rend la main tout de suite : on attend quand même.</summary>
        public static void WaitRefresh()
        {
            long start = Environment.TickCount64;
            int result = DwmFlush();
            if (result < 0 || Environment.TickCount64 == start) Thread.Sleep((int)(1000 / RefreshRate));
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmFlush();

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetCompositionTimingInfo(IntPtr hwnd, ref TimingInfo info);

        private const uint OnlyActivePaths = 2;

        [DllImport("user32.dll")]
        private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);

        [DllImport("user32.dll")]
        private static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] DisplayPath[] paths, ref uint modeCount, [Out] DisplayModeInfo[] modes, IntPtr topology);

        // DISPLAYCONFIG_PATH_INFO, dont seule la fréquence nous sert.
        [StructLayout(LayoutKind.Explicit, Size = 72)]
        private struct DisplayPath
        {
            [FieldOffset(48)] public uint RateNumerator;
            [FieldOffset(52)] public uint RateDenominator;
        }

        [StructLayout(LayoutKind.Explicit, Size = 64)]
        private struct DisplayModeInfo
        {
            [FieldOffset(0)] public uint Type;
        }

        // DWM_TIMING_INFO ; seul le début nous intéresse, mais Windows vérifie la taille.
        [StructLayout(LayoutKind.Sequential, Pack = 1, Size = 292)]
        private struct TimingInfo
        {
            public int Size;
            public uint RateNumerator;
            public uint RateDenominator;
        }
    }
}
