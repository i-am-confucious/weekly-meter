#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace WeeklyMeter;

internal static class MicrophoneSessions
{
    // Called on an MTA worker. Only inspect existing session metadata. Never open
    // an audio client or request samples. An active stream can be silent or muted.
    internal static bool? ActiveFor(IReadOnlySet<int> processIds)
    {
        if (processIds.Count == 0) return false;
        try
        {
            const int capture = 1, deviceActive = 1;
            using var enumerator = Own(0, (IDeviceEnumerator)new DeviceEnumerator());
            using var devices = Own(enumerator.Value.EnumAudioEndpoints(capture, deviceActive, out var list), list);
            if (devices.Value.GetCount(out uint count) != 0) return null;
            bool? result = false;
            for (uint i = 0; i < count; i++)
            {
                try
                {
                    using var device = Own(devices.Value.Item(i, out var endpoint), endpoint);
                    var match = Inspect(device.Value, processIds);
                    if (match == true) return true;
                    if (match == null) result = null;
                }
                catch (Exception e) when (Unavailable(e)) { result = null; }
            }
            return result;
        }
        catch (Exception e) when (Unavailable(e)) { return null; }
    }

    private static bool? Inspect(IDevice device, IReadOnlySet<int> processIds)
    {
        const uint clsctxAll = 23;
        var iid = typeof(ISessionManager2).GUID;
        using var manager = Own(device.Activate(ref iid, clsctxAll, 0, out var instance), instance);
        using var sessions = Own(manager.Value.GetSessionEnumerator(out var list), list);
        if (sessions.Value.GetCount(out int count) != 0 || count < 0) return null;
        bool? result = false;
        for (int i = 0; i < count; i++)
        {
            try
            {
                using var session = Own(sessions.Value.GetSession(i, out var control), control);
                var info = (ISessionControl2)session.Value;
                if (info.GetState(out int state) != 0 || state is < 0 or > 2) { result = null; continue; }
                if (state != 1) continue; // AudioSessionStateActive
                // AUDCLNT_S_NO_SINGLE_PROCESS also returns a PID, but it only
                // identifies the creator of a shared session. Require S_OK.
                if (info.GetProcessId(out uint pid) != 0 || pid == 0) { result = null; continue; }
                if (processIds.Contains((int)pid)) return true;
            }
            catch (Exception e) when (Unavailable(e)) { result = null; }
        }
        return result;
    }

    private static bool Unavailable(Exception e) =>
        e is COMException or InvalidCastException or InvalidComObjectException or UnauthorizedAccessException;

    // Release each acquired reference once, including early returns. The cast
    // from session control to control2 uses the same runtime callable wrapper.
    private readonly ref struct Owned<T>(T value) where T : class
    {
        internal T Value { get; } = value;
        public void Dispose() => Marshal.ReleaseComObject(Value);
    }

    private static Owned<T> Own<T>(int hr, T? value) where T : class
    {
        if (hr == 0 && value != null) return new Owned<T>(value);
        if (value != null) Marshal.ReleaseComObject(value);
        throw new COMException("Audio session metadata unavailable.", hr);
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class DeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint stateMask, out IDeviceCollection? devices);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IDevice? device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint context, nint parameters, out ISessionManager2? manager);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(nint guid, uint flags, nint control);
        [PreserveSig] int GetSimpleAudioVolume(nint guid, uint flags, nint volume);
        [PreserveSig] int GetSessionEnumerator(out ISessionEnumerator? sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object? session);
    }

    // Flatten the inherited IAudioSessionControl slots before those of IAudioSessionControl2.
    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(nint name);
        [PreserveSig] int SetDisplayName(nint name, nint context);
        [PreserveSig] int GetIconPath(nint path);
        [PreserveSig] int SetIconPath(nint path, nint context);
        [PreserveSig] int GetGroupingParam(nint grouping);
        [PreserveSig] int SetGroupingParam(nint grouping, nint context);
        [PreserveSig] int RegisterAudioSessionNotification(nint events);
        [PreserveSig] int UnregisterAudioSessionNotification(nint events);
        [PreserveSig] int GetSessionIdentifier(nint identifier);
        [PreserveSig] int GetSessionInstanceIdentifier(nint identifier);
        [PreserveSig] int GetProcessId(out uint processId);
    }
}
