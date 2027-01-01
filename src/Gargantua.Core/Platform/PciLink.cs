using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Gargantua.Core.Platform;

/// Поколение и ширина линии PCI Express: сейчас и по возможностям самого устройства.
public readonly record struct PciLink(int Gen, int Width, int MaxGen, int MaxWidth);

public static unsafe partial class Pci
{
#if WINDOWS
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
#else
    /// Линии устройств, которыми управляет указанный драйвер; пустой драйвер — все NVMe-устройства.
    public static IReadOnlyList<PciLink> Links(string driver)
    {
        var links = new List<PciLink>();
        DirectoryInfo? devices;
        try { devices = new DirectoryInfo("/sys/bus/pci/devices"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return links; }
        if (!devices.Exists) return links;
        foreach (var device in devices.EnumerateDirectories())
        {
            try
            {
                var driverLink = Directory.ResolveLinkTarget(Path.Combine(device.FullName, "driver"), false);
                var name = driverLink?.Name ?? "";
                var isNvme = File.ReadAllText(Path.Combine(device.FullName, "class")).Trim() == "0x010802";
                if (driver.Length > 0 ? name.Equals(driver, StringComparison.OrdinalIgnoreCase) : isNvme)
                {
                    var link = new PciLink(Gen(Read(device, "current_link_speed")), Num(Read(device, "current_link_width")),
                        Gen(Read(device, "max_link_speed")), Num(Read(device, "max_link_width")));
                    if (link.Gen > 0) links.Add(link);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return links;

        static string Read(DirectoryInfo device, string file)
        {
            try { return File.ReadAllText(Path.Combine(device.FullName, file)).Trim(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
        }

        static int Num(string value) => int.TryParse(value, out var n) ? n : 0;
    }

    // «8 GT/s» → 3; неизвестная скорость — 0.
    static int Gen(string speed) => speed switch
    {
        var s when s.StartsWith("2.5", StringComparison.Ordinal) => 1,
        var s when s.StartsWith("5 ", StringComparison.Ordinal) => 2,
        var s when s.StartsWith("8 ", StringComparison.Ordinal) => 3,
        var s when s.StartsWith("16 ", StringComparison.Ordinal) => 4,
        var s when s.StartsWith("32 ", StringComparison.Ordinal) => 5,
        var s when s.StartsWith("64 ", StringComparison.Ordinal) => 6,
        _ => 0,
    };
#endif
}