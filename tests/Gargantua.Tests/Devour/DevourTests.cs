using System.Diagnostics;
using System.Security.Cryptography;
using Gargantua.Core.Devour;
using Gargantua.Core.Junk;
using Gargantua.Core.Recorder;
using Gargantua.Core.Volume;

namespace Gargantua.Tests.Devour;

/// Настоящие файлы во временной папке. Папка своя у каждого теста и убирается за собой.
public abstract class OnDisk : IDisposable
{
    protected readonly string Root = Path.Combine(Path.GetTempPath(), "gargantua-tests", Guid.NewGuid().ToString("N")[..12]);
    protected readonly DateTime Scanned = DateTime.UtcNow.AddMinutes(-1);
    static readonly DateTime Old = DateTime.UtcNow.AddDays(-90);

    protected static CancellationToken Stop => TestContext.Current.CancellationToken;

    protected OnDisk() => Directory.CreateDirectory(Root);

    public void Dispose()
    {
        static void Clean(string dir)
        {
            foreach (var f in Directory.EnumerateFileSystemEntries(dir))
            {
                var a = File.GetAttributes(f);
                if ((a & FileAttributes.Directory) != 0)
                {
                    if ((a & FileAttributes.ReparsePoint) != 0) Directory.Delete(f);
                    else Clean(f);
                }
                else
                {
                    if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(f, FileAttributes.Normal);
                    File.Delete(f);
                }
            }
            Directory.Delete(dir);
        }
        Clean(Root);
        GC.SuppressFinalize(this);
    }

    protected string At(string relative) => Path.Combine(Root, relative);

    protected string Put(string relative, string text = "x", DateTime? written = null)
    {
        var path = At(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        File.SetCreationTimeUtc(path, written ?? Old);
        File.SetLastWriteTimeUtc(path, written ?? Old);
        return path;
    }

    protected Target Aim(string relative, string? twin = null)
    {
        var path = At(relative);
        var snapshot = FileTree.Inspect(path, Stop);
        if (Directory.Exists(path)) return new(path, true, 0, snapshot.Values.Count(s => s.Size >= 0), 0, 0) { Twin = twin is null ? null : At(twin), Snapshot = snapshot };
        var f = new FileInfo(path);
        return new(path, false, f.Length, 1, f.Length, UnixTime.FromDate(f.LastWriteTimeUtc)) { Twin = twin is null ? null : At(twin), Snapshot = snapshot };
    }

    protected static Finding Of(Method method, params Target[] targets) => new()
    {
        Kind = "test", Family = Family.Drafts, Title = "Проба", Why = "", After = "", Facts = [], Tier = Tier.Falling, Confidence = 1, Anchor = targets[0].Path,
        Targets = targets, Bytes = targets.Sum(t => t.Bytes), Files = targets.Sum(t => t.Files), Method = method, Selected = true,
    };
}

public class RemoverTests : OnDisk
{
    Remover Remover => new(Scanned);

    [Theory]
    [InlineData(@"Dropbox\data", @"Dropbox\data")]
    [InlineData(@"tree\Dropbox\data", "tree")]
    public void Snapshot_alone_cannot_authorize_protected_data(string file, string root)
    {
        var path = Put(file, "цел");
        var tally = new Tally();
        Remover.EraseRecorded(Aim(root), tally, null);
        Preserved(path, tally);
    }

    [Theory]
    [InlineData(@"archive-old\game.json.gz")]
    [InlineData(@"archive\other.json.gz")]
    [InlineData(@"archive\sub\game.json.gz")]
    [InlineData(@"archive\game.json.gz\child")]
    public void Archive_only_authorizes_the_named_file(string file)
    {
        var path = Put(file, "цел");
        var tally = new Tally();
        var target = Aim(file.EndsWith("child") ? @"archive\game.json.gz" : file);
        Remover.EraseRecorded(target, tally, new PathGuard.Archive(At("archive"), "game"));
        Preserved(path, tally);
    }

    const string BatchId = "20261229-200000-abcdef-0123456789abcdef0123456789abcdef";

    [Theory]
    [InlineData(@"vault-old\" + BatchId + @"\000\000")]
    [InlineData(@"vault\20261229-200001-abcdef-0123456789abcdef0123456789abcdef\000\000")]
    [InlineData(@"vault\" + BatchId + @"\000\other")]
    [InlineData(@"vault\" + BatchId + @"\000\000\001")]
    public void Vault_only_authorizes_object_roots_in_the_given_batch(string file)
    {
        var path = Put(file, "цел");
        var tally = new Tally();
        Remover.EraseRecorded(Aim(file), tally, new PathGuard.Portion(At("vault"), BatchId));
        Preserved(path, tally);
    }

    [Fact]
    public void Fresh_snapshot_cannot_authorize_deleting_a_restore_only_entry()
    {
        const string id = "20251102-120000-abcdef-1234";
        const string file = @"vault\" + id + @"\000\000-project.txt";
        var path = Put(file, "цел");
        var tally = new Tally();
        Remover.EraseRecorded(Aim(file), tally, new PathGuard.Portion(At("vault"), id));
        Preserved(path, tally);
    }

    static void Preserved(string path, Tally tally)
    {
        Assert.True(File.Exists(path));
        Assert.Equal("цел", File.ReadAllText(path));
        Assert.Equal(0, tally.Files);
        Assert.Equal(0, tally.Bytes);
        Assert.NotEmpty(Assert.Single(tally.Skipped).Reason);
    }

    [Fact]
    public void Archive_deletes_the_opened_record_in_its_protected_folder()
    {
        var store = new SessionStore(At("Dropbox"));
        store.Save(new Session { Id = "старая запись", GameId = "test", GameName = "Test", Seconds = 1,
            Summary = new(60, 60, 50, 40, 25, 0), Samples = [new() { Fps = 60 }] });
        Assert.NotNull(store.Load("старая запись", out var revision));
        store.Delete("старая запись", revision);
        Assert.False(File.Exists(At(@"Dropbox\старая запись.json.gz")));
    }

    [Fact]
    public void Purge_deletes_a_recorded_tree_in_its_protected_vault()
    {
        Put(@"tree\data");
        var q = new Quarantine(At("state"), Scanned, vault: At(@"Dropbox\"));
        var batch = q.Swallow(Of(Method.Quarantine, Aim("tree")), out _, stop: Stop);
        var root = Assert.Single(batch.Items).At;
        Assert.True(Directory.Exists(root));
        var result = q.Purge(batch.Id, stop: Stop);
        Assert.Empty(result.Skipped);
        Assert.Equal(1, result.Files);
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void Tree_disappears_with_read_only_and_hidden_files()
    {
        File.SetAttributes(Put(@"junk\a\readonly.bin"), FileAttributes.ReadOnly);
        File.SetAttributes(Put(@"junk\a\b\hidden.bin"), FileAttributes.Hidden | FileAttributes.System);

        var r = Remover.Delete(Aim("junk"));

        Assert.False(Directory.Exists(At("junk")));
        Assert.Equal(2, r.Files);
        Assert.Empty(r.Skipped);
    }

    [Fact]
    public void Link_is_removed_but_what_it_points_to_survives()
    {
        var precious = Put(@"precious\diploma.docx", "год работы");
        Directory.CreateDirectory(At("junk"));
        Junction(At(@"junk\link"), At("precious"));

        Remover.Delete(Aim("junk"));

        Assert.False(Directory.Exists(At("junk")));
        Assert.Equal("год работы", File.ReadAllText(precious));
    }

    [Fact]
    public void Busy_file_is_skipped_with_the_name_of_its_owner_and_the_rest_goes()
    {
        Put(@"junk\free.bin");
        using var busy = new FileStream(Put(@"junk\busy.bin"), FileMode.Open, FileAccess.Read, FileShare.Read);

        var r = Remover.Delete(Aim("junk"));

        Assert.False(File.Exists(At(@"junk\free.bin")));
        Assert.True(File.Exists(At(@"junk\busy.bin")));
        var skip = Assert.Single(r.Skipped);
        Assert.Equal(At(@"junk\busy.bin"), skip.Path);
        Assert.Contains(Process.GetCurrentProcess().ProcessName, skip.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, r.Files);
    }

    [Fact]
    public async Task Busy_file_reports_both_readers_without_counting_a_deletion()
    {
        var path = Put("busy.bin", "цел");
        using var busy = File.OpenRead(path);
        const string script = """
            $ErrorActionPreference = 'Stop'
            $file = [IO.File]::OpenRead($env:GARGANTUA_BUSY_FILE)
            try {
                [Console]::WriteLine('ready')
                $null = [Console]::ReadLine()
            } finally { $file.Dispose() }
            """;
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            ArgumentList = { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", script },
            Environment = { ["GARGANTUA_BUSY_FILE"] = path },
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        using var reader = Process.Start(start)!;
        bool exitedNormally;
        bool exited;
        try
        {
            Assert.Equal("ready", await reader.StandardOutput.ReadLineAsync(Stop).AsTask().WaitAsync(TimeSpan.FromSeconds(15), Stop));
            var r = Remover.Delete(Aim("busy.bin"));
            var skip = Assert.Single(r.Skipped);
            Assert.Equal(path, skip.Path);
            Assert.Equal(0, r.Files);
            Assert.Equal(0, r.Bytes);
            Assert.Equal("цел", File.ReadAllText(path));
            using var self = Process.GetCurrentProcess();
            Assert.Contains(self.ProcessName, skip.Reason, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("powershell", skip.Reason, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { reader.StandardInput.Close(); }
            finally
            {
                exitedNormally = reader.WaitForExit(5000);
                if (!exitedNormally)
                    reader.Kill();
                exited = exitedNormally || reader.WaitForExit(5000);
            }
        }
        Assert.True(exited, "Reader did not exit after Kill.");
        Assert.True(exitedNormally, "Reader required forced termination.");
        Assert.Equal(0, reader.ExitCode);
    }

    [Fact]
    public void Reused_pid_does_not_identify_a_new_process_as_the_owner()
    {
        var names = FileOwners.Names([(42, 100)], [new(42, 0, "other.exe", 0, 0, 0, 101, 1, 0, null)]);
        Assert.Empty(names);
    }

    [Fact]
    public void Owners_with_the_same_short_name_ignore_case()
    {
        var names = FileOwners.Names([(42, 100), (43, 101)], [
            new(42, 0, "Reader.exe", 0, 0, 0, 100, 1, 0, null),
            new(43, 0, "READER.EXE", 0, 0, 0, 101, 1, 0, null)
        ]);
        Assert.Equal("Reader", Assert.Single(names));
    }

    [Fact]
    public void One_recent_file_protects_the_whole_directory()
    {
        Put(@"junk\old.bin");
        Put(@"junk\new.bin", written: DateTime.UtcNow);

        Remover.Delete(Aim("junk"));

        Assert.True(File.Exists(At(@"junk\new.bin")));
        Assert.True(File.Exists(At(@"junk\old.bin")));
    }

    [Fact]
    public void Single_file_that_changed_since_the_scan_is_left_alone()
    {
        Put("single.bin", "было");
        var target = Aim("single.bin");
        Put("single.bin", "стало совсем другое");

        var r = Remover.Delete(target);

        Assert.True(File.Exists(target.Path));
        Assert.Single(r.Skipped);
    }

    [Fact]
    public void Very_long_and_cyrillic_paths_are_removed()
    {
        var deep = "мусор";
        for (var i = 0; i < 12; i++) deep = Path.Combine(deep, $"очень-длинное-имя-папки-номер-{i:00}");
        Put(Path.Combine(deep, "файл.bin"));
        Assert.True(At(deep).Length > 300);

        Remover.Delete(Aim("мусор"));

        Assert.False(Directory.Exists(At("мусор")));
    }

    static void Junction(string link, string target)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }
}

public class PathGuardTests
{
    static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static TheoryData<string> Forbidden =>
    [
        @"C:\", @"D:\", @"C:\Windows", @"C:\Windows\System32", @"C:\Windows\System32\drivers\etc\hosts", @"C:\Program Files", @"C:\Users", @"C:\ProgramData",
        @"C:\Windows\Installer", @"C:\Windows\Installer\{GUID}\icon.exe", @"D:\$Extend", @"D:\System Volume Information", @"D:\$RECYCLE.BIN",
        Profile, Path.Combine(Profile, "AppData"), Path.Combine(Profile, @"AppData\Local"), Path.Combine(Profile, @"AppData\Roaming"), Path.Combine(Profile, "Documents"),
        Path.Combine(Profile, "Desktop"), Path.Combine(Profile, "Downloads"), @"D:\a\..\..\Windows", "relative\\path", "", @"\\server\share\x",
        Path.Combine(Profile, ".ssh"), Path.Combine(Profile, @".ssh\id_ed25519"),
        @"C:\Windows\Installer\135d213.msi", @"C:\Windows.old", @"C:\$WinREAgent", @"D:\$RECYCLE.BIN\S-1-5-21-9-9-9-1000",
        @"C:\Windows\MEMORY.DMP\wrong", @"D:\$Gargantua\old", @"D:\Users\other\notes", @"C:\Users\other\Downloads\x",
        @"D:\cache\tmp.bin:stream", @"D:\cache\spare. \tmp", Path.Combine(Profile, @"OneDrive\photo.jpg"),
    ];

    public static TheoryData<string> Allowed =>
    [
        @"C:\Windows\Temp\x", @"C:\Windows\SoftwareDistribution\Download\abc",
        @"D:\code\game\target", @"C:\Program Files\Roblox\Versions\version-aaa", @"C:\Windows\MEMORY.DMP",
        Path.Combine(Profile, @"AppData\Local\Discord\app-1.0.1"), Path.Combine(Profile, @"Downloads\setup.exe"),
    ];

    [Theory, MemberData(nameof(Forbidden))]
    public void Vital_places_are_out_of_reach(string path) => Assert.False(PathGuard.Allows(path));

    [Theory, MemberData(nameof(Allowed))]
    public void Junk_is_within_reach(string path) => Assert.True(PathGuard.Allows(path));
}

public class QuarantineTests : OnDisk
{
    Quarantine Quarantine => new(At("state"), Scanned, vault: At("vault"));

    [Fact]
    public void Swallowed_things_come_back_byte_for_byte()
    {
        Put(@"proj\venv\lib\a.py", "print('привет')");
        Put(@"proj\big.zip", new string('z', 100_000));
        var before = Fingerprint(At("proj"));
        var q = Quarantine;

        var batch = q.Swallow(Of(Method.Quarantine, Aim(@"proj\venv"), Aim(@"proj\big.zip")), out _, stop: Stop);
        Assert.False(Directory.Exists(At(@"proj\venv")));
        Assert.False(File.Exists(At(@"proj\big.zip")));

        var back = q.Restore(batch.Id);

        Assert.Equal(before, Fingerprint(At("proj")));
        Assert.Equal(2, back.Returned);
        Assert.Empty(q.List());
    }

    [Fact]
    public void Place_taken_since_then_is_not_overwritten()
    {
        Put("report.docx", "старое");
        var q = Quarantine;
        var batch = q.Swallow(Of(Method.Quarantine, Aim("report.docx")), out _, stop: Stop);
        Put("report.docx", "новое");

        q.Restore(batch.Id);

        Assert.Equal("новое", File.ReadAllText(At("report.docx")));
        Assert.Contains(Directory.GetFiles(Root, "report*"), f => File.ReadAllText(f) == "старое");
    }

    [Fact]
    public void Locked_return_keeps_both_records_and_retry_reports_the_new_path()
    {
        const string name = "Возврат.part";
        var path = Put(name, new string('я', 4 << 20));
        var hash = SHA256.HashData(File.ReadAllBytes(path));
        var written = File.GetLastWriteTimeUtc(path);
        var q = Quarantine;
        var batch = q.Swallow(Of(Method.Quarantine, Aim(name)), out _, stop: Stop);
        var saved = Assert.Single(batch.Items).At;
        using (File.Open(saved, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var refused = q.Restore(batch.Id);
            Assert.Equal(0, refused.Returned);
            Assert.False(string.IsNullOrWhiteSpace(Assert.Single(refused.Failed).Reason));
            Assert.Equal(batch.Id, Assert.Single(q.List()).Id);
            Assert.Equal(2, Directory.GetFiles(At(@"state\quarantine")).Length);
        }
        Put(name, "занято");
        var restored = Quarantine.Restore(batch.Id);
        Assert.Empty(restored.Failed);
        Assert.Equal(1, restored.Returned);
        Assert.Equal(1, restored.Renamed);
        Assert.Equal("занято", File.ReadAllText(path));
        var other = Assert.Single(Directory.GetFiles(Root, "*.part"), f => f != path);
        Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(other)));
        Assert.Equal(written, File.GetLastWriteTimeUtc(other));
        Assert.Empty(q.List());
        Assert.Equal(other, restored.FirstRename);
    }

    [Fact]
    public void Quarantine_survives_a_restart_of_the_program()
    {
        Put("a.bin", "данные");
        var batch = Quarantine.Swallow(Of(Method.Quarantine, Aim("a.bin")), out _, stop: Stop);

        var again = Quarantine;

        Assert.Equal(batch.Id, Assert.Single(again.List()).Id);
        again.Restore(batch.Id);
        Assert.Equal("данные", File.ReadAllText(At("a.bin")));
    }

    [Fact]
    public void Only_the_explicitly_chosen_batch_is_purged()
    {
        Put("old.bin"); Put("new.bin");
        var q = Quarantine;
        var old = q.Swallow(Of(Method.Quarantine, Aim("old.bin")), out _, stop: Stop);
        var fresh = q.Swallow(Of(Method.Quarantine, Aim("new.bin")), out _, stop: Stop);

        Assert.Equal(2, q.List().Count);
        q.Purge(old.Id, stop: Stop);

        Assert.Equal(fresh.Id, Assert.Single(q.List()).Id);
        q.Purge(fresh.Id, stop: Stop);
        Assert.Empty(q.List());
        Assert.Empty(Directory.GetFiles(At("vault"), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void Copy_is_taken_only_while_its_twin_is_intact()
    {
        Put(@"live\a.bin", "одно и то же"); Put(@"old\a.bin", "одно и то же");
        Put(@"live\b.bin", "содержимое-1"); Put(@"old\b.bin", "содержимое-2");
        Put(@"old\c.bin", "двойника уже нет");

        Quarantine.Swallow(Of(Method.Quarantine, Aim(@"old\a.bin", @"live\a.bin"), Aim(@"old\b.bin", @"live\b.bin"), Aim(@"old\c.bin", @"live\c.bin")), out var r, stop: Stop);

        Assert.False(File.Exists(At(@"old\a.bin")));
        Assert.True(File.Exists(At(@"old\b.bin")));
        Assert.True(File.Exists(At(@"old\c.bin")));
        Assert.Equal(2, r.Skipped.Count);
    }

    [Fact]
    public void Whole_folder_copy_needs_every_file_to_exist_in_the_twin()
    {
        Put(@"live\p\1.txt", "1"); Put(@"live\p\2.txt", "2"); Put(@"live\p\extra.txt", "живая копия может быть больше");
        Put(@"old\p\1.txt", "1"); Put(@"old\p\2.txt", "2");
        Put(@"live\q\1.txt", "1");
        Put(@"old\q\1.txt", "1"); Put(@"old\q\only-here.txt", "уникальное");

        Quarantine.Swallow(Of(Method.Quarantine, Aim(@"old\p", @"live\p"), Aim(@"old\q", @"live\q")), out var r, stop: Stop);

        Assert.False(Directory.Exists(At(@"old\p")));
        Assert.Equal("уникальное", File.ReadAllText(At(@"old\q\only-here.txt")));
        Assert.Single(r.Skipped);
    }

    static string Fingerprint(string dir) => string.Join('\n', Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
        .Select(f => $"{Path.GetRelativePath(dir, f)} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))} {File.GetLastWriteTimeUtc(f):O}"));
}

public class SqueezerTests : OnDisk
{
    sealed class Samples(string file, CancellationTokenSource stop) : IReadOnlyList<string>
    {
        public int Reads;
        public int Count => 12;
        public string this[int i]
        {
            get
            {
                if (Interlocked.Increment(ref Reads) == 2) stop.Cancel();
                return file;
            }
        }
        public IEnumerator<string> GetEnumerator() => Enumerable.Range(0, Count).Select(i => this[i]).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void Cancellation_during_sampling_stops_new_probes_and_closes_existing_ones()
    {
        using var stop = new CancellationTokenSource();
        var samples = new Samples(Put("sample.raw", new string('x', 1 << 20)), stop);
        var scratch = Directory.CreateDirectory(At("scratch"));
        Assert.ThrowsAny<OperationCanceledException>(() => Squeezer.Predict(samples, scratch.FullName, stop.Token));
        Assert.InRange(samples.Reads, 2, 5);
        Assert.Empty(scratch.GetFiles());
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 11)]
    public void Unavailable_shares_save_nothing(bool locked, int unavailable)
    {
        var good = Put("a.bgra", new string('x', 1 << 20));
        var other = locked ? Put("busy.bgra", new string('y', 1 << 20)) : At("missing.bgra");
        using var held = locked ? File.OpenHandle(other, FileMode.Open, FileAccess.Read, FileShare.None) : null;
        var scratch = At("scratch");
        Assert.Null(Squeezer.Predict([], scratch, Stop));
        Assert.Null(Squeezer.Predict([other], scratch, Stop));
        var ratio = Squeezer.Predict([good, .. Enumerable.Repeat(other, unavailable)], scratch, Stop)!.Value;
        Assert.InRange(ratio, unavailable / (unavailable + 1.0), (unavailable + 0.5) / (unavailable + 1));
    }

    [Fact]
    public void Short_and_long_samples_represent_equal_shares()
    {
        var loose = Put("long.bgra", new string('x', 1 << 20));
        var dense = At("short.bgra");
        File.WriteAllBytes(dense, RandomNumberGenerator.GetBytes(64 << 10));
        var ratio = Squeezer.Predict([loose, dense], At("scratch"), Stop)!.Value;
        Assert.InRange(ratio, 0.5, 0.55);
    }

    [Fact]
    public void Squeezed_file_reads_the_same_and_takes_less_space()
    {
        var path = Put("frames.bgra", string.Concat(Enumerable.Repeat("пиксель за пикселем ", 60_000)));
        var before = SHA256.HashData(File.ReadAllBytes(path));
        var size = Squeezer.SizeOnDisk(path);

        Assert.Equal(SqueezeOutcome.Squeezed, Squeezer.Squeeze(path));

        Assert.True(Squeezer.SizeOnDisk(path) < size / 4);
        Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(path)));
        Assert.True(Squeezer.Release(path));
        Assert.Equal(size, Squeezer.SizeOnDisk(path));
        Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(path)));
    }

    [Fact]
    public void Dense_file_is_left_as_it_was()
    {
        var path = At("noise.bin");
        File.WriteAllBytes(path, RandomNumberGenerator.GetBytes(300_000));

        Assert.Equal(SqueezeOutcome.NotWorth, Squeezer.Squeeze(path));
    }

    [Fact]
    public void Forecast_matches_the_real_result()
    {
        var random = new Random(7);
        var text = string.Concat(Enumerable.Range(0, 200_000).Select(_ => (char)('a' + random.Next(4))));
        string[] files = [Put("a.txt", text), Put("b.txt", text), Put("c.txt", text)];

        var forecast = Squeezer.Predict(files, At("scratch"), Stop)!.Value;
        Assert.Empty(Directory.GetFileSystemEntries(At("scratch")));
        Assert.All(files, f => Assert.Equal(text, File.ReadAllText(f)));
        Assert.True(forecast < 0.5);
        var real = files.Sum(f => { Squeezer.Squeeze(f); return Squeezer.SizeOnDisk(f); }) / (double)files.Sum(f => new FileInfo(f).Length);

        Assert.Equal(real, forecast, 0.03);
    }
}

public class DevourEngineTests : OnDisk
{
    DevourEngine Engine => new(new Quarantine(At("state"), Scanned, At("vault")), Scanned);

    [Theory]
    [InlineData(-110592, true, "−108 КБ")]
    [InlineData(110592, true, "+108 КБ")]
    [InlineData(0, true, "0 Б")]
    [InlineData(0, false, "нет данных")]
    public void Meal_log_distinguishes_windows_space_change_from_quarantine(long delta, bool comparable, string expected)
    {
        var drives = new Dictionary<char, (long, long, long)>();
        if (comparable) drives['X'] = (200000, 200000 + delta, 500000000);
        const long held = 190L << 20;
        var report = new DevourReport(Scanned, 1, delta, held,
            [new("id", "личное", Method.Quarantine, held, 1, 0, [], "batch")], drives);

        Assert.Equal("Поглощение: обработано находок 1, пропущено файлов 0, перенесено в карантин 190 МБ. " +
            $"Изменение свободного места по данным Windows на томах, доступных до и после: {expected}", report.ToString());
        Assert.Equal(delta, report.Freed);
    }

    [Fact]
    public void Report_keeps_drive_capacity_so_it_can_be_shown_after_a_disconnect()
    {
        var drive = new DriveInfo(Path.GetPathRoot(Root)!);
        var report = Engine.Run([], null, Stop);
        var sample = report.Drives[drive.Name[0]];
        Assert.Equal(drive.TotalSize, sample.Total);
    }

    [Fact]
    public void Report_tells_what_really_happened_to_each_finding()
    {
        Put(@"junk\a.bin", new string('a', 50_000)); Put("maybe.zip", new string('b', 50_000));
        using var busy = new FileStream(Put(@"held\x.bin"), FileMode.Open, FileAccess.Read, FileShare.Read);
        var gone = Of(Method.Delete, Aim("junk")) with { Anchor = "1" };
        var kept = Of(Method.Quarantine, Aim("maybe.zip")) with { Anchor = "2" };
        var stuck = Of(Method.Delete, Aim("held")) with { Anchor = "3" };
        var steps = new List<DevourProgress>();

        var report = Engine.Run([gone, kept, stuck], steps.Add, Stop);

        Assert.Equal(1, report.Outcomes.Single(o => o.FindingId == gone.Id).Files);
        Assert.NotNull(report.Outcomes.Single(o => o.FindingId == kept.Id).QuarantineId);
        Assert.Equal(1, report.Outcomes.Single(o => o.FindingId == stuck.Id).SkippedCount);
        Assert.Equal(3, steps.Where(s => s.Done).Select(s => s.FindingId).Distinct().Count());
    }

    [Fact]
    public void Package_list_is_written_before_the_environment_goes_and_never_overwrites()
    {
        Put(@"ml\venv\pyvenv.cfg"); Put(@"ml\requirements.gargantua.txt", "прошлый список");
        var f = Of(Method.Quarantine, Aim(@"ml\venv")) with { Recipe = new(At(@"ml\requirements.gargantua.txt"), "numpy==2.1.0") };

        Engine.Run([f], null, Stop);

        Assert.Equal("прошлый список", File.ReadAllText(At(@"ml\requirements.gargantua.txt")));
        Assert.Contains(Directory.GetFiles(At("ml")), p => File.ReadAllText(p) == "numpy==2.1.0");
    }

    [Fact]
    public void Forbidden_place_is_refused_even_if_a_detector_asks_for_it()
    {
        var f = Of(Method.Delete, new Target(@"C:\Windows\System32", true, 0, 0, 0, 0));

        var o = Assert.Single(Engine.Run([f], null, Stop).Outcomes);

        Assert.Equal(0, o.Files);
        Assert.Equal(1, o.SkippedCount);
        Assert.True(Directory.Exists(@"C:\Windows\System32"));
    }

    [Fact]
    public void Folder_is_squeezed_by_the_same_rule_as_the_forecast()
    {
        var loose = Put(@"data\frames.bgra", string.Concat(Enumerable.Repeat("кадр ", 60_000)));
        var other = Put(@"data\film.mp4", string.Concat(Enumerable.Repeat("кадр ", 60_000)));
        var size = Squeezer.SizeOnDisk(other);

        var target = Aim("data");
        var forecast = target with { Compressible = new HashSet<ulong> { target.Snapshot!["frames.bgra"].Id } };
        var o = Assert.Single(Engine.Run([Of(Method.Squeeze, forecast)], null, Stop).Outcomes);

        Assert.True(Squeezer.SizeOnDisk(loose) < size / 4);
        Assert.Equal(size, Squeezer.SizeOnDisk(other));
        Assert.Equal(1, o.Files);
        Assert.True(o.Bytes > 0);
    }
}
