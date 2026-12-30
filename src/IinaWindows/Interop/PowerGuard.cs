using System.Runtime.InteropServices;

namespace IinaWindows.Interop
{
    /// <summary>
    /// Empêche la mise en veille pendant la lecture. À appeler toujours depuis le même thread :
    /// Windows attache la demande au thread, et l'oublie s'il se termine.
    /// </summary>
    public static class PowerGuard
    {
        private const uint Continuous = 0x80000000;
        private const uint SystemRequired = 0x1;
        private const uint DisplayRequired = 0x2;

        private static uint _current = Continuous;

        /// <summary>Pour une vidéo, l'écran reste allumé ; pour de la musique, seul le PC reste éveillé.</summary>
        public static void Update(bool playing, bool video)
        {
            uint wanted = Continuous | (playing ? SystemRequired : 0) | (playing && video ? DisplayRequired : 0);
            if (wanted == _current) return;
            if (SetThreadExecutionState(wanted) != 0) _current = wanted;
        }

        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint flags);
    }
}
