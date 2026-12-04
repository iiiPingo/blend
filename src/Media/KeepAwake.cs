using System;
using System.Runtime.InteropServices;

namespace Blend
{
    // Keeps the screen on while a video plays; released on pause, end and exit.
    static class KeepAwake
    {
        const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x1, ES_DISPLAY_REQUIRED = 0x2;
        [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);

        public static bool On { get; private set; }
        public static Func<uint, uint> SetOverride = null;   // tests

        public static void Set(bool on)
        {
            if (on == On) return;
            uint flags = on ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED : ES_CONTINUOUS;
            try { if (SetOverride != null) SetOverride(flags); else SetThreadExecutionState(flags); } catch { }
            On = on;
        }
    }
}
