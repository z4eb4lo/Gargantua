using System.Xml.Linq;

namespace Gargantua.Tests.Host;

/// Тесты не регистрируют задачи в Windows. Планировщик разбирает описание только в памяти.
public sealed class AutostartTests
{
    const string Exe = @"C:\Program Files\Тест & проверка\Gargantua.exe";
    static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    public sealed class Entry(string xml)
    {
        public string Xml { get; set; } = xml;
        public bool Ran { get; private set; }
        public void Run(object? args) => Ran = true;
    }

    public sealed class Folder
    {
        public Entry? Current;
        public bool Denied;
        public Entry GetTask(string name)
        {
            if (name != "Gargantua" || Current is null) throw new FileNotFoundException();
            return Current;
        }

        public void RegisterTask(string name, string xml, int flags, string? user, object? password, int logon, object? sddl)
        {
            if (name != "Gargantua" || flags != (Current is null ? 2 : 4) || logon != 3 || password is not null)
                throw new InvalidOperationException("Неверные параметры регистрации");
            Current = new(xml);
        }

        public void DeleteTask(string name, int flags)
        {
            if (Denied) throw new UnauthorizedAccessException();
            if (name != "Gargantua" || flags != 0 || Current is null) throw new FileNotFoundException();
            Current = null;
        }
    }

    readonly Folder _folder = new();
    LogonTask Task => new(_folder, Exe);

    [Fact]
    public void Missing_task_is_off_and_disabling_it_is_harmless()
    {
        Assert.False(Task.Enabled);
        Assert.False(Task.Wake());
        Task.Set(false);
    }

    [Fact]
    public void Windows_accepts_the_logon_task_and_the_right_executable_is_started_in_the_tray()
    {
        Task.Set(true);
        dynamic windows = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
        windows.Connect();
        dynamic definition = windows.NewTask(0);
        definition.XmlText = _folder.Current!.Xml;
        _folder.Current.Xml = (string)definition.XmlText;
        var root = XElement.Parse(_folder.Current.Xml);
        Assert.Equal(Exe, root.Descendants(Ns + "Command").Single().Value);
        Assert.Equal("--tray", root.Descendants(Ns + "Arguments").Single().Value);
        Assert.Equal("InteractiveToken", root.Descendants(Ns + "LogonType").Single().Value);
        Assert.Single(root.Descendants(Ns + "LogonTrigger"));
        Assert.True(Task.Enabled);
        Assert.True(Task.Wake());
        Assert.True(_folder.Current.Ran);
        Task.Set(false);
        Assert.Null(_folder.Current);
    }

    [Theory]
    [InlineData("Settings")]
    [InlineData("LogonTrigger")]
    public void A_disabled_task_or_trigger_cannot_start_the_app_until_reenabled(string parent)
    {
        Task.Set(true);
        var root = XElement.Parse(_folder.Current!.Xml);
        root.Descendants(Ns + parent).Single().SetElementValue(Ns + "Enabled", false);
        _folder.Current.Xml = root.ToString();
        Assert.False(Task.Enabled);
        Assert.False(Task.Wake());
        Assert.False(_folder.Current.Ran);
        Task.Set(true);
        Assert.True(Task.Enabled);
    }

    [Theory]
    [InlineData("Command", @"D:\Другой\Gargantua.exe")]
    [InlineData("Arguments", "--quit")]
    [InlineData("UserId", "S-1-5-18")]
    public void An_unrelated_task_with_the_same_name_is_never_run_replaced_or_deleted(string field, string value)
    {
        Task.Set(true);
        var entry = _folder.Current!;
        var root = XElement.Parse(entry.Xml);
        root.Descendants(Ns + field).First().Value = value;
        entry.Xml = root.ToString();
        Assert.False(Task.Enabled);
        Assert.False(Task.Wake());
        Assert.False(entry.Ran);
        Assert.Throws<InvalidOperationException>(() => Task.Set(true));
        Assert.Throws<InvalidOperationException>(() => Task.Set(false));
        Assert.Same(entry, _folder.Current);
    }

    [Fact]
    public void Failed_delete_is_reported_and_does_not_change_the_displayed_state()
    {
        Task.Set(true);
        _folder.Denied = true;
        Assert.Throws<UnauthorizedAccessException>(() => Task.Set(false));
        Assert.True(Task.Enabled);
    }
}
