using System.Runtime.InteropServices;

namespace Gargantua.Core.Platform;

/// Кто сейчас звучит или слушает микрофон: музыка, голосовой чат, запись.
public static class AudioSessions
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class Enumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevices
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int states, out ICollection devices);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ICollection
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int Item(int index, out IDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevice
    {
        [PreserveSig] int Activate(in Guid id, int context, nint parameters, [MarshalAs(UnmanagedType.IUnknown)] out object? instance);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IManager
    {
        [PreserveSig] int GetAudioSessionControl(nint id, uint flags, out nint control);
        [PreserveSig] int GetSimpleAudioVolume(nint id, uint flags, out nint volume);
        [PreserveSig] int GetSessionEnumerator(out ISessions sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISessions
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object? session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISession
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out nint name);
        [PreserveSig] int SetDisplayName(nint name, nint context);
        [PreserveSig] int GetIconPath(out nint path);
        [PreserveSig] int SetIconPath(nint path, nint context);
        [PreserveSig] int GetGroupingParam(out Guid group);
        [PreserveSig] int SetGroupingParam(nint group, nint context);
        [PreserveSig] int RegisterAudioSessionNotification(nint client);
        [PreserveSig] int UnregisterAudioSessionNotification(nint client);
        [PreserveSig] int GetSessionIdentifier(out nint id);
        [PreserveSig] int GetSessionInstanceIdentifier(out nint id);
        [PreserveSig] int GetProcessId(out int id);
    }

    public static HashSet<int> Active()
    {
#if WINDOWS
        const int both = 2, active = 1, inprocServer = 1;
        var result = new HashSet<int>();
        try
        {
            if (((IDevices)new Enumerator()).EnumAudioEndpoints(both, active, out var devices) < 0 || devices.GetCount(out var count) < 0) return result;
            for (var i = 0; i < count; i++)
            {
                if (devices.Item(i, out var device) < 0 || device.Activate(typeof(IManager).GUID, inprocServer, 0, out var o) < 0 || o is not IManager manager) continue;
                if (manager.GetSessionEnumerator(out var sessions) < 0 || sessions.GetCount(out var n) < 0) continue;
                for (var j = 0; j < n; j++)
                    if (sessions.GetSession(j, out var s) >= 0 && s is ISession session && session.GetState(out var state) >= 0 && state == active && session.GetProcessId(out var id) >= 0 && id > 0)
                        result.Add(id);
            }
        }
        catch (COMException e) { Log.Write($"Звуковые сеансы недоступны: {e.Message}"); }
        return result;
#else
        // На Linux нет COM-сеансов Windows: пока никто не звучит.
        return [];
#endif
    }
}
