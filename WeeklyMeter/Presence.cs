using System;
using System.Runtime.InteropServices;

namespace WeeklyMeter;

internal static class Presence
{
    internal static bool IsActive()
    {
        try
        {
            var input = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
            // Both native timestamps use the same 32-bit clock, including sleep.
            // Unsigned subtraction handles a wrap between the last event and now.
            if (!GetLastInputInfo(ref input) || unchecked(GetTickCount() - input.Time) >= 60_000)
                return false;

            const uint getScreenSaverRunning = 0x0072;
            if (!SessionIsUnlocked() ||
                !SystemParametersInfoW(getScreenSaverRunning, 0, out int running, 0) || running != 0)
                return false;

            // UOI_IO checks that our own desktop is receiving input. A secure
            // desktop (e.g. a UAC prompt) can be visible in an unlocked session.
            const int uoiIo = 6;
            nint desktop = GetThreadDesktop(GetCurrentThreadId()); // borrowed handle
            return desktop != 0 &&
                GetUserObjectInformationW(desktop, uoiIo, out int receivingInput, sizeof(int), out _) &&
                receivingInput != 0;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return false;
        }
    }

    private static bool SessionIsUnlocked()
    {
        // Query the current session directly, including when started while locked.
        const int wtsSessionInfoEx = 25, wtsActive = 0, wtsUnlocked = 1;
        if (!WTSQuerySessionInformationW(0, uint.MaxValue, wtsSessionInfoEx, out nint info, out uint size))
            return false;
        try
        {
            // WTSINFOEXW level 1 has an 8-byte-aligned union starting with
            // SessionId, SessionState and SessionFlags. Read only the status fields.
            return info != 0 && size >= 20 && Marshal.ReadInt32(info) == 1 &&
                Marshal.ReadInt32(info, 12) == wtsActive && Marshal.ReadInt32(info, 16) == wtsUnlocked;
        }
        finally { if (info != 0) WTSFreeMemory(info); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo { public uint Size, Time; }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo input);
    [DllImport("kernel32.dll")]
    private static extern uint GetTickCount();
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")]
    private static extern nint GetThreadDesktop(uint threadId);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetUserObjectInformationW(nint handle, int index, out int value, uint size, out uint needed);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool SystemParametersInfoW(uint action, uint param, out int value, uint flags);
    [DllImport("wtsapi32.dll", ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool WTSQuerySessionInformationW(nint server, uint sessionId, int infoClass, out nint info, out uint size);
    [DllImport("wtsapi32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void WTSFreeMemory(nint info);
}
