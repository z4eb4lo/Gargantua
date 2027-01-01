using System.Runtime.InteropServices;

namespace Gargantua.Core.Platform;

/// Какие файлы из C:\Windows\Installer принадлежат установленным продуктам и патчам, по данным самого Windows Installer.
internal static unsafe partial class Msi
{
    const uint AllContexts = 7, AllPatches = 15, NoMoreItems = 259;
    const string Everyone = "S-1-1-0";

    [LibraryImport("msi", EntryPoint = "MsiEnumProductsExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint EnumProducts(string? product, string user, uint context, uint index, char* code, uint* installed, char* sid, uint* sidLength);

    [LibraryImport("msi", EntryPoint = "MsiGetProductInfoExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint ProductInfo(string product, string? user, uint context, string property, char* value, uint* length);

    [LibraryImport("msi", EntryPoint = "MsiEnumPatchesExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint EnumPatches(string? product, string user, uint context, uint filter, uint index, char* patch, char* target, uint* context2, char* sid, uint* sidLength);

    [LibraryImport("msi", EntryPoint = "MsiGetPatchInfoExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PatchInfo(string patch, string product, string? user, uint context, string property, char* value, uint* length);

    /// null, если Windows Installer не ответил: тогда ничего не объявляем лишним.
    public static IReadOnlySet<string>? PackagesInUse()
    {
#if WINDOWS
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        char* code = stackalloc char[40], patch = stackalloc char[40], sid = stackalloc char[200], value = stackalloc char[1024];

        for (uint i = 0; ; i++)
        {
            uint context = 0, sidLength = 200;
            var r = EnumProducts(null, Everyone, AllContexts, i, code, &context, sid, &sidLength);
            if (r == NoMoreItems) break;
            if (r != 0) return null;
            uint length = 1024;
            if (ProductInfo(new(code), Owner(sid, context), context, "LocalPackage", value, &length) == 0 && length > 0) used.Add(new(value));
        }
        for (uint i = 0; ; i++)
        {
            uint context = 0, sidLength = 200;
            var r = EnumPatches(null, Everyone, AllContexts, AllPatches, i, patch, code, &context, sid, &sidLength);
            if (r == NoMoreItems) break;
            if (r != 0) return null;
            uint length = 1024;
            if (PatchInfo(new(patch), new(code), Owner(sid, context), context, "LocalPackage", value, &length) == 0 && length > 0) used.Add(new(value));
        }
        return used.Count == 0 ? null : used;
#else
        // На Linux нет Windows Installer: объявлять лишним нечего.
        return new HashSet<string>();
#endif
    }

    /// Для установленных «на весь компьютер» владелец не передаётся.
    static string? Owner(char* sid, uint context) => context == 4 || *sid == 0 ? null : new(sid);
}
