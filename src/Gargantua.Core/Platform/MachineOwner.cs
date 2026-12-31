namespace Gargantua.Core.Platform;

/// Журналы принадлежат пользователям, оборудование общее для всех сеансов.
public static class MachineOwner
{
    public static IDisposable? TryEnter() => TryEnter("Gargantua-Owner");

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
}
