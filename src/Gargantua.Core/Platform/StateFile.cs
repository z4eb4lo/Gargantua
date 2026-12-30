namespace Gargantua.Core;

/// Сначала записать целый файл и сбросить буферы. Только после этого заменить прежнее состояние.
internal static class StateFile
{
    // При первом сохранении учитываем и единственную копию под временным именем.
    public static bool Matches(string path, byte[]? expected)
    {
        try
        {
            var actual = File.ReadAllBytes(path);
            return expected is not null && actual.AsSpan().SequenceEqual(expected);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return expected is null && !File.Exists(path + ".new");
        }
    }

    public static void Write(string path, ReadOnlySpan<byte> data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var fresh = path + ".new";
        using (var file = new FileStream(fresh, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            file.Write(data);
            file.Flush(flushToDisk: true);
        }
        File.Move(fresh, path, true);
    }
}
