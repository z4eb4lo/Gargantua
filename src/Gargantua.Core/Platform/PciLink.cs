using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Gargantua.Core.Platform;

/// Поколение и ширина линии PCI Express: сейчас и по возможностям самого устройства.
public readonly record struct PciLink(int Gen, int Width, int MaxGen, int MaxWidth);

public static unsafe partial class Pci
{
    [StructLayout(LayoutKind.Sequential)] struct PropertyKey { public Guid Group; public uint Id; }

    [LibraryImport("cfgmgr32", EntryPoint = "CM_Locate_DevNodeW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int LocateDevNode(out uint node, string id, uint flags);

    [LibraryImport("cfgmgr32", EntryPoint = "CM_Get_DevNode_PropertyW")]
    private static partial int GetProperty(uint node, PropertyKey* key, out uint type, void* buffer, ref uint size, uint flags);

    /// Линии устройств, которыми управляет указанный драйвер, например stornvme.
    public static IReadOnlyList<PciLink> Links(string driver)
    {
        var links = new List<PciLink>();
        using var pci = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\PCI");
        foreach (var device in pci?.GetSubKeyNames() ?? [])
        {
            using var d = pci!.OpenSubKey(device);
            foreach (var instance in d?.GetSubKeyNames() ?? [])
            {
                using var i = d!.OpenSubKey(instance);
                if (!driver.Equals(i?.GetValue("Service") as string, StringComparison.OrdinalIgnoreCase)) continue;
                if (LocateDevNode(out var node, $@"PCI\{device}\{instance}", 0) != 0) continue; // устройство сейчас не вставлено
                const uint speed = 9, width = 10, maxSpeed = 11, maxWidth = 12;
                var link = new PciLink(Read(node, speed), Read(node, width), Read(node, maxSpeed), Read(node, maxWidth));
                if (link.Gen > 0) links.Add(link);
            }
        }
        return links;
    }

    static int Read(uint node, uint property)
    {
        var key = new PropertyKey { Group = new("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62"), Id = property };
        uint value = 0, size = 4;
        return GetProperty(node, &key, out _, &value, ref size, 0) == 0 ? (int)value : 0;
    }
}