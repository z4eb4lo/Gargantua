#pragma warning disable xUnit1051
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using Gargantua.Core.Devour;
using Gargantua.Core.Junk;
using Gargantua.Core.Junk.Detectors;
using Gargantua.Core.Platform;
using Gargantua.Core.Volume;
using Gargantua.Tests.Devour;
using Gargantua.Tests.Junk;
using static Gargantua.Tests.Junk.FindingAsserts;

namespace Gargantua.Tests;

/// Сценарии приёмки на собственных временных файлах: изменения между просмотром и подтверждением.
public class ReviewDisk : OnDisk
{
    Quarantine Q => new(At("state"), Scanned, At("vault"));
    string[] Outside(string name) => [.. Directory.GetFiles(Root, name, SearchOption.AllDirectories).Where(p => !p.StartsWith(At("vault"), StringComparison.OrdinalIgnoreCase))];
    static void Link(string kind, string link, string target)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink {kind} \"{link}\" \"{target}\"") { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    [Fact]
    public void R01_default_selection_never_removes_both_copies()
    {
        foreach (var n in new[] { "wall.png", "floor.png" })
        {
            Put($@"art\textures\{n}", "original " + n);
            Put($@"game\build\textures\{n}", "original " + n);
        }
        Put(@"game\CMakeLists.txt"); Put(@"game\main.cpp"); Put(@"game\build\CMakeCache.txt");
        Scene Make() => new Scene()
            .File(At(@"art\textures\wall.png"), 300 * MB, days: 90).File(At(@"art\textures\floor.png"), 200 * MB, days: 91)
            .File(At(@"game\CMakeLists.txt"), 100, days: 40).File(At(@"game\main.cpp"), 100, days: 40)
            .File(At(@"game\build\CMakeCache.txt"), 100, days: 40)
            .File(At(@"game\build\textures\wall.png"), 300 * MB, days: 90).File(At(@"game\build\textures\floor.png"), 200 * MB, days: 91);
        var clean = ScanEngine.Untangle(Make().Run(new MirrorTrees()).Concat(Make().Run(new BuildLeftovers())));
        var log = string.Join("\n", clean.Select(f => $"  {f.Kind} {f.Tier}/{f.Method} selected={f.Selected}: {string.Join(", ", f.Targets.Select(t => t.Path[Root.Length..] + (t.Twin is null ? "" : " (twin " + t.Twin[Root.Length..] + ")")))} | after: {f.After}"));

        var report = new DevourEngine(Q, Scanned).Run([.. clean.Where(f => f.Selected)], null, Stop);
        var left = Outside("wall.png");
        foreach (var b in Q.List()) Q.Purge(b.Id, stop: Stop);

        Assert.True(left.Length > 0, $"no live copy of wall.png is left right after devour; after evaporation total copies on disk = {Directory.GetFiles(Root, "wall.png", SearchOption.AllDirectories).Length}\n{log}\n  skipped={report.Outcomes.Sum(o => o.SkippedCount)}");
    }

    [Fact]
    public void R02_folder_changed_after_the_scan_is_not_swallowed()
    {
        Put(@"ml\venv\pyvenv.cfg"); Put(@"ml\venv\Lib\a.py");
        var target = Aim(@"ml\venv");
        Put(@"ml\venv\notebooks\new-work.ipynb", "written after the scan", DateTime.UtcNow);

        Q.Swallow(Of(Method.Quarantine, target), out var t, stop: Stop);

        Assert.True(File.Exists(At(@"ml\venv\notebooks\new-work.ipynb")), $"file written after the scan went to quarantine, skipped={t.SkippedCount}");
    }

    [Fact]
    public void R03_old_file_moved_into_a_condemned_folder_after_the_scan_survives()
    {
        Put(@"photos\2019.jpg", "family photo", new DateTime(2019, 5, 1, 0, 0, 0, DateTimeKind.Utc));
        Put(@"junk\a.tmp");
        var target = Aim("junk"); // the scan saw only a.tmp
        File.Move(At(@"photos\2019.jpg"), At(@"junk\2019.jpg")); // cut and paste on the same volume keeps both dates

        var r = new Remover(Scanned).Delete(target);

        Assert.True(File.Exists(At(@"junk\2019.jpg")), $"never scanned file was deleted for good: files={r.Files}, skipped={r.SkippedCount}");
    }

    [Fact]
    public void R04_project_that_came_back_to_life_is_not_half_deleted()
    {
        for (var i = 0; i < 5; i++) Put($@"web\node_modules\old{i}\index.js");
        var target = Aim(@"web\node_modules");
        Put(@"web\node_modules\fresh\index.js", "npm install after the scan", DateTime.UtcNow);

        new Remover(Scanned).Delete(target);

        Assert.Equal(6, Directory.GetFiles(At(@"web\node_modules"), "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public void R05_interrupted_purge_is_not_offered_as_intact()
    {
        for (var i = 0; i < 200; i++) Put($@"venv\p{i % 5}\f{i}.py");
        var batch = Q.Swallow(Of(Method.Quarantine, Aim("venv")), out _, stop: Stop);
        using var cancel = new CancellationTokenSource();
        var n = 0;
        try { Q.Purge(batch.Id, (_, _) => { if (Interlocked.Increment(ref n) == 100) cancel.Cancel(); }, cancel.Token); } catch (OperationCanceledException) { }
        var shown = Q.List();
        var back = shown.Count == 0 ? null : Q.Restore(batch.Id);

        Assert.NotNull(back);
        Assert.NotEmpty(back.Failed);
        Assert.NotEmpty(Directory.GetFiles(At("venv"), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void R06_restore_while_purge_runs_reports_the_conflict()
    {
        for (var i = 0; i < 100; i++) Put($"d{i:000}.bin");
        var batch = Q.Swallow(Of(Method.Quarantine, [.. Enumerable.Range(0, 100).Select(i => Aim($"d{i:000}.bin"))]), out _, stop: Stop);
        Comeback? back = null;
        var n = 0;
        // Моделируем повторный запрос из обработчика прогресса через другой экземпляр.
        var purge = "finished";
        try { Q.Purge(batch.Id, (_, _) => { if (++n == 50) back = Q.Restore(batch.Id); }); } catch (Exception e) { purge = e.GetType().Name; }

        Assert.True(back!.Failed.Count > 0, $"purge {purge}; restore said returned={back.Returned}, failed={back.Failed.Count}; really back={Outside("d*.bin").Length} of 100, batches={Q.List().Count}");
    }

    [Fact]
    public void R07_restore_with_the_drive_offline_keeps_the_record()
    {
        Put("only-copy.docx", "text");
        var batch = Q.Swallow(Of(Method.Quarantine, Aim("only-copy.docx")), out _, stop: Stop);
        Directory.Move(At("vault"), At("offline"));
        var back = Q.Restore(batch.Id);
        Directory.Move(At("offline"), At("vault"));

        Assert.True(Q.List().Count == 1, $"record is gone: returned={back.Returned}, failed={back.Failed.Count}; the file still lies in the vault: {Directory.GetFiles(At("vault"), "*", SearchOption.AllDirectories).Length}");
    }

    [Fact]
    public void R08_purge_with_the_drive_offline_keeps_the_record()
    {
        Put("big.zip", "text");
        var b = Q.Swallow(Of(Method.Quarantine, Aim("big.zip")), out _, stop: Stop);
        Directory.Move(At("vault"), At("offline"));
        Assert.NotEmpty(Q.Purge(b.Id, stop: Stop).Skipped);
        Directory.Move(At("offline"), At("vault"));

        Assert.Single(Q.List());
        Assert.Empty(Q.Restore(b.Id).Failed);
        Assert.Equal("text", File.ReadAllText(At("big.zip")));
    }

    [Fact]
    public void R09_name_with_emoji_comes_back()
    {
        var name = "A😀" + new string('x', 55) + ".mp4"; // the 60-character tail starts in the middle of the emoji
        Put(name, "video");
        var batch = Q.Swallow(Of(Method.Quarantine, Aim(name)), out var t, stop: Stop);
        var back = Q.Restore(batch.Id);

        Assert.True(File.Exists(At(name)), $"swallowed={t.Files}, returned={back.Returned}, failed={back.Failed.Count}, records left={Q.List().Count}, orphans in vault={Directory.GetFiles(At("vault"), "*", SearchOption.AllDirectories).Length}");
    }

    [Fact]
    public void R10_archive_is_kept_when_its_unpacked_folder_is_gone()
    {
        Put(@"pack\album.zip", "archive");
        Put(@"pack\album\1.wav", "music");
        var f = Assert.Single(new Scene()
            .Zip(At(@"pack\album.zip"), 400 * MB, 30, new("1.wav", 300 * MB), new("2.wav", 200 * MB))
            .File(At(@"pack\album\1.wav"), 300 * MB, days: 400, bornDays: 29).File(At(@"pack\album\2.wav"), 200 * MB, days: 400, bornDays: 29)
            .Run(new UnpackedArchives()));
        Directory.Delete(At(@"pack\album"), true); // the owner cleaned the folder, relying on the archive
        var real = new FileInfo(At(@"pack\album.zip"));
        var target = f.Targets[0] with { Size = real.Length, Modified = UnixTime.FromDate(real.LastWriteTimeUtc) };

        Q.Swallow(f with { Targets = [target] }, out var t, stop: Stop);

        Assert.True(File.Exists(real.FullName), $"last copy swallowed, selected by default={f.Selected}, twin={target.Twin ?? "none"}, skipped={t.SkippedCount}");
    }

    [Fact]
    public void R11_stale_copy_edited_after_the_scan_is_noticed_even_in_a_big_folder()
    {
        for (var i = 0; i < 300; i++) { Put($@"live\p\f{i:000}.txt", "same"); Put($@"old\p\f{i:000}.txt", "same"); }
        var target = Aim(@"old\p", @"live\p");
        Put(@"old\p\f005.txt", "MINE", DateTime.UtcNow); // same length, written after the scan

        Q.Swallow(Of(Method.Quarantine, target), out var t, stop: Stop);

        Assert.True(File.Exists(At(@"old\p\f005.txt")), $"unique edit swallowed, skipped={t.SkippedCount}");
    }

    [Fact]
    public void R12_attributes_of_a_surviving_hard_link_are_not_touched()
    {
        var keep = Put(@"store\a.js");
        Directory.CreateDirectory(At("junk"));
        Link("/H", At(@"junk\a.js"), keep);
        File.SetAttributes(At(@"junk\a.js"), FileAttributes.ReadOnly | FileAttributes.Hidden);

        var r = new Remover(Scanned).Delete(Aim("junk"));

        Assert.True((File.GetAttributes(keep) & (FileAttributes.ReadOnly | FileAttributes.Hidden)) == (FileAttributes.ReadOnly | FileAttributes.Hidden),
            $"survivor now has {File.GetAttributes(keep)}; link gone={!File.Exists(At(@"junk\a.js"))}, tally bytes={r.Bytes} although the data is still on disk");
    }

    [Fact]
    public void R13_replaced_file_of_the_same_size_is_not_swallowed()
    {
        Put("setup.zip", "AAAA");
        var target = Aim("setup.zip");
        Put("setup.zip", "BBBB", DateTime.UtcNow.AddDays(-400)); // another file put here after the scan, old date kept

        Q.Swallow(Of(Method.Quarantine, target), out _, stop: Stop);

        Assert.True(File.Exists(At("setup.zip")), "different file swallowed");
    }

    [Fact]
    public void R14_purge_of_a_tree_with_a_junction_leaves_the_target()
    {
        var precious = Put(@"precious\a.txt", "mine");
        Put(@"env\x.py");
        Link("/J", At(@"env\link"), At("precious"));
        var batch = Q.Swallow(Of(Method.Quarantine, Aim("env")), out _, stop: Stop);
        Q.Purge(batch.Id, stop: Stop);

        Assert.Equal("mine", File.ReadAllText(precious));
        Assert.Empty(Q.List());
    }

    [Fact]
    public async Task R15_shortcut_targets_are_readable_from_a_pool_thread()
    {
        var lnk = At("x.lnk");
        ShellLink.Create(lnk, @"C:\Windows\explorer.exe");
        Assert.Equal(@"C:\Windows\explorer.exe", await Task.Run(() => ShellLink.Target(lnk), Stop), ignoreCase: true);
    }

    [Fact]
    public void R16_documents_rescued_from_windows_old_are_not_taken_together_with_it()
    {
        var scene = new Scene()
            .File(@"C:\Windows.old\Users\me\Documents\diploma\a.psd", 300 * MB, days: 200, bornDays: 30).File(@"C:\Windows.old\Users\me\Documents\diploma\b.psd", 200 * MB, days: 201, bornDays: 30)
            .File(@"C:\Windows.old\Users\me\Documents\notes.txt", 10, days: 60, bornDays: 30).File(@"C:\Windows.old\Windows\a.dll", 9 * GB, days: 300, bornDays: 30)
            .File(@"C:\work\diploma\a.psd", 300 * MB, days: 200, bornDays: 25).File(@"C:\work\diploma\b.psd", 200 * MB, days: 201, bornDays: 25);
        var clean = ScanEngine.Untangle(scene.Run(new MirrorTrees()).Concat(scene.Run(new UpdateLeftovers()))).Where(f => f.Selected).ToArray();
        var gone = clean.SelectMany(f => f.Targets).Select(t => t.Path).ToArray();
        bool Taken(string path) => gone.Any(g => ScanContext.IsUnder(path, g));

        Assert.False(Taken(@"C:\work\diploma\a.psd") && Taken(@"C:\Windows.old\Users\me\Documents\diploma\a.psd"),
            "both copies preselected:\n" + string.Join("\n", clean.Select(f => $"  {f.Kind} {f.Tier}/{f.Method}: {string.Join("; ", f.Targets.Select(t => t.Path + (t.Twin is null ? "" : " (twin " + t.Twin + ")")))}")));
    }

    [Fact]
    public void R17_twin_of_a_quarantined_copy_is_protected_in_later_scans()
    {
        Put(@"art\t\wall.png", "original"); Put(@"game\build\t\wall.png", "original"); Put(@"game\build\CMakeCache.txt");
        // Сначала человек оставил копию в сборке, затем следующий скан видит только сборку.
        new DevourEngine(Q, Scanned).Run([Of(Method.Quarantine, Aim(@"art\t", @"game\build\t"))], null, Stop);
        new DevourEngine(Q, Scanned).Run([Of(Method.Delete, Aim(@"game\build")) with { Anchor = "2" }], null, Stop);
        Assert.True(File.Exists(At(@"game\build\t\wall.png")));
        var held = Assert.Single(Q.List());
        Assert.Empty(Q.Purge(held.Id, stop: Stop).Skipped);

        Assert.True(Directory.GetFiles(Root, "wall.png", SearchOption.AllDirectories).Length > 0, "zero copies left on the disk");
    }

    [Fact]
    public void R18_clock_jump_does_not_empty_the_quarantine()
    {
        Put("a.bin", "x");
        var b = Q.Swallow(Of(Method.Quarantine, Aim("a.bin")), out _, stop: Stop);
        var old = b with { At = b.At.AddYears(-1), Expires = b.Expires.AddYears(-1) };
        File.WriteAllBytes(At($@"state\quarantine\{b.Id}.json"), System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(old));
        Assert.Equal(old.At, Assert.Single(Q.List()).At);
        Assert.Empty(Q.Restore(b.Id).Failed);
        Assert.Equal("x", File.ReadAllText(At("a.bin")));
    }

    [Fact]
    public void R19_junction_swapped_in_during_the_delete_does_not_lead_outside()
    {
        var precious = Put(@"precious\2.txt", "mine");
        Put(@"junk\x\y\a\1.txt"); Put(@"junk\x\y\b\2.txt");
        var swapped = false;
        void Swap(string path, long _)
        {
            if (swapped || !path.EndsWith("1.txt")) return;
            swapped = true;
            Directory.Delete(At(@"junk\x\y\b"), true);
            Link("/J", At(@"junk\x\y\b"), At("precious"));
        }

        var r = new Remover(Scanned, Swap).Delete(Aim("junk"));

        Assert.True(File.Exists(precious), $"the remover walked through the junction: swapped={swapped}, files={r.Files}, skipped={r.SkippedCount}");
    }

    [Fact]
    public void R20_twin_replaced_by_a_junction_to_the_extra_copy_is_not_a_twin()
    {
        Put(@"old\model\w.bin", "weights"); Put(@"new\model\w.bin", "weights");
        var target = Aim(@"old\model", @"new\model");
        Directory.Delete(At(@"new\model"), true);
        Link("/J", At(@"new\model"), At(@"old\model")); // the owner saved space by hand between the scan and the devour

        Q.Swallow(Of(Method.Quarantine, target), out var t, stop: Stop);

        Assert.True(File.Exists(At(@"old\model\w.bin")), $"the only copy was compared with itself and swallowed, skipped={t.SkippedCount}, readable through the junction={File.Exists(At(@"new\model\w.bin"))}");
    }

    [Fact]
    public void R21_quarantine_survives_a_record_torn_by_a_power_loss()
    {
        Put("only-copy.docx", "text");
        var batch = Q.Swallow(Of(Method.Quarantine, Aim("only-copy.docx")), out _, stop: Stop);
        var record = Assert.Single(Directory.GetFiles(At(@"state\quarantine"), "*.json"));
        File.WriteAllBytes(record, new byte[new FileInfo(record).Length]); // what an unflushed file looks like after a power cut: right length, zeros inside
        var shown = Q.List().Count;
        Assert.Empty(Q.Restore(batch.Id).Failed);
        Assert.Equal("text", File.ReadAllText(At("only-copy.docx")));

        Assert.True(shown == 1, $"batches shown={shown}, files left in the vault without a known origin={Directory.GetFiles(At("vault"), "*", SearchOption.AllDirectories).Length}");
    }

    [Fact]
    public void R22_a_batch_id_from_the_record_cannot_leave_the_vault()
    {
        Put(@"precious\a.txt", "mine");
        Directory.CreateDirectory(At("vault")); Directory.CreateDirectory(At(@"state\quarantine"));
        File.WriteAllText(At(@"state\quarantine\x.json"), System.Text.Json.JsonSerializer.Serialize(new Batch(@"..\precious", "k", "t", DateTime.UtcNow.AddDays(-9), DateTime.UtcNow.AddDays(-2), 1, 1, [new(At("a"), At("b"), false, 1, 1)])));
        Assert.NotEmpty(Q.Purge(@"..\precious", stop: Stop).Skipped);

        Assert.True(File.Exists(At(@"precious\a.txt")), "a damaged or forged record erased a folder outside the vault");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void R23_same_length_and_write_time_do_not_make_a_replacement_the_same_file(bool folder)
    {
        Put(@"tree\name.bin", "AAAA");
        var target = Aim(folder ? "tree" : @"tree\name.bin");
        Put("other.bin", "BBBB");
        File.Move(At("other.bin"), At(@"tree\name.bin"), true);

        var tally = new Remover(Scanned).Delete(target);

        Assert.Equal(0, tally.Files);
        Assert.NotEmpty(tally.Skipped);
        Assert.Equal("BBBB", File.ReadAllText(At(@"tree\name.bin")));
    }

    [Fact]
    public void R24_recheck_the_second_file_after_the_first_move()
    {
        Put("first.bin");
        Put("second.bin", "second");
        var finding = Of(Method.Quarantine, Aim("first.bin"), Aim("second.bin"));
        var batch = Q.Swallow(finding, out var tally, (path, _) =>
        {
            if (path == At("first.bin")) Put("second.bin", "changed");
        }, Stop);
        Assert.Single(batch.Items);
        Assert.Single(tally.Skipped);
        Assert.Equal("changed", File.ReadAllText(At("second.bin")));
    }

    [Fact]
    public void R25_do_not_purge_a_duplicate_after_the_original_has_gone()
    {
        Put("work.txt", "story");
        Put("copy.txt", "story");
        var b = Q.Swallow(Of(Method.Quarantine, Aim("copy.txt", "work.txt")), out _, stop: Stop);
        File.Delete(At("work.txt"));
        Assert.NotEmpty(Q.Purge(b.Id, stop: Stop).Skipped);
        Assert.Empty(Q.Restore(b.Id).Failed);
        Assert.Equal("story", File.ReadAllText(At("copy.txt")));
    }

    [Fact]
    public void R26_edited_file_in_a_large_live_copy_is_detected_byte_for_byte()
    {
        for (var i = 0; i < 80; i++)
        {
            Put($@"left\{i:000}.txt", "data");
            Put($@"right\{i:000}.txt", i == 51 ? "edit" : "data");
        }
        var target = Aim("left", "right");
        Assert.NotNull(TwinCheck.Refuse(target, Stop));
    }

    [Fact]
    public void R27_purge_only_owns_recorded_items()
    {
        Put("offer.tmp");
        var batch = Q.Swallow(Of(Method.Quarantine, Aim("offer.tmp")), out _, stop: Stop);
        var other = Path.Combine(Path.GetDirectoryName(batch.Items[0].At)!, "extra.bin");
        File.WriteAllText(other, "leave me");
        Q.Purge(batch.Id, stop: Stop);
        Assert.Equal("leave me", File.ReadAllText(other));
    }

    [Fact]
    public void R28_restore_does_not_follow_a_replaced_parent_folder()
    {
        Put(@"source\notes.txt");
        Directory.CreateDirectory(At("other"));
        var batch = Q.Swallow(Of(Method.Quarantine, Aim(@"source\notes.txt")), out _, stop: Stop);
        Directory.Delete(At("source"));
        Link("/J", At("source"), At("other"));
        Assert.NotEmpty(Q.Restore(batch.Id).Failed);
        Assert.False(File.Exists(At(@"other\notes.txt")));
        Assert.Single(Q.List());
    }

    [Fact]
    public void R29_multi_linked_files_are_not_reported_as_freed()
    {
        var first = Put("keep.txt", new string('x', 5000));
        Link("/H", At("linked.txt"), first);
        var tally = new Remover(Scanned).Delete(Aim("linked.txt"));
        Assert.Equal(0, tally.Bytes);
        Assert.True(File.Exists(first));
    }

    [Fact]
    public void R30_parent_junction_is_never_followed_for_a_single_file()
    {
        Put(@"out\work.bin");
        Link("/J", At("alias"), At("out"));
        var t = Aim(@"out\work.bin") with { Path = At(@"alias\work.bin") };
        new Remover(Scanned).Delete(t);
        Assert.True(File.Exists(At(@"out\work.bin")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void R31_unpacked_archive_requires_matching_content(bool same)
    {
        var archive = At("album.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        using (var data = zip.CreateEntry("1.wav").Open()) data.Write("song"u8);
        File.SetCreationTimeUtc(archive, Scanned.AddDays(-40));
        File.SetLastWriteTimeUtc(archive, Scanned.AddDays(-40));
        Put(@"album\1.wav", same ? "song" : "edit");
        var f = Assert.Single(new Scene().Zip(archive, 400 * MB, 30, new ArchiveEntry("1.wav", 400 * MB))
            .File(At(@"album\1.wav"), 400 * MB, days: 30, bornDays: 29).Run(new UnpackedArchives()));
        var actual = Aim("album.zip");
        var target = f.Targets[0] with { Size = actual.Size, Modified = actual.Modified, Snapshot = actual.Snapshot };
        var b = Q.Swallow(f with { Targets = [target] }, out _, stop: Stop);
        Assert.Equal(same, b.Items.Count == 1);
        Assert.Equal(!same, File.Exists(archive));
        if (same) Assert.Empty(Q.Restore(b.Id).Failed);
    }

    [Fact]
    public void R32_unrelated_directory_at_the_vault_path_is_not_the_original()
    {
        Put(@"source\a.txt");
        var b = Q.Swallow(Of(Method.Quarantine, Aim("source")), out _, stop: Stop);
        var saved = Assert.Single(b.Items).At;
        Directory.Move(saved, At("removed"));
        Directory.CreateDirectory(saved);
        File.WriteAllText(Path.Combine(saved, "other.txt"), "mine");
        Assert.NotEmpty(Q.Purge(b.Id, stop: Stop).Skipped);
        Assert.True(File.Exists(Path.Combine(saved, "other.txt")));
        Assert.Single(Q.List());
    }

    [Fact]
    public void R33_a_failed_backup_prevents_the_first_move()
    {
        Put("only.bin");
        Directory.CreateDirectory(At("state"));
        var record = At(@"state\quarantine");
        File.WriteAllText(record, "занято");
        Assert.ThrowsAny<IOException>(() => Q.Swallow(Of(Method.Quarantine, Aim("only.bin")), out _, stop: Stop));
        Assert.True(File.Exists(At("only.bin")));
    }

    [Fact]
    public void R34_added_file_inside_held_tree_is_never_purged()
    {
        Put(@"offer\old.bin");
        var b = Q.Swallow(Of(Method.Quarantine, Aim("offer")), out _, stop: Stop);
        var extra = Path.Combine(b.Items[0].At, "surprise.bin");
        File.WriteAllText(extra, "surprise");
        Assert.NotEmpty(Q.Purge(b.Id, stop: Stop).Skipped);
        Assert.Equal("surprise", File.ReadAllText(extra));
        Assert.Single(Q.List());
    }

    // Подставляем прежнее имя прямо на потоке, который запросил образец.
    sealed class Sample(Func<string> get) : IReadOnlyList<string>
    {
        public int Count => 1;
        public string this[int index] => get();
        public IEnumerator<string> GetEnumerator() { yield return get(); }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Forecast_preserves_an_existing_probe(bool readable)
    {
        var source = readable ? Put("data", new string('x', 240_000)) : At("missing");
        string? existing = null;
        var samples = new Sample(() =>
        {
            existing = Put($@"scratch\probe-{Environment.CurrentManagedThreadId}-0.bin", "keep");
            return source;
        });
        var forecast = Squeezer.Predict(samples, At("scratch"));
        Assert.Equal(existing, Assert.Single(Directory.GetFiles(At("scratch"))));
        Assert.Equal("keep", File.ReadAllText(existing!));
        if (readable) Assert.True(forecast < 0.5);
        else Assert.Null(forecast);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Forecast_refuses_junctions(bool inScratch)
    {
        var source = Put(@"real\data", new string('x', 240_000));
        Link("/J", At("alias"), At("real"));
        var forecast = Squeezer.Predict([inScratch ? source : At(@"alias\data")],
            inScratch ? At(@"alias\scratch") : At("scratch"));
        Assert.False(Directory.Exists(At(@"real\scratch")));
        Assert.Null(forecast);
    }

    [Fact]
    public void Forecast_skips_named_streams()
    {
        var path = Put("frame.bgra", new string('x', 240_000));
        File.WriteAllText(path + ":notes", "keep");
        Assert.Null(Squeezer.Predict([path], At("scratch")));
    }

    [Fact]
    public void Squeeze_preserves_named_streams_and_accepts_a_plain_neighbor()
    {
        var text = new string('x', 240_000);
        var path = Put(@"pack\frame.bgra", text);
        var plain = Put(@"pack\plain.bgra", text);
        File.WriteAllText(path + ":notes", "keep");
        File.SetLastWriteTimeUtc(path, Scanned.AddDays(-1));
        var before = Squeezer.SizeOnDisk(path);
        var target = Aim("pack");
        DevourOutcome Run(string name)
        {
            var one = target with { Compressible = new HashSet<ulong> { target.Snapshot![name].Id } };
            return Assert.Single(new DevourEngine(Q, Scanned).Run([Of(Method.Squeeze, one)], null, Stop).Outcomes);
        }

        var outcome = Run("frame.bgra");
        Assert.Equal(0, outcome.Files);
        Assert.Equal(0, outcome.Bytes);
        Assert.Equal(new Skip(path, "есть дополнительные потоки данных NTFS"), Assert.Single(outcome.Skipped));
        Assert.Equal(SqueezeOutcome.Skipped, Squeezer.Squeeze(path));
        Assert.Equal(before, Squeezer.SizeOnDisk(path));
        Assert.Equal(text, File.ReadAllText(path));
        Assert.Equal("keep", File.ReadAllText(path + ":notes"));
        Assert.Equal(1, Run("plain.bgra").Files);
        Assert.True(Squeezer.SizeOnDisk(plain) < text.Length);
    }

    [Fact]
    public void R35_squeeze_uses_only_the_unchanged_files_from_the_forecast()
    {
        var old = DateTime.UtcNow.AddMonths(-2);
        var text = new string('A', 180_000);
        var chosen = Put(@"pack\frame.bgra", text, old);
        var skipped = Put(@"pack\ignored.bgra", text, old);
        var changed = Put(@"pack\edited.bgra", text, old);
        var target = Aim("pack");
        target = target with { Compressible = new HashSet<ulong> { target.Snapshot!["frame.bgra"].Id, target.Snapshot["edited.bgra"].Id } };
        var added = Put(@"pack\new.bgra", text, old);
        Put(@"pack\edited.bgra", new string('B', text.Length), old);
        var outcome = Assert.Single(new DevourEngine(Q, Scanned).Run([Of(Method.Squeeze, target)], null, Stop).Outcomes);
        Assert.Equal(1, outcome.Files);
        Assert.Single(outcome.Skipped);
        Assert.True(Squeezer.SizeOnDisk(chosen) < text.Length);
        Assert.Equal(text, File.ReadAllText(chosen));
        Assert.All(new[] { skipped, changed, added }, path => Assert.True(Squeezer.SizeOnDisk(path) >= text.Length));
    }

    [Fact]
    public void R36_squeeze_refuses_a_second_name_for_the_same_file()
    {
        var path = Put(@"data\movie.bgra", new string('x', 240_000));
        Link("/H", At("other.bgra"), path);
        var target = Aim("data");
        target = target with { Compressible = new HashSet<ulong> { target.Snapshot!["movie.bgra"].Id } };
        var outcome = Assert.Single(new DevourEngine(Q, Scanned).Run([Of(Method.Squeeze, target)], null, Stop).Outcomes);
        Assert.Equal(0, outcome.Files);
        Assert.Single(outcome.Skipped);
        Assert.True(Squeezer.SizeOnDisk(At("other.bgra")) >= 240_000);
    }

    [Fact]
    public void R37_junction_is_not_a_place_to_save_a_package_list()
    {
        Put(@"project\venv\lib\package.py");
        Put(@"unrelated\keep.txt");
        Link("/J", At(@"project\link"), At("unrelated"));
        var f = Of(Method.Quarantine, Aim(@"project\venv")) with { Recipe = new(At(@"project\link\requirements.gargantua.txt"), "test") };
        var result = Assert.Single(new DevourEngine(Q, Scanned).Run([f], null, Stop).Outcomes);
        Assert.Single(result.Skipped);
        Assert.Single(Directory.GetFiles(At("unrelated")));
        Assert.True(Directory.Exists(At(@"project\venv")));
    }

    [Fact]
    public void R38_quarantined_file_edited_without_changing_size_or_mtime_must_be_reviewed()
    {
        Put("precious.bin", "aaaa");
        var b = Q.Swallow(Of(Method.Quarantine, Aim("precious.bin")), out _, stop: Stop);
        var saved = Assert.Single(b.Items).At;
        var written = File.GetLastWriteTimeUtc(saved);
        File.WriteAllText(saved, "bbbb");
        File.SetLastWriteTimeUtc(saved, written);
        Assert.Single(Q.Purge(b.Id, stop: Stop).Skipped);
        Assert.Single(Q.List());
        Assert.Equal("bbbb", File.ReadAllText(saved));
        Assert.Equal(1, Q.Restore(b.Id).Returned);
    }

    [Theory]
    [InlineData(Method.Delete)]
    [InlineData(Method.Quarantine)]
    public void R39_protected_nested_folders_are_not_taken_with_the_parent(Method method)
    {
        var precious = Put(@"archive\OneDrive\precious.txt");
        Put(@"archive\junk.file");
        var result = Assert.Single(new DevourEngine(Q, Scanned).Run([Of(method, Aim("archive"))], null, Stop).Outcomes);
        Assert.Single(result.Skipped);
        Assert.Equal(0, result.Files);
        Assert.True(File.Exists(precious));
    }

    [Fact]
    public void R40_do_not_act_on_the_last_copy_when_the_journal_directory_is_unavailable()
    {
        var path = Put("keep.txt");
        Put(@"state\quarantine", "unreadable directory");
        Assert.ThrowsAny<IOException>(() => new DevourEngine(Q, Scanned).Run([Of(Method.Delete, Aim("keep.txt"))], null, Stop));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void R41_last_file_of_a_live_tree_can_disappear_while_purging_the_first()
    {
        foreach (var name in new[] { "one.dat", "two.dat" })
        {
            Put("keep\\" + name, name);
            Put("duplicate\\" + name, name);
        }
        var b = Q.Swallow(Of(Method.Quarantine, Aim("duplicate", "keep")), out _, stop: Stop);
        string? removed = null;
        var result = Q.Purge(b.Id, (path, _) =>
        {
            if (removed is not null) return;
            var other = Path.GetFileName(path) == "one.dat" ? "two.dat" : "one.dat";
            try { File.Delete(At("keep\\" + other)); removed = other; }
            catch (IOException) { } // открытый дескриптор тоже защищает копию
        }, Stop);
        if (removed is not null)
        {
            Assert.Single(result.Skipped);
            Assert.Equal(1, Q.Restore(b.Id).Returned);
        }
        foreach (var name in new[] { "one.dat", "two.dat" })
            Assert.Equal(name, File.ReadAllText(At((removed == name ? "duplicate\\" : "keep\\") + name)));
    }

    [Fact]
    public void R42_partial_move_never_reports_more_than_the_estimated_disk_space()
    {
        var a = Put("a.bin", "aaaa");
        Put("b.bin", "bbbb");
        var b = Of(Method.Quarantine, Aim("a.bin"), Aim("b.bin")) with { Bytes = 4 };
        var result = Assert.Single(new DevourEngine(Q, Scanned).Run([b], null, Stop).Outcomes);
        Assert.False(File.Exists(a));
        Assert.Equal(Assert.Single(Q.List()).Bytes, result.Bytes);
        Assert.Equal(4, result.Bytes);
    }

    [Fact]
    public void R43_external_hard_link_does_not_make_an_irreversible_vault_entry()
    {
        var keep = Put("keep.txt", "save");
        Link("/H", At("shared.txt"), keep);
        var b = Q.Swallow(Of(Method.Quarantine, Aim("shared.txt")), out var tally, stop: Stop);
        Assert.Empty(b.Items);
        Assert.Single(tally.Skipped);
        Assert.True(File.Exists(At("shared.txt")));
        Assert.Equal("save", File.ReadAllText(keep));
    }

    [Theory]
    [InlineData(Method.Delete)]
    [InlineData(Method.Quarantine)]
    public void R44_the_only_copy_of_an_alternate_data_stream_is_not_junk(Method method)
    {
        var path = Put("work.bin", "data");
        Put("copy.bin", "data");
        File.WriteAllText(path + ":original", "annotations");
        File.SetLastWriteTimeUtc(path, Scanned.AddDays(-2));
        var candidate = Aim("work.bin", "copy.bin");
        var result = Assert.Single(new DevourEngine(Q, Scanned).Run([Of(method, candidate)], null, Stop).Outcomes);
        Assert.Equal(0, result.Files);
        Assert.Single(result.Skipped);
        Assert.Equal("annotations", File.ReadAllText(path + ":original"));
    }

    [Fact]
    public void R45_invalid_records_must_not_look_like_empty_quarantine()
    {
        Put("report.docx");
        var b = Q.Swallow(Of(Method.Quarantine, Aim("report.docx")), out _, stop: Stop);
        var record = At($@"state\quarantine\{b.Id}.json");
        File.WriteAllText(record, "{");
        File.WriteAllText(record + ".bak", "{");
        var incomplete = false;
        var list = Q.List(() => incomplete = true);
        Assert.Empty(list);
        Assert.True(incomplete);
        Assert.True(File.Exists(b.Items[0].At));
        Assert.Throws<InvalidOperationException>(() => Q.Reserved());
    }

    [Fact]
    public void R46_restore_after_a_crash_recognises_an_already_returned_file_by_id()
    {
        var a = Put("a.bin", "first");
        var b = Put("b.bin", "second");
        var batch = Q.Swallow(Of(Method.Quarantine, Aim("a.bin"), Aim("b.bin")), out _, stop: Stop);
        File.Move(batch.Items[0].At, a);
        var result = Q.Restore(batch.Id);
        Assert.Empty(result.Failed);
        Assert.Empty(Q.List());
        Assert.Equal("first", File.ReadAllText(a));
        Assert.Equal("second", File.ReadAllText(b));
    }
}

public class ReviewDetectors
{
    static string Card(IEnumerable<Finding> all) => string.Join("\n", all.Select(f =>
        $"  [{f.Kind}] {f.Tier}/{f.Method} selected={f.Selected} {f.Bytes / MB} MB: {string.Join("; ", f.Targets.Select(t => t.Path + (t.Twin is null ? "" : " (twin " + t.Twin + ")")))}\n    why: {f.Why}\n    after: {f.After}\n    facts: {string.Join(" | ", f.Facts)}"));
    static void Quiet(params Finding[] found) => Assert.True(found.Length == 0, "\n" + Card(found));

    [Fact]
    public void D01_windows_old_with_personal_files_warns_about_them()
    {
        var f = Assert.Single(new Scene()
            .File(@"C:\Windows.old\Windows\System32\a.dll", 9 * GB, days: 30)
            .File(@"C:\Windows.old\Users\me\Documents\diploma.docx", 40 * MB, days: 30)
            .Run(new UpdateLeftovers()));
        Assert.True(f.Method != Method.Delete || !f.Selected || Card([f]).Contains("Users"), "\n" + Card([f]));
    }

    [Fact]
    public void D02_folder_obj_of_a_cpp_project_with_models_is_not_a_build() => Quiet(new Scene()
        .File(@"D:\uni\OpenGL\OpenGL.vcxproj", 5000, days: 60).File(@"D:\uni\OpenGL\main.cpp", 5000, days: 60)
        .File(@"D:\uni\OpenGL\obj\castle.obj", 400 * MB, days: 70).File(@"D:\uni\OpenGL\obj\castle.mtl", 2000, days: 70)
        .Run(new BuildLeftovers()));

    [Fact]
    public void D03_visual_studio_folder_with_hand_written_launch_settings_is_not_erased_for_good()
    {
        var found = new Scene()
            .File(@"D:\uni\Lab\CMakeLists.txt", 500, days: 60).File(@"D:\uni\Lab\.vs\launch.vs.json", 900, days: 60).File(@"D:\uni\Lab\.vs\tasks.vs.json", 900, days: 60)
            .File(@"D:\uni\Lab\.vs\Lab\v17\Browse.VC.db", 400 * MB, days: 60).Run(new BuildLeftovers());
        Quiet([.. found.Where(f => f.Method == Method.Delete)]);
    }

    [Fact]
    public void D04_write_ahead_log_of_a_database_is_not_a_log() => Quiet(new Scene()
        .File(@"C:\Users\me\AppData\Roaming\Wallet\db\CURRENT", 16, days: 20).File(@"C:\Users\me\AppData\Roaming\Wallet\db\MANIFEST-000004", 3000, days: 20)
        .File(@"C:\Users\me\AppData\Roaming\Wallet\db\000007.sst", 9 * MB, days: 40).File(@"C:\Users\me\AppData\Roaming\Wallet\db\000012.log", 48 * MB, days: 20)
        .Run(new Traces()));

    [Fact]
    public void D05_old_backup_of_program_data_is_not_a_log() => Quiet(new Scene()
        .File(@"C:\Users\me\AppData\Roaming\NotesApp\notes.sqlite.old", 60 * MB, days: 20).Run(new Traces()));

    [Fact]
    public void D06_hand_made_folder_in_C_Temp_is_not_erased_for_good()
    {
        var found = new Scene().With(x => x with { TempDirs = [@"C:\Temp"] }).File(@"C:\Temp\scans\passport.pdf", 30 * MB, days: 4).Run(new StaleTemp());
        Quiet([.. found.Where(f => f.Method == Method.Delete)]);
    }

    [Fact]
    public void D07_unpacked_body_of_a_running_program_is_alive() => Quiet(new Scene()
        .With(x => x with { TempDirs = [@"D:\Temp"], Running = [@"D:\Tools\tg-ws-proxy.exe"] })
        .File(@"D:\Tools\tg-ws-proxy.exe", 20 * MB, days: 100)
        .File(@"D:\Temp\_MEI20482\base_library.zip", 2 * MB, days: 4).File(@"D:\Temp\_MEI20482\certifi\cacert.pem", 300_000, days: 4)
        .Run(new StaleTemp()));

    [Fact]
    public void D08_scripts_inside_a_folder_named_env_stay()
    {
        var found = new Scene()
            .File(@"D:\uni\nlp\ml-env\pyvenv.cfg", 100, days: 40).File(@"D:\uni\nlp\ml-env\Lib\site-packages\torch\torch.dll", 2 * GB, days: 90)
            .File(@"D:\uni\nlp\ml-env\Scripts\python.exe", 300_000, days: 90)
            .File(@"D:\uni\nlp\ml-env\train.py", 9000, days: 1).File(@"D:\uni\nlp\ml-env\weights.pt", 700 * MB, days: 1)
            .Run(new BuildLeftovers());
        Assert.True(found.All(f => f.Targets.All(t => !ScanContext.IsUnder(@"D:\uni\nlp\ml-env\train.py", t.Path))), "\n" + Card(found));
    }

    [Fact]
    public void D09_project_brought_to_this_disk_yesterday_is_not_abandoned() => Quiet(new Scene()
        .File(@"D:\work\site\package.json", 500, days: 200, bornDays: 1).File(@"D:\work\site\package-lock.json", 90_000, days: 200, bornDays: 1)
        .File(@"D:\work\site\src\main.ts", 5000, days: 200, bornDays: 1).File(@"D:\work\site\node_modules\a\index.js", 400 * MB, days: 200, bornDays: 1)
        .Run(new BuildLeftovers()));

    [Fact]
    public void D10_node_service_used_every_day_is_alive() => Quiet(new Scene()
        .With(x => x with { Running = [@"C:\Program Files\nodejs\node.exe"] })
        .File(@"D:\mcp\server\package.json", 500, days: 120, readDays: 0.1).File(@"D:\mcp\server\package-lock.json", 90_000, days: 120)
        .File(@"D:\mcp\server\index.js", 5000, days: 120, readDays: 0.1).File(@"D:\mcp\server\node_modules\sdk\index.js", 400 * MB, days: 120, readDays: 0.1)
        .Run(new BuildLeftovers()));

    [Fact]
    public void D11_crate_in_use_is_not_torn_into_pieces()
    {
        const string crate = @"C:\Users\me\.cargo\registry\src\index.crates.io-1\windows-sys-0.59.0";
        var found = new Scene().With(x => x with { CacheRoots = new Dictionary<string, string> { ["Cargo"] = @"C:\Users\me\.cargo\registry" } })
            .File($@"{crate}\.cargo-ok", 7, days: 90, readDays: 0.2).File($@"{crate}\Cargo.toml", 9000, days: 90, readDays: 0.2)
            .File($@"{crate}\src\lib.rs", 60 * MB, days: 90, readDays: 45).Run(new PackageCaches());
        Quiet(found);
    }

    [Fact]
    public void D12_npx_tool_in_use_is_not_torn_into_pieces()
    {
        const string tool = @"D:\npm\_npx\af75\node_modules\mcp";
        Quiet(new Scene().With(x => x with { CacheRoots = new Dictionary<string, string> { ["npm"] = @"D:\npm" } })
            .File($@"{tool}\package.json", 900, days: 90, readDays: 0.2).File($@"{tool}\dist\index.js", 9000, days: 90, readDays: 0.2)
            .File($@"{tool}\dist\rare-command.js", 60 * MB, days: 90, readDays: 45).Run(new PackageCaches()));
    }

    [Fact]
    public void D13_working_version_stays_when_the_system_refers_to_none_of_them()
    {
        const string v = @"C:\Users\me\AppData\Local\Bloxstrap\Versions";
        var found = new Scene().With(x => x with { References = [@"C:\Users\me\AppData\Local\Bloxstrap\Bloxstrap.exe"] })
            .File(@"C:\Users\me\AppData\Local\Bloxstrap\Bloxstrap.exe", 10 * MB)
            .File($@"{v}\version-aaa111\RobloxPlayerBeta.exe", 400 * MB, days: 5).File($@"{v}\version-bbb222\RobloxStudioBeta.exe", 400 * MB, days: 6)
            .Run(new OldVersions());
        Assert.True(found.Sum(f => f.Targets.Count) < 2, "\n" + Card(found));
    }

    [Fact]
    public void D14_files_of_another_person_are_not_ours_to_judge() => Quiet(new Scene().With(x => x with { Fingerprint = _ => 1 })
        .File(@"C:\Users\mom\Downloads\wedding.mp4", 3 * GB, days: 30).File(@"D:\video\wedding.mp4", 3 * GB, days: 30)
        .Run(new DuplicateFiles()));

    [Fact]
    public void D15_copy_in_a_cloud_folder_does_save_from_a_broken_disk()
    {
        var found = new Scene()
            .File(@"C:\Users\me\OneDrive\diploma\a.psd", 300 * MB, days: 50).File(@"C:\Users\me\OneDrive\diploma\b.psd", 200 * MB, days: 51)
            .File(@"C:\work\diploma\a.psd", 300 * MB, days: 50).File(@"C:\work\diploma\b.psd", 200 * MB, days: 51).File(@"C:\work\notes.txt", 10, days: 1)
            .Run(new MirrorTrees());
        Quiet([.. found.Where(f => f.Selected)]);
    }

    [Fact]
    public void D16_ignored_project_does_not_return_inside_a_bundle()
    {
        Scene Lab(params string[] names) { var s = new Scene(); foreach (var n in names) s.File($@"D:\code\{n}\{n}.sln", 100).File($@"D:\code\{n}\.vs\index.db", 80 * MB); return s; }
        var ignored = Assert.Single(Lab("lab1").Run(new BuildLeftovers())).Id; // the owner pressed "not junk"
        var next = Lab("lab1", "lab2").Run(new BuildLeftovers()).Where(f => f.Id != ignored).ToArray();
        Assert.True(next.All(f => f.Paths().All(p => !p.Contains("lab1"))), "\n" + Card(next));
    }

    [Fact]
    public void D17_only_reachable_logs_are_promised()
    {
        var found = new Scene().File(@"C:\Windows\System32\LogFiles\WMI\trace.etl", 300 * MB, days: 20).Run(new Traces());
        Assert.True(found.SelectMany(f => f.Targets).All(t => PathGuard.Allows(t.Path)), "\n" + Card(found));
    }

    [Fact]
    public void D18_what_steam_left_after_removal_may_be_saves()
    {
        const string apps = @"E:\steam\steamapps";
        var f = Assert.Single(new Scene().Text($@"{apps}\appmanifest_570.acf", "\"installdir\" \"dota\"").File($@"{apps}\common\dota\a.exe", GB)
            .File($@"{apps}\common\OldRPG\saves\slot1.sav", 30 * MB, days: 300).Run(new GameTails()));
        Assert.True(!f.Selected || Card([f]).Contains("сохран"), "\n" + Card([f]));
    }

    [Fact]
    public void D19_main_library_is_not_the_extra_copy_of_a_backup()
    {
        var f = Assert.Single(new Scene()
            .File(@"D:\Photos\Trip\1.raw", 300 * MB, days: 900).File(@"D:\Photos\Trip\2.raw", 300 * MB, days: 900)
            .File(@"D:\backup\Trip\1.raw", 300 * MB, days: 900).File(@"D:\backup\Trip\2.raw", 300 * MB, days: 900).File(@"D:\backup\phone.txt", 10, days: 100)
            .Run(new MirrorTrees()));
        Assert.True(!f.Selected || f.Paths()[0].StartsWith(@"D:\backup"), "\n" + Card([f]));
    }

    [Fact]
    public void D20_paused_shard_of_a_model_is_not_called_downloaded()
    {
        var f = Assert.Single(new Scene()
            .File(@"E:\models\q\.cache\huggingface\download\bbb.incomplete", 4 * GB, days: 5)
            .File(@"E:\models\q\model-00001-of-00002.safetensors", 5 * GB, days: 5).Run(new TornDownloads()));
        Assert.True(f.Method != Method.Delete, "\n" + Card([f]));
    }

    [Fact]
    public void D21_bin_of_another_computer_on_a_plugged_in_disk()
    {
        var f = new Scene().File(@"F:\$RECYCLE.BIN\S-1-5-21-7-7-7-1001\$RLAPTOP.zip", 900 * MB, days: 1).Run(new DeadBins());
        Quiet(f);
    }

    [Fact]
    public void D22_guard_covers_other_profiles() => Assert.False(PathGuard.Allows(@"C:\Users\mom\Documents"));

    [Theory]
    [InlineData(4)]    // attribute length
    [InlineData(0x10)] // resident body length
    public void D23_corrupt_length_is_survived(int field)
    {
        var raw = new byte[1024];
        "FILE"u8.CopyTo(raw);
        void U16(int at, ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(at), v);
        void U32(int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(at), v);
        U16(4, 48); U16(6, 3); U16(0x14, 56); U16(0x16, 1); U32(0x18, 400);
        U32(56, 0x30); U32(60, 96); U32(56 + 0x10, 72); U16(56 + 0x14, 24);
        U32(56 + field, 0x7FFFFFF8);
        U16(48, 7); U16(510, 7); U16(1022, 7);

        var e = Record.Exception(() => new MftRecord().TryParse(raw));
        Assert.True(e is null, $"{e?.GetType().Name}: {e?.Message}");
    }

    [Fact]
    public void D24_two_cards_never_share_an_id()
    {
        const string d = @"C:\Users\me\Downloads";
        var found = new Scene().With(x => x with { Fingerprint = p => p.Contains("lab") ? 1UL : 2UL })
            .File($@"{d}\lab.zip", 200 * MB, days: 20).File(@"D:\uni\lab.zip", 200 * MB, days: 20)                 // clear: preselected
            .File($@"{d}\cam1\clip.mov", 300 * MB, days: 20).File($@"{d}\cam2\clip.mov", 300 * MB, days: 20)      // unclear: "decide yourself"
            .Run(new DuplicateFiles());
        var clean = ScanEngine.Untangle(found);
        const string clearId = "b62961e0e65dae73", reviewId = "640864479a319d73";
        var clear = Assert.Single(clean, f => f.Selected);
        var review = Assert.Single(clean, f => !f.Selected);
        Assert.Equal(clearId, clear.Id);
        Assert.Equal(reviewId, review.Id);
        Assert.Equal(clearId, (clear with { Selected = false }).Id);
        Assert.Equal(reviewId, (review with { Selected = true }).Id);
        var lab = Assert.Single(clear.Targets);
        Assert.Equal($@"{d}\lab.zip", lab.Path);
        Assert.Equal(@"D:\uni\lab.zip", lab.Twin);
        var clip = Assert.Single(review.Targets);
        Assert.Equal($@"{d}\cam2\clip.mov", clip.Path);
        Assert.Equal($@"{d}\cam1\clip.mov", clip.Twin);
        Assert.Equal(clear, Assert.Single(ScanEngine.Untangle(found, f => f.Id == reviewId)));
        Assert.Equal(review, Assert.Single(ScanEngine.Untangle(found, f => f.Id == clearId)));
        var picked = clean.Where(f => f.Selected).Select(f => f.Id).ToHashSet();       // what the UI sends by default
        var devoured = clean.Where(f => picked.Contains(f.Id)).ToArray();              // Agent.Devour: Findings.Where(f => ids.Contains(f.Id))
        Assert.True(devoured.All(f => f.Selected), "\n" + string.Join("\n", devoured.Select(f => $"id {f.Id} ")) + "\n" + Card(devoured));
        Assert.All(clean, f => Assert.Equal(d, f.Facts[0]));
        Assert.All(clean, f => Assert.Equal(d, f.Anchor));
    }

    [Fact]
    public void D24_duplicates_outside_downloads_keep_the_folder_path()
    {
        const string folder = @"D:\Media\Clips";
        var found = new Scene().With(x => x with { Fingerprint = _ => 1UL })
            .File(@"D:\Media\clip.mov", 100 * MB).File($@"{folder}\clip.mov", 100 * MB)
            .Run(new DuplicateFiles());
        var card = Assert.Single(ScanEngine.Untangle(found));
        Assert.False(card.Selected);
        Assert.Equal("777a990b621c5d14", card.Id);
        Assert.Equal(folder, card.Facts[0]);
        Assert.Equal(folder, card.Anchor);
    }

    [Fact]
    public void D25_not_junk_survives_a_change_in_the_number_of_targets()
    {
        Scene Temp() => new Scene().With(x => x with { TempDirs = [@"D:\Temp"] }).File(@"D:\Temp\keep-me\a.bin", 90 * MB, days: 30);
        var ignored = Assert.Single(Temp().File(@"D:\Temp\other\b.bin", MB, days: 30).Run(new StaleTemp())).Id;
        var next = Assert.Single(Temp().Run(new StaleTemp()));
        Assert.True(next.Id == ignored, "ignored yesterday, preselected for permanent deletion today:\n" + Card([next]));
    }

    [Fact]
    public void D26_package_list_can_really_rebuild_the_environment()
    {
        var f = Assert.Single(new Scene()
            .File(@"D:\ai\app\main.py", 900, days: 60).File(@"D:\ai\app\venv\pyvenv.cfg", 100, days: 60)
            .File(@"D:\ai\app\venv\Lib\site-packages\torch\torch.dll", 2 * GB, days: 90)
            .File(@"D:\ai\app\venv\Lib\site-packages\torch-2.5.1+cu124.dist-info\METADATA", 900, days: 90)
            .File(@"D:\ai\app\venv\Lib\site-packages\legacy-1.0-py3.12.egg-info\PKG-INFO", 900, days: 90)
            .Run(new BuildLeftovers()));
        Assert.True(!f.Recipe!.Text.Contains("+cu124") || f.Recipe.Text.Contains("download.pytorch.org"), $"\nselected={f.Selected}; after: {f.After}\n{f.Recipe.Text}");
    }

    [Fact]
    public void D27_forecast_does_not_read_into_a_cloud_folder_below_a_large_parent()
    {
        var reads = new List<string>();
        var f = Assert.Single(new Scene().With(x => x with { PredictRatio = paths => { reads.AddRange(paths); return 0.1; } })
            .File(@"D:\project\a", 15).File(@"D:\project\b", 12).File(@"D:\project\c", 2).File(@"D:\project\d", 18)
            .File(@"D:\project\photos.bgra", 2 * GB).File(@"D:\project\OneDrive\raw.bgra", 2 * GB).Run(new Squeeze()));
        Assert.Equal(2 * GB, f.Bytes);
        // Большой файл даёт несколько образцов с разными смещениями.
        Assert.Equal([@"D:\project\photos.bgra"], reads.Distinct());
    }

    [Fact]
    public void D28_one_unrelated_document_disqualifies_a_cache_for_permanent_deletion()
    {
        var found = new Scene()
            .File(@"C:\Users\me\AppData\Roaming\Notes\Cache\Cache_Data\data_1", 100 * MB)
            .File(@"C:\Users\me\AppData\Roaming\Notes\Cache\Cache_Data\notes.sqlite", 400 * MB)
            .Run(new AppCaches());
        Quiet([.. found.Where(f => f.Method == Method.Delete)]);
    }

    [Theory]
    [InlineData(@"D:\CodexData\Workspaces")]
    [InlineData(@"D:\Data\Codex\home\plugins")]
    [InlineData(@"D:\labs\.claude\projects")]
    [InlineData(@"D:\temp\opencode\mock")]
    [InlineData(@"D:\AI-Stack\backups")]
    [InlineData(@"D:\tools\tg-ws-proxy")]
    [InlineData(@"D:\tools\WireGuard")]
    public void D29_agent_and_network_tools_are_outside_the_cleaner(string folder)
    {
        var scene = new Scene()
            .File($@"{folder}\p\a.bin", 300 * MB, days: 180).File($@"{folder}\p\b.bin", 200 * MB, days: 181)
            .File(@"D:\other\p\a.bin", 300 * MB, days: 180).File(@"D:\other\p\b.bin", 200 * MB, days: 181);
        Assert.False(PathGuard.Allows(folder));
        Quiet(scene.Run(new MirrorTrees()));
    }

    [Fact]
    public void D30_shared_files_of_independent_projects_require_explicit_choice()
    {
        var f = Assert.Single(new Scene()
            .File(@"D:\work\Project-A\rt\lib.dll", 300 * MB, days: 100).File(@"D:\work\Project-A\rt\lang.dll", 200 * MB, days: 110)
            .File(@"D:\work\Project-B\rt\lib.dll", 300 * MB, days: 100).File(@"D:\work\Project-B\rt\lang.dll", 200 * MB, days: 110)
            .File(@"D:\work\Project-B\changes.txt", 1024, days: 3)
            .Run(new MirrorTrees()));
        Assert.False(f.Selected);
        Assert.Equal(Method.Quarantine, f.Method);
    }

    [Fact]
    public void D31_archive_in_a_backup_is_not_preselected()
    {
        var f = Assert.Single(new Scene()
            .Zip(@"D:\backup\album.zip", 400 * MB, 30, new("1.wav", 300 * MB), new("2.wav", 200 * MB))
            .File(@"D:\backup\album\1.wav", 300 * MB, days: 450, bornDays: 29)
            .File(@"D:\backup\album\2.wav", 200 * MB, days: 450, bornDays: 29)
            .Run(new UnpackedArchives()));
        Assert.False(f.Selected);
    }

    [Theory]
    [InlineData("621.40-meeting.docx")]
    [InlineData("621.40-desktop-win10.exe")]
    public void D32_driver_download_with_unrecognised_files_is_not_disposable(string file)
    {
        const string folder = @"C:\ProgramData\NVIDIA Corporation\NVIDIA App\UpdateFramework\ota-artifacts\grd\aaa";
        var found = new Scene().With(x => x with { GpuDriver = new(621, 40) })
            .File($@"{folder}\{file}", 800 * MB)
            .File($@"{folder}\notes.txt", 1024).Run(new DriverWrappers());
        Quiet([.. found.Where(f => f.Method == Method.Delete)]);
    }

    [Fact]
    public void D33_huge_zip_is_advice_only_to_bound_live_file_handles()
    {
        var scene = new Scene();
        var entries = new List<ArchiveEntry>();
        for (var i = 0; i < 8193; i++)
        {
            entries.Add(new($"data{i}.bin", 64 * 1024));
            scene.File($@"D:\out\set\data{i}.bin", 64 * 1024, days: 100, bornDays: 29);
        }
        var f = Assert.Single(scene.Zip(@"D:\out\set.zip", 250 * MB, 30, [.. entries]).Run(new UnpackedArchives()));
        Assert.Equal(Method.Advice, f.Method);
        Assert.False(f.Selected);
    }

    [Fact]
    public void D34_only_the_identified_driver_download_can_be_removed_directly()
    {
        const string grd = @"C:\ProgramData\NVIDIA Corporation\NVIDIA App\UpdateFramework\ota-artifacts\grd";
        var found = new Scene().With(x => x with { GpuDriver = new(621, 40) })
            .File($@"{grd}\aaa\621.40-desktop-win10.exe", 800 * MB)
            .File($@"{grd}\post-processing\aaa\setup.exe", 10 * MB)
            .File($@"{grd}\post-processing\aaa\Display.Driver\plan.docx", 30 * MB)
            .Run(new DriverWrappers());
        Assert.Equal([$@"{grd}\aaa"], Assert.Single(found, f => f.Method == Method.Delete).Paths());
        var unpacked = Assert.Single(found, f => f.Method == Method.Quarantine);
        Assert.False(unpacked.Selected);
        Assert.Equal([$@"{grd}\post-processing\aaa"], unpacked.Paths());
    }
}
