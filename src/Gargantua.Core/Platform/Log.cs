namespace Gargantua.Core;

/// Где живёт утилита и куда пишет.
public static class Home
{
    internal static readonly string DefaultFolder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Gargantua");
    public static string Folder { get; set; } = DefaultFolder;

    public static string At(params string[] parts)
    {
        var path = Path.Combine([Folder, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }
}

public static class Log
{
    const long MaxBytes = 1 << 20;
    static readonly Lock Gate = new();

    public static void Write(string text)
    {
        try
        {
            lock (Gate)
            {
                var path = Home.At("log.txt");
                if (new FileInfo(path) is { Exists: true, Length: > MaxBytes }) File.Move(path, path + ".old", true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
