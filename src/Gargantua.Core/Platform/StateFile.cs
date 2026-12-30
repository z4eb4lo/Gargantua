namespace Gargantua.Core;

/// Сначала записать целый файл и сбросить буферы. Только после этого заменить прежнее состояние.
internal static class StateFile
{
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
