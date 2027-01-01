namespace Gargantua.Core.Platform;

/// Журналы принадлежат пользователям, оборудование общее для всех сеансов.
public static class MachineOwner
{
    public static IDisposable? TryEnter() => TryEnter("Gargantua-Owner");

#if WINDOWS
    internal static IDisposable? TryEnter(string name)
    {
        try
        {
            var handle = new EventWaitHandle(false, EventResetMode.ManualReset, @"Global\" + name, out var acquired);
            if (acquired) return handle;
            handle.Dispose();
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException) { }
        return null;
    }
#else
    // На Linux владелец — блокировка файла: второй экземпляр не может открыть её без FileShare.None.
    internal static IDisposable? TryEnter(string name)
    {
        var dir = Directory.Exists("/var/lock") ? "/var/lock" : Path.GetTempPath();
        try
        {
            var file = new FileStream(Path.Combine(dir, name + ".lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            try
            {
                file.SetLength(0);
                file.Write([.. BitConverter.GetBytes(Environment.ProcessId)]);
                file.Flush();
                return file;
            }
            catch
            {
                file.Dispose();
                throw;
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { }
        return null;
    }
#endif
}