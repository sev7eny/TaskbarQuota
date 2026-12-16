using System;
using System.Runtime.InteropServices;

namespace TaskbarQuota.Usage;

internal static class ClaudeRefreshPolicy
{
    internal static readonly TimeSpan IdleThreshold = TimeSpan.FromMinutes(15);
    internal static TimeSpan Interval(bool foreground) => TimeSpan.FromMinutes(foreground ? 3 : 30);

    internal static bool Paused(bool unlocked, TimeSpan idle) => !unlocked || idle >= IdleThreshold;

    // Query only when an automatic request is due. LASTINPUTINFO uses a wrapping 32-bit tick count.
    internal static bool IsPaused()
    {
        var input = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        if (!GetLastInputInfo(ref input)) return true;
        var idle = TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - input.Tick));
        if (idle >= IdleThreshold) return true;

        const int currentSession = -1, infoEx = 25;
        if (!WTSQuerySessionInformationW(IntPtr.Zero, currentSession, infoEx, out var buffer, out int size))
            return true;
        try
        {
            if (size < Marshal.SizeOf<SessionInfo>()) return true;
            var session = Marshal.PtrToStructure<SessionInfo>(buffer);
            return Paused(session.Level == 1 && session.State == 0 && session.Flags == 1, idle);
        }
        finally { WTSFreeMemory(buffer); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public uint Size, Tick; }

    // Prefix of WTSINFOEXW. Both supported architectures (x64 and ARM64) align Data on 8 bytes.
    [StructLayout(LayoutKind.Explicit)]
    private struct SessionInfo
    {
        [FieldOffset(0)] public int Level;
        [FieldOffset(12)] public int State; // WTSActive = 0
        [FieldOffset(16)] public int Flags; // WTS_SESSIONSTATE_UNLOCK = 1
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInput input);
    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    private static extern bool WTSQuerySessionInformationW(IntPtr server, int session, int infoClass, out IntPtr data, out int size);
    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr data);
}
