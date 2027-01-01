using System.Text.Json;
using Gargantua.Core.Devour;
using Gargantua.Core.Junk;

namespace Gargantua.Tests.Devour;

public class ManifestTests : OnDisk
{
    Quarantine Q => new(At("state"), Scanned, At("vault"));
    string Record(Batch b) => At($@"state\quarantine\{b.Id}.json");

    Batch Store(string name = "draft.bin")
    {
        Put(name, "draft");
        return Q.Swallow(Of(Method.Quarantine, Aim(name)), out _, stop: Stop);
    }

    [Theory]
    [InlineData("parent", true)]
    [InlineData("parent", false)]
    [InlineData(@"parent\state", true)]
    [InlineData(@"parent\state", false)]
    [InlineData(@"parent\state\quarantine", true)]
    [InlineData(@"parent\state\quarantine", false)]
    public void Missing_records_require_ordinary_existing_directories(string part, bool junction)
    {
        var q = new Quarantine(At(@"parent\state"), Scanned, vault: At("vault"));
        var path = At(part);
        var parent = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Assert.Empty(q.List(() => Assert.Fail()));
        q.Reserved();
        Assert.Empty(parent.GetFileSystemInfos());

        var target = Directory.CreateDirectory(At("empty"));
        if (junction)
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
                $"/d /c mklink /J \"{path}\" \"{target.FullName}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!;
            p.WaitForExit();
            Assert.Equal(0, p.ExitCode);
        }
        else File.WriteAllText(path, "keep");
        try
        {
            var signals = 0;
            Assert.Empty(q.List(() => signals++));
            Assert.Equal(1, signals);
            Assert.ThrowsAny<IOException>(() => q.Reserved());
            Assert.Empty(target.GetFileSystemInfos());
            if (!junction) Assert.Equal("keep", File.ReadAllText(path));
        }
        finally
        {
            if (junction) Directory.Delete(path);
            else File.Delete(path);
        }
        var restored = Directory.CreateDirectory(path);
        Assert.Empty(q.List(() => Assert.Fail()));
        q.Reserved();
        Assert.Empty(restored.GetFileSystemInfos());
        Assert.False(Directory.Exists(At("vault")));
        Directory.Move(At("parent"), At("released"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Losing_all_copies_blocks_cleanup_until_the_records_return(bool wholeFolder)
    {
        var lost = Store("lost");
        var known = wholeFolder ? null : Store("known");
        var records = At(@"state\quarantine");
        if (wholeFolder) Directory.Move(records, At("copies"));
        else
        {
            File.Move(Record(lost), At("copy"));
            File.Move(Record(lost) + ".bak", At("backup"));
        }

        var incomplete = false;
        var shown = Q.List(() => incomplete = true);
        Assert.True(incomplete);
        Assert.Throws<InvalidOperationException>(() => Q.Reserved());
        Assert.Throws<InvalidOperationException>(() => Store("next"));
        Assert.Equal("draft", File.ReadAllText(At("next")));
        if (known is null)
        {
            Assert.Empty(shown);
            Assert.False(Directory.Exists(records));
            Directory.Move(At("copies"), records);
        }
        else
        {
            Assert.Equal(known.Id, Assert.Single(shown).Id);
            Assert.NotEmpty(Q.Purge(known.Id, stop: Stop).Skipped);
            Assert.Equal(1, Q.Restore(known.Id).Returned);
            Assert.Equal("draft", File.ReadAllText(At("known")));
            File.Move(At("copy"), Record(lost));
            File.Move(At("backup"), Record(lost) + ".bak");
        }
        Assert.Equal("draft", File.ReadAllText(Assert.Single(lost.Items).At));
        Assert.Equal(lost.Revision, Assert.Single(Q.List(() => Assert.Fail())).Revision);
        Q.Reserved();
        Assert.Equal(1, Q.Restore(lost.Id).Returned);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Matching_copies_do_not_cover_an_extra_hidden_target(bool folder)
    {
        var b = Store();
        var extra = At($@"vault\{b.Id}\000\001");
        if (folder) Directory.CreateDirectory(extra);
        else File.WriteAllText(extra, "hidden");
        File.SetAttributes(extra, File.GetAttributes(extra) | FileAttributes.Hidden);
        var incomplete = false;
        var q = new Quarantine(At("state"), Scanned, vault: At(@"vault\"));
        Assert.Equal(b.Revision, Assert.Single(q.List(() => incomplete = true)).Revision);
        Assert.True(incomplete);
        Assert.NotEmpty(q.Purge(b.Id, stop: Stop).Skipped);
        Assert.Equal("draft", File.ReadAllText(Assert.Single(b.Items).At));
        if (folder) Assert.Empty(Directory.GetFileSystemEntries(extra));
        else Assert.Equal("hidden", File.ReadAllText(extra));
    }

    [Fact]
    public void Empty_service_folders_are_harmless_but_an_unrecorded_legacy_file_is_not()
    {
        Assert.Empty(Q.List(() => Assert.Fail()));
        Assert.False(Directory.Exists(At("vault")));
        const string group = @"vault\20251102-120000-abcdef-1234\000";
        Directory.CreateDirectory(At(group));
        Q.Reserved();
        var saved = Put(group + @"\000-project.txt", "project");
        Assert.Throws<InvalidOperationException>(() => Q.Reserved());
        Assert.Equal("project", File.ReadAllText(saved));
    }

    [Fact]
    public void A_junction_to_an_empty_group_cannot_prove_completeness()
    {
        var parent = Directory.CreateDirectory(At(@"vault\batch"));
        var target = Directory.CreateDirectory(At("elsewhere"));
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
            $"/d /c mklink /J \"{parent.FullName}\\000\" \"{target.FullName}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
        Assert.Throws<InvalidOperationException>(() => Q.Reserved());
        Assert.Empty(target.GetFileSystemInfos());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Restore_keeps_both_records_when_a_returned_items_parent_is_a_junction(int level)
    {
        var b = Store();
        var item = Assert.Single(b.Items);
        File.Move(item.At, item.From);
        var folder = new[] { At("vault"), At($@"vault\{b.Id}"), Path.GetDirectoryName(item.At)! }[level];
        Directory.Move(folder, At("original"));
        var target = Directory.CreateDirectory(At("empty"));
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
            $"/d /c mklink /J \"{folder}\" \"{target.FullName}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
        try
        {
            Assert.NotEmpty(Q.Restore(b.Id).Failed);
            Assert.Equal(b.Revision, Assert.Single(Q.List()).Revision);
            Assert.Empty(target.GetFileSystemInfos());
            Assert.Equal("draft", File.ReadAllText(item.From));
        }
        finally { Directory.Delete(folder); }
        Directory.Move(At("original"), folder);
        Assert.Empty(Q.Restore(b.Id).Failed);
        Assert.Empty(Q.List());
        Assert.Equal("draft", File.ReadAllText(item.From));
    }

    [Fact]
    public void Restore_recognizes_the_original_before_creation_of_the_group()
    {
        var b = Store();
        var item = Assert.Single(b.Items);
        File.Move(item.At, item.From);
        Directory.Delete(Path.GetDirectoryName(item.At)!);
        var text = JsonSerializer.Serialize(b with { Pending = true });
        foreach (var path in new[] { Record(b), Record(b) + ".bak" }) File.WriteAllText(path, text);
        Assert.Empty(Q.Restore(b.Id).Failed);
        Assert.Empty(Q.List());
        Assert.Equal("draft", File.ReadAllText(item.From));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_interrupted_purge_can_finish_after_the_first_item_is_already_gone(bool restore)
    {
        Assert.SkipUnless(Environment.IsPrivilegedProcess, "нужны права администратора для проверки записи NTFS");
        Put("one", "first");
        Put("two", "second");
        var b = Q.Swallow(Of(Method.Quarantine, Aim("one"), Aim("two")), out _, stop: Stop);
        Assert.Throws<OperationCanceledException>(() =>
            Q.Purge(b.Id, (_, _) => throw new OperationCanceledException(Stop), Stop));
        Assert.True(Assert.Single(Q.List()).Partial);
        Assert.False(File.Exists(b.Items[0].At));
        Assert.Equal("second", File.ReadAllText(b.Items[1].At));
        if (restore)
        {
            var back = Q.Restore(b.Id);
            Assert.Equal(1, back.Returned);
            Assert.Contains(back.Failed, s => s.Reason.Contains("прервано"));
            Assert.Equal("second", File.ReadAllText(At("two")));
        }
        else
        {
            var done = Q.Purge(b.Id, stop: Stop);
            Assert.Equal(1, done.Files);
            Assert.Equal(6, done.Bytes);
            Assert.Empty(done.Skipped);
        }
        Assert.False(File.Exists(At("one")));
        Assert.Empty(Q.List());
        Assert.Empty(Directory.GetFiles(At(@"state\quarantine")));
    }

    [Theory]
    [InlineData("folders", false)]
    [InlineData("folders", true)]
    [InlineData("none", false)]
    [InlineData("none", true)]
    [InlineData("zero", false)]
    [InlineData("zero", true)]
    public void Purge_records_actual_losses_even_when_no_bytes_were_removed(string extra, bool restore)
    {
        if (!restore && extra != "none")
            Assert.SkipUnless(Environment.IsPrivilegedProcess, "нужны права администратора для проверки записи NTFS");
        Put(@"tree\held", "x");
        if (extra == "folders") Directory.CreateDirectory(At(@"tree\empty\nested"));
        if (extra == "zero") Put(@"tree\zero", "");
        var b = Q.Swallow(Of(Method.Quarantine, Aim("tree")), out _, stop: Stop);
        var root = Assert.Single(b.Items).At;
        var held = Path.Combine(root, "held");
        var callbacks = new List<(string, long)>();
        using (File.Open(held, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var first = Q.Purge(b.Id, (path, bytes) => callbacks.Add((path, bytes)), Stop);
            Assert.Equal((extra == "zero" ? 1 : 0, 0L, 1), (first.Files, first.Bytes, first.SkippedCount));
            Assert.Equal(held, Assert.Single(first.Skipped).Path);
            if (extra == "zero") Assert.Equal((Path.Combine(root, "zero"), 0L), Assert.Single(callbacks));
            else Assert.Empty(callbacks);
        }
        Assert.Equal(held, Assert.Single(Directory.GetFileSystemEntries(root)));
        Assert.Equal("x", File.ReadAllText(held));
        Assert.Equal(File.ReadAllBytes(Record(b)), File.ReadAllBytes(Record(b) + ".bak"));
        var saved = Assert.Single(Q.List());
        Assert.Equal(root, Assert.Single(saved.Items).At);
        var partial = extra != "none";
        if (restore)
        {
            var back = Q.Restore(b.Id, saved.Revision);
            Assert.Equal(1, back.Returned);
            Assert.Equal("x", File.ReadAllText(At(@"tree\held")));
            Assert.Equal((partial, partial ? 1 : 0), (saved.Partial, back.Failed.Count));
            if (partial) Assert.Contains("прервано", Assert.Single(back.Failed).Reason);
        }
        else
        {
            callbacks.Clear();
            var done = Q.Purge(b.Id, (path, bytes) => callbacks.Add((path, bytes)), Stop, saved.Revision);
            Assert.Equal((partial, 1, 1L, 0), (saved.Partial, done.Files, done.Bytes, done.SkippedCount));
            Assert.Equal((held, 1L), Assert.Single(callbacks));
        }
        Assert.False(Directory.Exists(root));
        Assert.Empty(Q.List());
        Assert.Empty(Directory.GetFiles(At(@"state\quarantine")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Repeated_partial_purge_invalidates_both_commands_before_logging(bool interrupt)
    {
        Assert.SkipUnless(Environment.IsPrivilegedProcess, "нужны права администратора для проверки записи NTFS");
        foreach (var name in new[] { "one", "two", "three" }) Put(@"tree\" + name, name);
        var b = Q.Swallow(Of(Method.Quarantine, Aim("tree")), out _, stop: Stop);
        var root = Assert.Single(b.Items).At;
        using var last = File.Open(Path.Combine(root, "three"), FileMode.Open, FileAccess.Read, FileShare.Read);
        using (File.Open(Path.Combine(root, "two"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal(1, Q.Purge(b.Id, stop: Stop).Files);
        var first = Assert.Single(Q.List());
        Assert.True(first.Partial);
        if (interrupt)
            Assert.Throws<OperationCanceledException>(() => Q.Purge(b.Id, (_, _) => throw new OperationCanceledException(Stop), Stop, first.Revision));
        else Assert.Equal(1, Q.Purge(b.Id, stop: Stop, revision: first.Revision).Files);
        last.Dispose();
        var second = Assert.Single(Q.List());
        Assert.True(second.Partial);
        Assert.Single(Directory.GetFiles(root));
        var data = File.ReadAllBytes(Record(b));
        int Starts() => File.ReadAllLines(Gargantua.Core.Home.At("log.txt")).Count(s => s.Contains(b.Id));
        var starts = Starts();
        Assert.True(starts >= 3);
        Assert.Contains("изменилась", Assert.Single(Q.Purge(b.Id, stop: Stop, revision: first.Revision).Skipped).Reason);
        Assert.Contains("изменилась", Assert.Single(Q.Restore(b.Id, first.Revision).Failed).Reason);
        Assert.Equal(starts, Starts());
        Assert.NotEqual(first.Revision, second.Revision);
        Assert.Equal(data, File.ReadAllBytes(Record(b)));
        Assert.Equal(data, File.ReadAllBytes(Record(b) + ".bak"));
        Assert.Equal(1, Q.Purge(b.Id, stop: Stop, revision: second.Revision).Files);
        Assert.Empty(Q.List());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Long_alternatives_survive_conflicts_and_replay(bool extension)
    {
        var name = extension ? "я." + new string('ю', 253) : new string('я', 235) + "\U00010400" + new string('б', 14) + ".bin";
        Put(name, "draft");
        Put("other", "x");
        var b = Q.Swallow(Of(Method.Quarantine, Aim(name), Aim("other")), out _, stop: Stop);
        File.Move(Record(b), Record(b) + ".new");
        Put(name, "keep");
        using (File.Open(b.Items[1].At, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            for (var i = 1; i <= 3; i++)
            {
                var result = Q.Restore(b.Id);
                Assert.Equal(1, result.Renamed);
                var path = result.FirstRename!;
                Assert.InRange(Path.GetFileName(path).Length, 1, 255);
                Assert.DoesNotContain('\uFFFD', path);
                Assert.Equal("draft", File.ReadAllText(path));
                if (i == 3) break;
                File.Move(path, b.Items[0].At);
                File.WriteAllText(path, "keep");
            }
        }
        Assert.Empty(Q.Restore(b.Id).Failed);
        Assert.Empty(Q.List());
        Assert.Equal(3, Directory.GetFiles(Path.GetDirectoryName(At(name))!).Count(p => File.ReadAllText(p) == "keep"));
    }

    (Batch Batch, string Folder, string[] Left) InterruptTree()
    {
        Assert.SkipUnless(Environment.IsPrivilegedProcess, "нужны права администратора для проверки записи NTFS");
        foreach (var name in new[] { "one", "two", "three" }) Put(@"tree\sub\" + name, name);
        var b = Q.Swallow(Of(Method.Quarantine, Aim("tree")), out _, stop: Stop);
        Assert.Throws<OperationCanceledException>(() =>
            Q.Purge(b.Id, (_, _) => throw new OperationCanceledException(Stop), Stop));
        var saved = Assert.Single(Q.List());
        Assert.True(saved.Partial);
        var folder = Path.Combine(Assert.Single(saved.Items).At, "sub");
        var left = Directory.GetFiles(folder);
        Assert.Equal(2, left.Length);
        return (saved, folder, left);
    }

    void AssertRetained(Batch b)
    {
        Assert.True(File.Exists(Record(b)));
        Assert.True(File.Exists(Record(b) + ".bak"));
        var saved = Assert.Single(Q.List());
        Assert.Equal(b.Id, saved.Id);
        Assert.True(saved.Partial);
        Assert.Single(saved.Items);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_moved_descendant_prevents_writing_off_an_interrupted_tree(bool removeRoot, bool restore)
    {
        var (b, folder, left) = InterruptTree();
        var item = b.Items[0];
        var name = Path.GetFileName(left[0]);
        var original = item.Snapshot![@"sub\" + name];
        File.Move(left[0], At("kept"));
        if (removeRoot)
        {
            File.Delete(left[1]);
            Directory.Delete(folder);
            Directory.Delete(item.At);
        }

        if (restore)
        {
            var back = Q.Restore(b.Id);
            Assert.Equal(0, back.Returned);
            Assert.Contains(back.Failed, s => s.Path == item.From);
        }
        else
        {
            var done = Q.Purge(b.Id, stop: Stop);
            Assert.Equal(0, done.Files);
            Assert.Single(done.Skipped);
        }
        AssertRetained(b);
        Assert.Equal(name, File.ReadAllText(At("kept")));
        var kept = FileTree.Inspect(At("kept"), Stop)[""];
        Assert.Equal((original.Volume, original.Id), (kept.Volume, kept.Id));
        if (removeRoot)
        {
            File.Delete(At("kept"));
            Assert.Empty(Q.Purge(b.Id, stop: Stop).Skipped);
        }
        else
        {
            Assert.Equal(Path.GetFileName(left[1]), File.ReadAllText(left[1]));
            var back = Q.Restore(b.Id);
            Assert.Equal(1, back.Returned);
            Assert.Contains("прервано", Assert.Single(back.Failed).Reason);
            Assert.Equal(Path.GetFileName(left[1]), File.ReadAllText(At(@"tree\sub\" + Path.GetFileName(left[1]))));
            Assert.Equal(name, File.ReadAllText(At("kept")));
        }
        Assert.Empty(Q.List());
        Assert.Empty(Directory.GetFiles(At(@"state\quarantine")));
    }

    [Fact]
    public void AFreed_record_at_the_requested_number_confirms_absence()
    {
        var path = At("freed.bin");
        File.WriteAllText(path, "x");
        uint serial;
        ulong reference;
        using (var h = Gargantua.Core.Devour.FileTree.Open(path))
        {
            var was = Gargantua.Core.Devour.FileTree.Read(h, out _);
            serial = was.Volume;
            reference = was.Id;
        }
        File.Delete(path);
        // NTFS освобождает запись после удаления и закрытия последнего хендла. Пока запись на
        // исходном номере свободна, отсутствие подтверждается; старый код отвечал «не подтверждено».
        var deadline = Environment.TickCount + 15_000;
        while (!Gargantua.Core.Volume.MftReader.ConfirmedAbsent(path[0], serial, reference) &&
               Environment.TickCount < deadline) Thread.Sleep(50);
        Assert.True(Gargantua.Core.Volume.MftReader.ConfirmedAbsent(path[0], serial, reference));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Confirmed_losses_allow_finishing_an_interrupted_tree(bool removeRoot, bool restore)
    {
        var (b, folder, left) = InterruptTree();
        if (removeRoot)
        {
            foreach (var file in left) File.Delete(file);
            Directory.Delete(folder);
            Directory.Delete(b.Items[0].At);
        }
        if (restore)
        {
            var back = Q.Restore(b.Id);
            Assert.Equal(0, back.Returned);
            Assert.Contains("прервано", Assert.Single(back.Failed).Reason);
        }
        else
        {
            var done = Q.Purge(b.Id, stop: Stop);
            Assert.Equal(removeRoot ? 0 : 2, done.Files);
            Assert.Empty(done.Skipped);
        }
        Assert.False(Directory.Exists(b.Items[0].At));
        Assert.Empty(Q.List());
        Assert.Empty(Directory.GetFiles(At(@"state\quarantine")));
    }

    [Fact]
    public void A_missing_nested_folder_must_itself_be_gone_before_retry()
    {
        var (b, folder, left) = InterruptTree();
        foreach (var file in left) File.Delete(file);
        Directory.Move(folder, At("kept"));
        Assert.Single(Q.Purge(b.Id, stop: Stop).Skipped);
        AssertRetained(b);
        Assert.True(Directory.Exists(b.Items[0].At));
        Directory.Delete(At("kept"));
        Assert.Empty(Q.Purge(b.Id, stop: Stop).Skipped);
        Assert.False(Directory.Exists(b.Items[0].At));
        Assert.Empty(Q.List());
    }

    [Theory]
    [InlineData("moved", true)]
    [InlineData("moved", false)]
    [InlineData("offline", true)]
    [InlineData("offline", false)]
    [InlineData("volume", true)]
    [InlineData("volume", false)]
    public void A_missing_path_is_not_proof_of_completed_purge(string reason, bool restore)
    {
        var b = Store();
        var item = b.Items[0];
        if (reason == "moved") File.Move(item.At, At("kept"));
        if (reason == "offline") Directory.Move(At("vault"), At("offline"));
        if (reason == "volume")
        {
            File.Delete(item.At);
            var stamp = item.Snapshot![""];
            item.Snapshot[""] = stamp with { Volume = stamp.Volume ^ 1 };
        }
        var text = JsonSerializer.Serialize(b with { Partial = true });
        foreach (var path in new[] { Record(b), Record(b) + ".bak" }) File.WriteAllText(path, text);
        if (restore) Assert.Equal(0, Q.Restore(b.Id).Returned);
        else Assert.NotEmpty(Q.Purge(b.Id, stop: Stop).Skipped);
        Assert.Equal(b.Id, Assert.Single(Q.List()).Id);
        Assert.Equal(2, Directory.GetFiles(At(@"state\quarantine")).Length);
        if (reason == "moved") Assert.Equal("draft", File.ReadAllText(At("kept")));
        if (reason == "offline")
        {
            Directory.Move(At("offline"), At("vault"));
            Assert.Equal("draft", File.ReadAllText(item.At));
        }
    }

    [Theory]
    [InlineData(".new")]
    [InlineData(".bak.new")]
    public void The_only_temporary_copy_allows_return_but_never_purge(string suffix)
    {
        var b = Store();
        var file = Record(b);
        File.Delete(file + ".bak");
        File.Move(file, file + suffix);
        var bytes = File.ReadAllBytes(file + suffix);
        var incomplete = false;
        var shown = Q.List(() => incomplete = true);
        Assert.True(incomplete);
        Assert.Equal(b.Id, Assert.Single(shown).Id);
        Assert.Throws<InvalidOperationException>(() => Q.Reserved());
        Assert.NotEmpty(Q.Purge(b.Id, stop: Stop).Skipped);
        Assert.Equal(bytes, File.ReadAllBytes(file + suffix));
        Assert.Empty(Q.Restore(b.Id).Failed);
        Assert.Equal("draft", File.ReadAllText(At("draft.bin")));
        Assert.Empty(Directory.GetFiles(At(@"state\quarantine")));
    }

    [Theory]
    [InlineData("lost")]
    [InlineData("broken")]
    [InlineData("locked")]
    [InlineData("temporary")]
    [InlineData("conflict")]
    public void A_doubtful_second_record_cannot_authorize_deletion(string error)
    {
        var b = Store();
        var file = Record(b);
        var backup = file + ".bak";
        switch (error)
        {
            case "lost": File.Delete(backup); break;
            case "broken": File.WriteAllText(backup, "{"); break;
            case "temporary": File.WriteAllText(backup + ".new", "{"); break;
            case "conflict": File.WriteAllText(backup, JsonSerializer.Serialize(b with { Partial = true })); break;
        }
        using (error == "locked" ? File.Open(backup, FileMode.Open, FileAccess.Read, FileShare.None) : null)
        {
            var before = File.ReadAllBytes(file);
            Assert.NotEmpty(Q.Purge(b.Id, stop: Stop).Skipped);
            Assert.Equal("draft", File.ReadAllText(Assert.Single(b.Items).At));
            Assert.Equal(before, File.ReadAllBytes(file));
            var incomplete = false;
            Assert.Equal(b.Id, Assert.Single(Q.List(() => incomplete = true)).Id);
            Assert.True(incomplete);
            Assert.Throws<InvalidOperationException>(() => Q.Reserved());
        }
        Assert.Equal(1, Q.Restore(b.Id).Returned);
        Assert.Equal("draft", File.ReadAllText(At("draft.bin")));
    }

    [Fact]
    public void A_separate_damaged_batch_blocks_purge_but_not_return()
    {
        var a = Store("a.bin");
        var b = Store("b.bin");
        File.WriteAllText(Record(b), "{");
        File.WriteAllText(Record(b) + ".bak", "{");
        Assert.NotEmpty(Q.Purge(a.Id, stop: Stop).Skipped);
        Assert.Empty(Q.Restore(a.Id).Failed);
        Assert.Equal("draft", File.ReadAllText(At("a.bin")));
        Assert.Equal("draft", File.ReadAllText(Assert.Single(b.Items).At));
    }

    [Theory]
    [InlineData("")]
    [InlineData(".bak")]
    [InlineData(".new")]
    [InlineData(".bak.new")]
    public void Purge_does_not_discard_a_record_changed_during_the_operation(string suffix)
    {
        var b = Store();
        var path = Record(b) + suffix;
        var result = Q.Purge(b.Id, (_, _) => File.WriteAllText(path, "другая опись"), Stop);
        Assert.Equal(1, result.Files);
        Assert.NotEmpty(result.Skipped);
        Assert.Equal("другая опись", File.ReadAllText(path));
        var incomplete = false;
        Q.List(() => incomplete = true);
        Assert.True(incomplete);
    }

    [Theory]
    [InlineData(FileShare.None)]
    [InlineData(FileShare.Read)]
    public void Locked_backup_does_not_turn_a_return_into_an_unreported_move(FileShare share)
    {
        var b = Store();
        using (File.Open(Record(b) + ".bak", FileMode.Open, FileAccess.Read, share))
        {
            var result = Q.Restore(b.Id);
            Assert.NotEmpty(result.Failed);
            Assert.Equal(0, result.Returned);
            Assert.Equal("draft", File.ReadAllText(b.Items[0].At));
        }
        Assert.Empty(Q.Restore(b.Id).Failed);
        Assert.Equal("draft", File.ReadAllText(At("draft.bin")));
    }

    [Fact]
    public void Completed_transfer_reports_the_final_version_instead_of_the_move_plan()
    {
        var b = Store();
        Assert.NotEmpty(b.Revision);
        Assert.Empty(Q.Restore(b.Id, b.Revision).Failed);
        Assert.Equal("draft", File.ReadAllText(At("draft.bin")));
    }

    [Fact]
    public void A_readable_but_locked_backup_cannot_commit_half_a_purge()
    {
        var b = Store();
        var record = Record(b);
        var before = File.ReadAllBytes(record);
        using (File.Open(record + ".bak", FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.NotEmpty(Q.Purge(b.Id, stop: Stop).Skipped);
        Assert.Equal(before, File.ReadAllBytes(record));
        Assert.Equal(2, Directory.GetFiles(At(@"state\quarantine")).Length);
        Assert.Equal("draft", File.ReadAllText(b.Items[0].At));
        Assert.Empty(Q.Restore(b.Id).Failed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Partial_return_preserves_the_only_temporary_record_for_the_retry(bool occupied)
    {
        Put("one", "first");
        Put("two", "second");
        var b = Q.Swallow(Of(Method.Quarantine, Aim("one"), Aim("two")), out _, stop: Stop);
        var file = Record(b);
        File.Delete(file + ".bak");
        File.Move(file, file + ".new");
        var copy = File.ReadAllText(file + ".new");
        if (occupied) Put("one", "new");
        using (File.Open(b.Items[1].At, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = Q.Restore(b.Id);
            Assert.Equal(1, result.Returned);
            Assert.NotEmpty(result.Failed);
            Assert.Equal("first", File.ReadAllText(result.FirstRename ?? At("one")));
            if (occupied) Assert.Equal("new", File.ReadAllText(At("one")));
            Assert.Contains(Directory.GetFiles(At(@"state\quarantine")), path => File.ReadAllText(path) == copy);
        }
        Assert.Empty(Q.Restore(b.Id).Failed);
        Assert.Equal("second", File.ReadAllText(At("two")));
        Assert.Empty(Q.List());
    }

    [Fact]
    public void An_interrupted_return_scans_each_source_directory_only_once()
    {
        var q = new Quarantine(At("state"), Scanned, At("vault"));
        const int count = 60;
        string Source(int i) => i <= count / 2 ? $@"src\f{i}.bin" : $@"other\f{i}.bin";
        for (var i = 1; i <= count; i++) Put(Source(i), $"old{i}");
        var batch = q.Swallow(Of(Method.Quarantine, [.. Enumerable.Range(1, count).Select(i => Aim(Source(i)))]), out _, stop: Stop);
        // Прерванный возврат: файлы уже лежат под соседними именами, исходные заняты, карантин стёрт.
        for (var i = 1; i <= count; i++)
        {
            Put(Source(i), $"new{i}");
            var name = Source(i).Replace('\\', Path.DirectorySeparatorChar);
            File.Move(batch.Items[i - 1].At, Path.Combine(Path.GetDirectoryName(At(name))!, $"f{i} (из карантина){Path.GetExtension(name)}"));
        }
        Directory.Delete(At("vault"), true);
        var result = q.Restore(batch.Id);
        Assert.Equal(0, result.Returned);
        Assert.Empty(result.Failed);
        Assert.Empty(q.List());
        Assert.Equal(2, q.SourceScans);
    }

    [Fact]
    public void Another_return_with_the_same_name_but_a_different_id_does_not_hide_a_missing_file()
    {
        var b = Store();
        File.Move(b.Items[0].At, At("unrelated"));
        Put("draft.bin", "new");
        Put("draft (из карантина).bin", "draft");
        Assert.NotEmpty(Q.Restore(b.Id).Failed);
        Assert.Single(Q.List());
    }

    [Fact]
    public void A_conflicting_destination_is_not_used_for_restoration()
    {
        var b = Store();
        var item = Assert.Single(b.Items);
        var other = b with { Items = [item with { From = At("other.bin") }] };
        File.WriteAllText(Record(b), JsonSerializer.Serialize(other));
        Assert.NotEmpty(Q.Restore(b.Id).Failed);
        Assert.False(File.Exists(At("other.bin")));
        Assert.Equal("draft", File.ReadAllText(item.At));
        Assert.Equal(2, Directory.GetFiles(At(@"state\quarantine")).Length);
    }

    [Fact]
    public void A_truncated_list_does_not_leave_an_orphan_when_restoring()
    {
        Put("one", "first");
        Put("two", "second");
        var b = Q.Swallow(Of(Method.Quarantine, Aim("one"), Aim("two")), out _, stop: Stop);
        var shortList = b with { Items = [b.Items[0]], Files = 1, Bytes = 5 };
        File.WriteAllText(Record(b), JsonSerializer.Serialize(shortList));
        Assert.NotEmpty(Q.Purge(b.Id, stop: Stop).Skipped);
        Assert.Equal(2, Q.Restore(b.Id).Returned);
        Assert.Equal("first", File.ReadAllText(At("one")));
        Assert.Equal("second", File.ReadAllText(At("two")));
    }

    [Theory]
    [InlineData("twin")]
    [InlineData("duplicate")]
    [InlineData("missing")]
    [InlineData("null")]
    [InlineData("negative")]
    [InlineData("address")]
    [InlineData("stamp")]
    [InlineData("paths")]
    [InlineData("number")]
    [InlineData("flags")]
    public void Invalid_fields_cannot_bypass_last_copy_protection(string error)
    {
        Put("copy.bin", "story");
        var original = Put("work.bin", "story");
        var b = Q.Swallow(Of(Method.Quarantine, Aim("copy.bin", "work.bin")) with { Kind = "duplicate" }, out _, stop: Stop);
        var item = Assert.Single(b.Items);
        File.Delete(original);
        string Change(Held changed) => JsonSerializer.Serialize(b with { Items = [changed] });
        var text = JsonSerializer.Serialize(b);
        var broken = error switch
        {
            "twin" => Change(item with { Twin = null }),
            "duplicate" => text.Replace("\"Unpacked\":", "\"Twin\":null,\"Unpacked\":"),
            "missing" => text.Replace("\"IsDir\":false,", ""),
            "null" => JsonSerializer.Serialize(b with { Title = null! }),
            "negative" => Change(item with { Bytes = -5 }),
            "address" => JsonSerializer.Serialize(b with { Items = [item, item], Files = 2, Bytes = 10 }),
            "stamp" => Change(item with { Snapshot = null }),
            "paths" => Change(item with { Unpacked = [null!] }),
            "number" => JsonSerializer.Serialize(b with { Files = 0 }),
            _ => JsonSerializer.Serialize(b with { Partial = true, Pending = true }),
        };
        Assert.NotEqual(text, broken);
        File.WriteAllText(Record(b), broken);
        File.WriteAllText(Record(b) + ".bak", broken);
        var incomplete = false;
        var list = Q.List(() => incomplete = true);
        Assert.DoesNotContain(list, x => x.Id == b.Id);
        Assert.True(incomplete);
        Assert.Throws<InvalidOperationException>(() => Q.Reserved());
        Assert.NotEmpty(Q.Purge(b.Id, stop: Stop).Skipped);
        Assert.Equal("story", File.ReadAllText(item.At));
        Assert.Equal(broken, File.ReadAllText(Record(b)));
    }

    [Fact]
    public void Missing_twin_metadata_in_the_main_record_cannot_destroy_the_last_copy()
    {
        var original = Put("main.txt", "story");
        Put("copy.txt", "story");
        var b = Q.Swallow(Of(Method.Quarantine, Aim("copy.txt", "main.txt")) with { Kind = "duplicate" }, out _, stop: Stop);
        var item = Assert.Single(b.Items);
        File.WriteAllText(Record(b), JsonSerializer.Serialize(b with { Items = [item with { Twin = null }] }));
        File.Delete(original);
        Assert.NotEmpty(Q.Purge(b.Id, stop: Stop).Skipped);
        Assert.Equal("story", File.ReadAllText(item.At));
        Assert.Empty(Q.Restore(b.Id).Failed);
        Assert.Equal("story", File.ReadAllText(At("copy.txt")));
    }

    [Fact]
    public void Old_single_record_with_a_named_vault_entry_is_restore_only()
    {
        const string id = "20251102-120000-abcdef-1234";
        var saved = Put($@"vault\{id}\000\000-project.txt", "project");
        var old = new
        {
            Id = id, Title = "Копия", Kind = "mirror", At = Scanned, Expires = Scanned.AddDays(7), Bytes = 7L, Files = 1,
            Items = new[] { new { From = At("project.txt"), At = saved, IsDir = false, Bytes = 7L, Files = 1 } },
        };
        var text = JsonSerializer.Serialize(old);
        var file = Put($@"state\quarantine\{id}.json", text);
        Assert.Equal(id, Assert.Single(Q.List()).Id);
        Assert.NotEmpty(Q.Purge(id, stop: Stop).Skipped);
        Assert.Equal(text, File.ReadAllText(file));
        Assert.Empty(Q.Restore(id).Failed);
        Assert.Equal("project", File.ReadAllText(At("project.txt")));
    }
}
