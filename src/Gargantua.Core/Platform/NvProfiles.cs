using System.Runtime.InteropServices;

namespace Gargantua.Core.Platform;

public sealed class NvApiException(string call, int code) : Exception($"{call}: код {code}")
{
    public int Code => code;
}

/// Значение настройки профиля. Own = задано в самом профиле, а не унаследовано и не заводское.
public readonly record struct NvSetting(uint Value, bool Own, bool Factory);

/// Профили драйвера NVIDIA: те же, что в «Панели управления NVIDIA» → «Параметры 3D».
/// Настройка записывается в базу драйвера и действует со следующего запуска игры.
public sealed unsafe class NvProfiles : IDisposable
{
    /// Режим управления электропитанием: 0 адаптивный, 1 максимальная производительность, 5 оптимальный (заводской).
    public const uint PowerMode = 0x1057EB71;
    public const uint PowerAdaptive = 0, PowerMax = 1, PowerOptimal = 5;
    /// Максимум заранее подготовленных кадров: 0 решает игра, 1 минимальная очередь.
    public const uint QueuedFrames = 0x007BA09E;

    const int TextLength = 2048, TextBytes = TextLength * 2;
    const int Ok = 0, SettingNotFound = -160, ProfileNotFound = -163, ExecutableNotFound = -166;

    // struct NVDRS_SETTING: версия, имя, номер, тип, место, 2 признака, заводское значение (4100 байт), текущее (4100 байт).
    const int SettingSize = 0x3020, AtId = 4 + TextBytes, AtType = AtId + 4, AtPlace = AtType + 4, AtFactoryNow = AtPlace + 4, AtCurrent = AtFactoryNow + 8 + 4100;
    const int ProfileSize = 0x1014, AppSize = 0x500C;

    [DllImport("nvapi64", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    static extern nint QueryInterface(uint id);

    /// Номера функций взяты из официального nvapi_interface.h. Неизвестный драйверу номер даёт ноль, вызывать его нельзя.
    static nint Query(uint id) => QueryInterface(id) is var f and not 0 ? f : throw new NvApiException($"Функция 0x{id:X8} не найдена", 0);

    readonly nint _session;

    NvProfiles(nint session) => _session = session;

    public static NvProfiles? Open()
    {
        try
        {
            if (((delegate* unmanaged[Cdecl]<int>)Query(0x0150E828))() != Ok) return null;
            nint session;
            Check("CreateSession", ((delegate* unmanaged[Cdecl]<nint*, int>)Query(0x0694D52E))(&session));
            var profiles = new NvProfiles(session);
            Check("LoadSettings", ((delegate* unmanaged[Cdecl]<nint, int>)Query(0x375DBD6B))(session));
            return profiles;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or NvApiException) { return null; }
    }

    public void Dispose() => ((delegate* unmanaged[Cdecl]<nint, int>)Query(0xDAD9CFF8))(_session);

    public void Save() => Check("SaveSettings", ((delegate* unmanaged[Cdecl]<nint, int>)Query(0xFCBC7E14))(_session));

    /// Общий профиль: действует на всё, у чего нет своего.
    public nint Base()
    {
        nint p;
        Check("GetBaseProfile", ((delegate* unmanaged[Cdecl]<nint, nint*, int>)Query(0xDA8466A0))(_session, &p));
        return p;
    }

    /// Профиль, в который входит программа, например «genshinimpact.exe». 0, если такого нет.
    public nint ForApp(string exe)
    {
        var app = stackalloc byte[AppSize];
        new Span<byte>(app, AppSize).Clear();
        *(uint*)app = AppSize | 4u << 16;
        var name = stackalloc char[TextLength];
        Put(name, exe);
        nint p;
        var code = ((delegate* unmanaged[Cdecl]<nint, char*, nint*, void*, int>)Query(0xEEE566B2))(_session, name, &p, app);
        if (code is ExecutableNotFound) return 0;
        Check("FindApplicationByName", code);
        return p;
    }

    /// Профиль игры: существующий либо новый с этим именем.
    public nint Ensure(string exe, string profileName)
    {
        if (ForApp(exe) is var known and not 0) return known;
        var info = stackalloc byte[ProfileSize];
        new Span<byte>(info, ProfileSize).Clear();
        *(uint*)info = ProfileSize | 1u << 16;
        Put((char*)(info + 4), profileName);
        nint p;
        Check("CreateProfile", ((delegate* unmanaged[Cdecl]<nint, void*, nint*, int>)Query(0xCC176068))(_session, info, &p));

        var app = stackalloc byte[AppSize];
        new Span<byte>(app, AppSize).Clear();
        *(uint*)app = AppSize | 4u << 16;
        Put((char*)(app + 8), exe);
        Check("CreateApplication", ((delegate* unmanaged[Cdecl]<nint, nint, void*, int>)Query(0x4347A9DE))(_session, p, app));
        return p;
    }

    public string NameOf(nint profile)
    {
        var info = stackalloc byte[ProfileSize];
        new Span<byte>(info, ProfileSize).Clear();
        *(uint*)info = ProfileSize | 1u << 16;
        Check("GetProfileInfo", ((delegate* unmanaged[Cdecl]<nint, nint, void*, int>)Query(0x61CD6FD6))(_session, profile, info));
        return new string((char*)(info + 4));
    }

    public NvSetting? Get(nint profile, uint setting)
    {
        var s = stackalloc byte[SettingSize];
        new Span<byte>(s, SettingSize).Clear();
        *(uint*)s = SettingSize | 1u << 16;
        var code = ((delegate* unmanaged[Cdecl]<nint, nint, uint, void*, int>)Query(0x73BF8338))(_session, profile, setting, s);
        if (code == SettingNotFound) return null;
        Check("GetSetting", code);
        const int currentProfile = 0;
        return new(*(uint*)(s + AtCurrent), *(int*)(s + AtPlace) == currentProfile, *(uint*)(s + AtFactoryNow) != 0);
    }

    public void Set(nint profile, uint setting, uint value)
    {
        var s = stackalloc byte[SettingSize];
        new Span<byte>(s, SettingSize).Clear();
        *(uint*)s = SettingSize | 1u << 16;
        *(uint*)(s + AtId) = setting; // тип 0 = DWORD
        *(uint*)(s + AtCurrent) = value;
        Check("SetSetting", ((delegate* unmanaged[Cdecl]<nint, nint, void*, int>)Query(0x577DD202))(_session, profile, s));
    }

    /// Возвращает заводское значение, а если его не было, убирает настройку из профиля.
    public void Reset(nint profile, uint setting)
    {
        var code = ((delegate* unmanaged[Cdecl]<nint, nint, uint, int>)Query(0x53F0381E))(_session, profile, setting);
        if (code != SettingNotFound) Check("RestoreProfileDefaultSetting", code);
    }

    static void Put(char* to, string text)
    {
        text.AsSpan().CopyTo(new Span<char>(to, TextLength));
        to[text.Length] = '\0';
    }

    static void Check(string call, int code)
    {
        if (code != Ok) throw new NvApiException(call, code);
    }
}
