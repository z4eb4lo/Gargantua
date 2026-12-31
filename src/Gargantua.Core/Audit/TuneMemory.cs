using System.Text;

namespace Gargantua.Core.Audit;

/// Первые два числа — пределы по прошлым зависаниям. Ещё два — незавершённая проба.
public sealed class TuneMemory
{
    readonly string _path;
    byte[]? _saved;
    public TuneLimits Limits { get; } = new();

    public TuneMemory(string path)
    {
        _path = path;
        const string error = "Не удалось прочитать пределы прошлой калибровки. Проверьте tuning.txt и tuning.txt.new в %LOCALAPPDATA%\\Gargantua.";
        try { _saved = File.ReadAllBytes(path); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            if (File.Exists(path + ".new")) throw new InvalidOperationException(error, e);
            return;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException(error, e); }

        var parts = Encoding.UTF8.GetString(_saved).TrimStart('\uFEFF').Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is not (2 or 4)) throw new InvalidOperationException(error);
        var values = new int[parts.Length];
        for (var i = 0; i < parts.Length; ++i)
            if (!int.TryParse(parts[i], out values[i]) || values[i] < 0 || values[i] > (i % 2 == 0 ? Limits.MaxCore : Limits.MaxMemory))
                throw new InvalidOperationException(error);

        static int Lower(int a, int b) => a == 0 || b == 0 ? Math.Max(a, b) : Math.Min(a, b);
        Limits = new()
        {
            FrozeAtCore = values.Length == 2 ? values[0] : Lower(values[0], values[2]),
            FrozeAtMemory = values.Length == 2 ? values[1] : Lower(values[1], values[3]),
        };
    }

    string Previous => $"{Limits.FrozeAtCore} {Limits.FrozeAtMemory}";
    public void Trying(int core, int memory) => Save($"{Previous} {core} {memory}");
    public void Survived() => Save(Limits is { FrozeAtCore: 0, FrozeAtMemory: 0 } ? null : Previous);

    public T Run<T>(Func<T> probe)
    {
        Exception? failure = null;
        try { return probe(); }
        catch (Exception e) { failure = e; throw; }
        finally
        {
            try { Survived(); }
            catch (Exception e) when (failure != null)
            {
                var combined = new AggregateException("Сбой пробы и обновления tuning.txt", failure, e);
                Log.Write(combined.ToString());
                throw combined;
            }
        }
    }

    void Save(string? note)
    {
        if (!StateFile.Matches(_path, _saved)) throw new InvalidOperationException("Файл tuning.txt изменился во время калибровки. Проверьте его перед повторной попыткой.");
        var bytes = note is null ? null : Encoding.UTF8.GetBytes(note);
        if (bytes is null) File.Delete(_path);
        else StateFile.Write(_path, bytes);
        _saved = bytes;
    }
}
