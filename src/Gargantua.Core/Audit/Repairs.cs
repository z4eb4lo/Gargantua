using System.Text.Json;
using Gargantua.Core.Platform;
using Microsoft.Win32;

namespace Gargantua.Core.Audit;

/// Постоянная починка, которую можно отменить. В отличие от ступеней квазара живёт до решения человека.
public interface IRepair
{
    string Id { get; }
    string Capture();
    void Apply();
    void Undo(string was);
}

public sealed class Repairs(IReadOnlyList<IRepair> repairs, string path)
{
    readonly Lock _gate = new();
    readonly Dictionary<string, string>? _was = Load(path);

    public bool CanUndo(string id) { lock (_gate) return _was?.ContainsKey(id) == true && repairs.Any(r => r.Id == id); }

    public void Fix(string id)
    {
        lock (_gate)
        {
            if (_was is null) throw new InvalidOperationException("Не удалось прочитать исходные настройки. Починка отменена.");
            var r = repairs.Single(r => r.Id == id);
            // Повторная починка не должна затереть память о том, что было в самом начале.
            if (!_was.ContainsKey(id))
            {
                var before = r.Capture();
                Save(new(_was) { [id] = before });
                _was.Add(id, before);
            }
            r.Apply();
            Log.Write($"Починка {id} применена");
        }
    }

    public void Undo(string id)
    {
        lock (_gate)
        {
            if (_was is null) throw new InvalidOperationException("Не удалось прочитать исходные настройки");
            repairs.Single(r => r.Id == id).Undo(_was[id]);
            var next = new Dictionary<string, string>(_was);
            next.Remove(id);
            Save(next);
            _was.Remove(id);
            Log.Write($"Починка {id} отменена");
        }
    }

    void Save(Dictionary<string, string> next) => StateFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(next));

    static Dictionary<string, string>? Load(string path)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllBytes(path)); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return []; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { Log.Write($"Память о починках не читается: {e.Message}"); return null; }
    }
}

/// Одно число в реестре.
public sealed class RegistryRepair(string id, string key, string name, int value) : IRepair
{
    const string Absent = "нет";
    public string Id => id;
    public string Capture() => Registry.GetValue(key, name, null)?.ToString() ?? Absent;
    public void Apply() => Registry.SetValue(key, name, value, RegistryValueKind.DWord);

    public void Undo(string was)
    {
        if (was != Absent) { Registry.SetValue(key, name, int.Parse(was), RegistryValueKind.DWord); return; }
        var slash = key.IndexOf('\\');
        using var root = key[..slash] == "HKEY_CURRENT_USER" ? Registry.CurrentUser.OpenSubKey(key[(slash + 1)..], true) : Registry.LocalMachine.OpenSubKey(key[(slash + 1)..], true);
        root?.DeleteValue(name, false);
    }
}

/// Возвращает карте право отдыхать: «максимальная производительность» переезжает из общего профиля в профили игр.
public sealed class GpuIdleRepair(Func<IReadOnlyList<(string Exe, string Name)>> games) : IRepair
{
    sealed record Was(uint? Base, Dictionary<string, uint?> Games);

    public string Id => "gpu-idle";

    static uint? Own(NvProfiles p, nint profile) => profile != 0 && p.Get(profile, NvProfiles.PowerMode) is { Own: true, Factory: false } s ? s.Value : null;

    static NvProfiles Open() => NvProfiles.Open() ?? throw new InvalidOperationException("Профили драйвера NVIDIA недоступны");

    public string Capture()
    {
        using var p = Open();
        return JsonSerializer.Serialize(new Was(Own(p, p.Base()), games().ToDictionary(g => g.Exe, g => Own(p, p.ForApp(g.Exe)))));
    }

    public void Apply()
    {
        using var p = Open();
        p.Reset(p.Base(), NvProfiles.PowerMode);
        foreach (var (exe, name) in games()) p.Set(p.Ensure(exe, name), NvProfiles.PowerMode, NvProfiles.PowerMax);
        p.Save();
    }

    public void Undo(string snapshot)
    {
        var was = JsonSerializer.Deserialize<Was>(snapshot)!;
        using var p = Open();
        Put(p.Base(), was.Base);
        foreach (var (exe, value) in was.Games) if (p.ForApp(exe) is var profile and not 0) Put(profile, value);
        p.Save();

        void Put(nint profile, uint? value)
        {
            if (value is { } v) p.Set(profile, NvProfiles.PowerMode, v); else p.Reset(profile, NvProfiles.PowerMode);
        }
    }
}

public sealed class ScreenRepair : IRepair
{
    public string Id => "screen";
    public string Capture() => Monitor().Hz.ToString();
    public void Apply() => Switch(Display.BestHz(Monitor()));
    public void Undo(string was) => Switch(int.Parse(was));

    static ScreenMode Monitor()
    {
        var mode = Display.Current();
        if (mode.Remote || mode.Hz <= 1) throw new InvalidOperationException("Для переключения частоты нужен доступ к монитору за этим компьютером");
        return mode;
    }

    static void Switch(int hz)
    {
        if (!Display.SetHz(hz, forever: true) || Monitor().Hz != hz) throw new InvalidOperationException($"Экран не принял {hz} Гц");
    }
}
