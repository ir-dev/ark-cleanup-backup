using System.Net;
using System.Security.Cryptography;
using ArkCleanup.Audit;
using ArkCleanup.Moving;
using ArkCleanup.Policy;

namespace ArkCleanup.Tests;

/// <summary>
/// The engine against a local folder destination (move-spec/SPEC.md, "What every port tests"). Interruptions are
/// simulated in-process by <see cref="TestTarget"/>: a drive that goes away, corrupts a chunk, fills up, or has a
/// file's local copy changed underneath it.
/// </summary>
public sealed class MoveEngineTests : IDisposable
{
    private const int MiB = 1024 * 1024;
    private readonly string _base = Path.Combine(Path.GetTempPath(), "ark-move-tests", Guid.NewGuid().ToString("N")[..10]);
    private readonly string _profile;
    private readonly string _drive;
    private readonly MoveStore _store;
    private readonly List<AuditRecord> _audit = [];

    public MoveEngineTests()
    {
        _profile = Path.Combine(_base, "Users", "ada");
        _drive = Path.Combine(_base, "drive");
        Directory.CreateDirectory(_profile);
        Directory.CreateDirectory(_drive);
        _store = new MoveStore(Path.Combine(_base, "data"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_base, recursive: true); } catch (IOException) { }
    }

    private string Local(string rel, int bytes, int seed = 1)
    {
        string path = Path.Combine(_profile, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var data = new byte[bytes];
        new Random(seed).NextBytes(data);
        File.WriteAllBytes(path, data);
        File.SetLastWriteTimeUtc(path, new DateTime(2025, 3, 4, 5, 6, 7, DateTimeKind.Utc));
        return path;
    }

    private static string Sha(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    private string OnDrive(string relBelowProfile) => Path.Combine(_drive, "ARK Cleanup", "TEST-PC", relBelowProfile.Replace('/', Path.DirectorySeparatorChar));

    private async Task<DriveRecord> Drive(IMoveTarget t) =>
        new() { Id = (await DriveFiles.EnsureMarkerAsync(t, TimeProvider.System, default)).Id, Label = "Test drive", Kind = DriveKind.Folder, Path = _drive };

    private MoveJob Plan(DriveRecord d, params string[] files) =>
        MoveEngine.Plan(d, "TEST-PC", files.Select(f => (f, (string?)null)), p => DriveFiles.Relative(p, _profile), TimeProvider.System);

    private MoveEngine Engine(IMoveTargetSource source, ILocalRemover? remover = null) => new(new MoveOptions
    {
        Source = source, Store = _store, Delay = (_, _) => Task.CompletedTask, Audit = r => { lock (_audit) _audit.Add(r); },
        Remover = remover ?? new FileRemover(),
    });

    private List<string> DriveFilesNow() =>
        Directory.EnumerateFiles(_drive, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(_drive, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList();

    [Fact]
    public async Task A_whole_move_copies_checks_dates_removes_and_records()
    {
        var target = new TestTarget(_drive);
        var d = await Drive(target);
        string big = Local("Videos/holiday.mp4", 10 * MiB + 1, 1);
        string mid = Local("Downloads/setup.iso", 5 * MiB, 2);
        string empty = Local("Documents/empty.txt", 0, 3);
        var sums = new[] { big, mid, empty }.ToDictionary(p => p, Sha);
        var job = Plan(d, mid, empty, big);
        Assert.Equal([big, mid, empty], job.Files.Select(f => f.Source));            // biggest first

        var summary = await Engine(target).RunAsync(job, new MoveControl(), null, TestContext.Current.CancellationToken);

        Assert.Equal(3, summary.Moved);
        Assert.Equal(10 * MiB + 1 + 5 * MiB, summary.BytesFreed);
        Assert.Empty(summary.Stayed);
        Assert.All(job.Files, f => Assert.Equal(MoveState.Done, f.State));
        foreach (var (path, sum) in sums)
        {
            Assert.False(File.Exists(path));
            string copy = OnDrive(Path.GetRelativePath(_profile, path));
            Assert.Equal(sum, Sha(copy));
            Assert.Equal(new DateTime(2025, 3, 4, 5, 6, 7, DateTimeKind.Utc), File.GetLastWriteTimeUtc(copy));
        }
        Assert.Equal(
            ["ARK Cleanup/.ark-destination", "ARK Cleanup/Read me first.txt", "ARK Cleanup/TEST-PC/.ark-index.json", "ARK Cleanup/TEST-PC/Documents/empty.txt",
             "ARK Cleanup/TEST-PC/Downloads/setup.iso", "ARK Cleanup/TEST-PC/Videos/holiday.mp4"], DriveFilesNow());
        var index = await DriveFiles.ReadIndexAsync(target, "TEST-PC", TestContext.Current.CancellationToken);
        Assert.Equal(["Documents/empty.txt", "Downloads/setup.iso", "Videos/holiday.mp4"], index.Files.Select(e => e.Remote).Order(StringComparer.Ordinal));
        Assert.Equal(sums[big], index.Files.Single(e => e.Remote == "Videos/holiday.mp4").Sha256);
        Assert.Equal(3, _store.Moved().Count);
        Assert.Equal("finished", _store.Job(job.Id)!.Status);
        Assert.Equal(3, _audit.Count(a => a.Action == "move" && a.Outcome == "done"));
        Assert.Single(_audit, a => a.Action == "move-summary");
    }

    [Fact]
    public async Task A_link_on_the_drive_back_into_the_PC_is_refused_and_the_original_stays()
    {
        // SPEC.md "On the drive", Links: the device folder links to the profile, so the "copy" would be the original
        // itself, and removing the original would lose the only one.
        TestEnv.RequireLinks();
        var target = new FolderTarget(_drive);
        var d = await Drive(target);
        string file = Local("Videos/clip.mp4", 2 * MiB, 7);
        string sum = Sha(file);
        Directory.CreateSymbolicLink(Path.Combine(_drive, "ARK Cleanup", "TEST-PC"), _profile);
        var job = Plan(d, file);

        var summary = await Engine(target).RunAsync(job, new MoveControl(), null, TestContext.Current.CancellationToken);

        Assert.Equal(0, summary.Moved);
        Assert.Equal(MoveState.Failed, job.Files.Single().State);
        Assert.True(File.Exists(file));
        Assert.Equal(sum, Sha(file));
    }

    [Fact]
    public async Task A_part_file_planted_as_a_link_is_never_written_through()
    {
        TestEnv.RequireLinks();
        var target = new FolderTarget(_drive);
        var d = await Drive(target);
        string file = Local("Videos/clip.mp4", 2 * MiB, 8);
        string victim = Local("Documents/keep.docx", 1 * MiB, 9);
        string victimSum = Sha(victim);
        string part = Path.Combine(Path.GetDirectoryName(OnDrive("Videos/clip.mp4"))!, MoveCore.PartName("clip.mp4"));
        Directory.CreateDirectory(Path.GetDirectoryName(part)!);
        File.CreateSymbolicLink(part, victim);
        var job = Plan(d, file);

        await Engine(target).RunAsync(job, new MoveControl(), null, TestContext.Current.CancellationToken);

        Assert.Equal(victimSum, Sha(victim));
        Assert.True(File.Exists(file), "the original goes only after a real copy was checked");
        Assert.Equal(MoveState.Failed, job.Files.Single().State);
    }

    [Fact]
    public async Task A_link_where_the_copy_goes_fails_the_file_and_is_never_written_through()
    {
        // SPEC.md "On the drive", Links: a file whose name on the drive is a link fails with "the drive would not
        // accept it". The link is not written through, renamed or deleted, and the original stays.
        TestEnv.RequireLinks();
        var target = new FolderTarget(_drive);
        var d = await Drive(target);
        string file = Local("Videos/clip.mp4", 2 * MiB, 11);
        string victim = Local("Documents/keep.docx", 1 * MiB, 12);
        string sum = Sha(file), victimSum = Sha(victim);
        string copy = OnDrive("Videos/clip.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.CreateSymbolicLink(copy, victim);
        var job = Plan(d, file);

        await Engine(target).RunAsync(job, new MoveControl(), null, TestContext.Current.CancellationToken);

        var f = job.Files.Single();
        Assert.Equal((MoveState.Failed, MoveWords.ReasonRejected), (f.State, f.Reason));
        Assert.Equal(sum, Sha(file));
        Assert.Equal(victimSum, Sha(victim));
        Assert.Equal(victim, new FileInfo(copy).LinkTarget);
    }

    [Fact]
    public void The_original_itself_is_never_taken_for_its_copy()
    {
        string file = Local("Videos/clip.mp4", 1024, 10);
        var target = new FolderTarget(_base);
        Assert.True(FolderTarget.IsOriginal(target, "Users/ada/Videos/clip.mp4", file));
        Assert.False(FolderTarget.IsOriginal(target, "drive/ARK Cleanup/TEST-PC/Videos/clip.mp4", file));
    }

    [Fact]
    public async Task Cut_at_a_random_chunk_then_resumed_gives_the_right_file_once()
    {
        var rnd = new Random(42);
        for (int round = 0; round < 3; round++)
        {
            var target = new TestTarget(_drive);
            var d = await Drive(target);
            string file = Local($"Videos/clip{round}.mp4", 17 * MiB + 123, 10 + round);
            string sum = Sha(file);
            long cutAt = (long)rnd.Next(1, 5) * MoveCore.Chunk + rnd.Next(0, MoveCore.Chunk);
            target.OnWrite = (path, pos, len) =>
            {
                if (pos + len > cutAt && !target.WasCut) { target.WasCut = true; target.GoneFor = 3; throw new DriveGoneException(); }
            };
            var job = Plan(d, file);
            var summary = await Engine(target).RunAsync(job, new MoveControl(), null, TestContext.Current.CancellationToken);

            Assert.True(target.WasCut);
            Assert.True(target.Opens >= 4);                          // tried while the drive was gone
            Assert.Equal(1, summary.Moved);
            Assert.Equal(sum, Sha(OnDrive($"Videos/clip{round}.mp4")));
            Assert.True(target.BytesWritten < 2L * (17 * MiB + 123), "resumed, not started again");
            Assert.DoesNotContain(DriveFilesNow(), f => f.Contains(".ark-part", StringComparison.Ordinal) || f.Contains("(2)", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task The_app_closing_mid_copy_carries_on_from_the_journal()
    {
        var target = new TestTarget(_drive);
        var d = await Drive(target);
        string file = Local("Videos/long.mp4", 21 * MiB, 7);
        string sum = Sha(file);
        using var closing = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        target.OnWrite = (_, pos, _) => { if (pos >= 3L * MoveCore.Chunk + MiB) closing.Cancel(); };
        var job = Plan(d, file);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Engine(target).RunAsync(job, new MoveControl(), null, closing.Token));

        var saved = _store.Unfinished();
        Assert.NotNull(saved);
        Assert.Equal(job.Id, saved.Id);
        Assert.Equal(MoveState.Copying, saved.Files[0].State);
        Assert.Equal(3L * MoveCore.Chunk, saved.Files[0].Offset);
        Assert.Equal(3, saved.Files[0].Chunks.Count);

        var again = new TestTarget(_drive);
        var summary = await Engine(again).RunAsync(saved, new MoveControl(), null, TestContext.Current.CancellationToken);
        Assert.Equal(1, summary.Moved);
        Assert.Equal(sum, Sha(OnDrive("Videos/long.mp4")));
        Assert.Equal(21L * MiB - 3L * MoveCore.Chunk, again.BytesWritten - again.MetaBytes);    // only the rest was written
        Assert.Null(_store.Unfinished());
    }

    [Fact]
    public async Task A_corrupted_chunk_on_the_drive_is_written_again()
    {
        var target = new TestTarget(_drive);
        var d = await Drive(target);
        string file = Local("Videos/bad.mp4", 13 * MiB, 21);
        string sum = Sha(file);
        target.Corrupt = (path, pos) => path.EndsWith(".ark-part", StringComparison.Ordinal) && pos == MoveCore.Chunk && target.Corrupted++ == 0;
        var summary = await Engine(target).RunAsync(Plan(d, file), new MoveControl(), null, TestContext.Current.CancellationToken);

        Assert.Equal(2, target.Corrupted);                                   // written wrong once, then right
        Assert.Equal(1, summary.Moved);
        Assert.Equal(sum, Sha(OnDrive("Videos/bad.mp4")));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task A_copy_that_stays_wrong_fails_and_keeps_the_original()
    {
        var target = new TestTarget(_drive);
        var d = await Drive(target);
        string file = Local("Videos/worse.mp4", 9 * MiB, 22);
        target.Corrupt = (path, pos) => path.EndsWith(".ark-part", StringComparison.Ordinal) && pos == 2L * MoveCore.Chunk;
        var job = Plan(d, file);
        var summary = await Engine(target).RunAsync(job, new MoveControl(), null, TestContext.Current.CancellationToken);

        Assert.Equal(0, summary.Moved);
        Assert.Equal(MoveState.Failed, job.Files[0].State);
        Assert.Equal(MoveWords.ReasonMismatch, job.Files[0].Reason);
        Assert.True(File.Exists(file));
        Assert.DoesNotContain(DriveFilesNow(), f => f.Contains("worse", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_file_changed_during_the_copy_is_kept()
    {
        var target = new TestTarget(_drive);
        var d = await Drive(target);
        string file = Local("Documents/notes.db", 10 * MiB, 30);
        target.OnWrite = (path, pos, _) =>
        {
            if (pos == MoveCore.Chunk && path.EndsWith(".ark-part", StringComparison.Ordinal))
                File.SetLastWriteTimeUtc(file, DateTime.UtcNow);       // the app that owns it saved it again
        };
        var job = Plan(d, file);
        var summary = await Engine(target).RunAsync(job, new MoveControl(), null, TestContext.Current.CancellationToken);

        Assert.Equal(0, summary.Moved);
        Assert.Equal(MoveState.Skipped, job.Files[0].State);
        Assert.Equal(MoveWords.ReasonChanged, job.Files[0].Reason);
        Assert.True(File.Exists(file));
        Assert.DoesNotContain(DriveFilesNow(), f => f.Contains("notes", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_file_changed_after_the_check_is_kept_and_its_copy_stays()
    {
        var target = new TestTarget(_drive);
        var d = await Drive(target);
        string file = Local("Documents/late.db", 5 * MiB, 31);
        target.OnRename = (_, to) => { if (to.EndsWith("late.db", StringComparison.Ordinal)) File.AppendAllText(file, "more"); };
        var job = Plan(d, file);
        await Engine(target).RunAsync(job, new MoveControl(), null, TestContext.Current.CancellationToken);

        Assert.Equal(MoveState.Skipped, job.Files[0].State);
        Assert.Equal(MoveWords.ReasonChanged, job.Files[0].Reason);
        Assert.True(File.Exists(file));
        Assert.True(File.Exists(OnDrive("Documents/late.db")));
    }

    [Fact]
    public async Task A_name_taken_by_the_same_content_is_done_and_by_other_content_becomes_2()
    {
        var target = new TestTarget(_drive);
        var d = await Drive(target);
        string same = Local("Videos/same.mp4", 6 * MiB, 40);
        string other = Local("Videos/other.mp4", 6 * MiB, 41);
        Directory.CreateDirectory(Path.GetDirectoryName(OnDrive("Videos/same.mp4"))!);
        File.Copy(same, OnDrive("Videos/same.mp4"));
        File.WriteAllText(OnDrive("Videos/other.mp4"), "something else entirely");
        string sumOther = Sha(other);
        var summary = await Engine(target).RunAsync(Plan(d, same, other), new MoveControl(), null, TestContext.Current.CancellationToken);

        Assert.Equal(2, summary.Moved);
        Assert.False(File.Exists(OnDrive("Videos/same (2).mp4")));
        Assert.Equal("something else entirely", File.ReadAllText(OnDrive("Videos/other.mp4")));
        Assert.Equal(sumOther, Sha(OnDrive("Videos/other (2).mp4")));
        Assert.Contains(_store.Moved(), m => m.Remote == "ARK Cleanup/TEST-PC/Videos/other (2).mp4");
        Assert.DoesNotContain(DriveFilesNow(), f => f.Contains(".ark-part", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_full_drive_stops_cleanly_and_keeps_the_originals()
    {
        var target = new TestTarget(_drive) { Quota = 14L * MiB };
        var d = await Drive(target);
        string first = Local("Videos/a.mp4", 9 * MiB, 50);
        string second = Local("Videos/b.mp4", 8 * MiB, 51);
        string third = Local("Videos/c.mp4", 1 * MiB, 52);
        var job = Plan(d, first, second, third);
        var summary = await Engine(target).RunAsync(job, new MoveControl(), null, TestContext.Current.CancellationToken);

        Assert.True(summary.DriveFull);
        Assert.Equal(1, summary.Moved);
        Assert.False(File.Exists(first));
        Assert.True(File.Exists(second));
        Assert.True(File.Exists(third));
        Assert.Equal(MoveState.Failed, job.Files[1].State);
        Assert.Equal(MoveWords.ReasonFull, job.Files[1].Reason);
        Assert.Equal(MoveState.Skipped, job.Files[2].State);
        Assert.Equal([(MoveWords.ReasonFull, 2)], summary.Stayed);
        Assert.DoesNotContain(DriveFilesNow(), f => f.Contains(".ark-part", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_file_over_4_GB_is_skipped_on_FAT32()
    {
        var target = new TestTarget(_drive, fs: "FAT32");
        var d = await Drive(target);
        string huge = Path.Combine(_profile, "Videos", "huge.mkv");
        TestEnv.SparseFile(huge, MoveCore.FatLimit + 1);     // nothing is written
        string small = Local("Videos/small.mkv", MiB, 60);
        var job = Plan(d, huge, small);
        var summary = await Engine(target).RunAsync(job, new MoveControl(), null, TestContext.Current.CancellationToken);

        Assert.Equal(1, summary.Moved);
        Assert.Equal(MoveState.Skipped, job.Files[0].State);
        Assert.Equal(MoveWords.ReasonFat, job.Files[0].Reason);
        Assert.True(File.Exists(huge));
        Assert.Equal(MiB, target.BytesWritten - target.MetaBytes);
        Assert.Contains("huge", MoveCore.FitCheck(10L << 30, [("huge", MoveCore.FatLimit + 1), ("small", MiB)], target.FileSystem).TooBig);
    }

    [Fact]
    public async Task Pause_waits_and_carry_on_finishes()
    {
        var target = new TestTarget(_drive);
        var d = await Drive(target);
        string file = Local("Videos/p.mp4", 12 * MiB, 70);
        var control = new MoveControl();
        var paused = new TaskCompletionSource();
        target.OnWrite = (_, pos, _) => { if (pos == MoveCore.Chunk && !control.IsPaused && !paused.Task.IsCompleted) control.Pause(); };
        var phases = new List<MovePhase>();
        var progress = new SyncProgress<MoveSnapshot>(s => { lock (phases) phases.Add(s.Phase); if (s.Phase == MovePhase.Paused) paused.TrySetResult(); });
        var run = Engine(target).RunAsync(Plan(d, file), control, progress, TestContext.Current.CancellationToken);
        await paused.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Assert.False(run.IsCompleted);
        control.Resume();
        var summary = await run;
        Assert.Equal(1, summary.Moved);
        Assert.True(target.BytesWritten < 2L * 12 * MiB);
    }

    [Fact]
    public async Task Stop_keeps_what_is_moved_and_deletes_the_unfinished_copy()
    {
        var target = new TestTarget(_drive);
        var d = await Drive(target);
        string first = Local("Videos/one.mp4", 6 * MiB, 80);
        string second = Local("Videos/two.mp4", 5 * MiB, 81);
        string third = Local("Videos/three.mp4", 4 * MiB, 82);
        var control = new MoveControl();
        target.OnWrite = (path, pos, _) => { if (path.Contains(".two.mp4", StringComparison.Ordinal) && pos >= MoveCore.Chunk) control.Stop(); };
        var job = Plan(d, first, second, third);
        var summary = await Engine(target).RunAsync(job, control, null, TestContext.Current.CancellationToken);

        Assert.True(summary.Stopped);
        Assert.Equal(1, summary.Moved);
        Assert.False(File.Exists(first));
        Assert.True(File.Exists(second));
        Assert.True(File.Exists(third));
        Assert.Equal([(MoveWords.ReasonStopped, 2)], summary.Stayed);
        Assert.DoesNotContain(DriveFilesNow(), f => f.Contains(".ark-part", StringComparison.Ordinal));
        Assert.Equal("stopped", _store.Job(job.Id)!.Status);
    }

    [Fact]
    public async Task Bring_back_restores_the_file_checks_it_and_leaves_the_copy()
    {
        var target = new TestTarget(_drive);
        var d = await Drive(target);
        string file = Local("Pictures/cat.png", 3 * MiB, 90);
        string sum = Sha(file);
        await Engine(target).RunAsync(Plan(d, file), new MoveControl(), null, TestContext.Current.CancellationToken);
        var record = Assert.Single(_store.Moved());

        string back = await BringBack.RunAsync(target, record, _store, _audit.Add, TestContext.Current.CancellationToken);
        Assert.Equal(file, back);
        Assert.Equal(sum, Sha(back));
        Assert.Equal(new DateTime(2025, 3, 4, 5, 6, 7, DateTimeKind.Utc), File.GetLastWriteTimeUtc(back));
        Assert.True(Assert.Single(_store.Moved()).BroughtBack);
        Assert.True(File.Exists(OnDrive("Pictures/cat.png")));

        string again = await BringBack.RunAsync(target, record, _store, null, TestContext.Current.CancellationToken);
        Assert.Equal(Path.Combine(_profile, "Pictures", "cat (2).png"), again);
        Assert.Contains(_audit, a => a.Action == "bring-back");
    }

    [Fact]
    public async Task Bring_back_refuses_a_copy_that_does_not_match()
    {
        var target = new TestTarget(_drive);
        var d = await Drive(target);
        string file = Local("Pictures/dog.png", MiB, 91);
        await Engine(target).RunAsync(Plan(d, file), new MoveControl(), null, TestContext.Current.CancellationToken);
        File.WriteAllText(OnDrive("Pictures/dog.png"), "tampered");
        var ex = await Assert.ThrowsAsync<IOException>(() => BringBack.RunAsync(target, _store.Moved()[0], _store, null, TestContext.Current.CancellationToken));
        Assert.Equal(MoveWords.ReasonMismatch, ex.Message);
        Assert.False(File.Exists(file));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_profile, "Pictures")));
    }

    [Fact]
    public async Task The_speed_check_measures_and_cleans_up()
    {
        var target = new TestTarget(_drive);
        var speed = await DriveFiles.ProbeAsync(target, TimeProvider.System, TestContext.Current.CancellationToken, maxBytes: 4L * MiB, maxSeconds: 2);
        Assert.True(speed.WriteBps > 0);
        Assert.True(speed.ReadBps > 0);
        Assert.True(speed.PerFileS >= 0);
        Assert.Empty(Directory.EnumerateFiles(_drive, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task The_marker_is_made_once_and_read_back()
    {
        var target = new TestTarget(_drive);
        var a = await DriveFiles.EnsureMarkerAsync(target, TimeProvider.System, TestContext.Current.CancellationToken);
        var b = await DriveFiles.EnsureMarkerAsync(target, TimeProvider.System, TestContext.Current.CancellationToken);
        Assert.Equal(a.Id, b.Id);
        string text = File.ReadAllText(Path.Combine(_drive, "ARK Cleanup", ".ark-destination"));
        Assert.Contains("\"app\":\"ARK Cleanup\"", text, StringComparison.Ordinal);
        Assert.Contains("\"v\":1", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Relative_paths_follow_the_Windows_rule()
    {
        Assert.Equal("Videos/a.mp4", DriveFiles.Relative(Path.Combine(_profile, "Videos", "a.mp4"), _profile));
        string outside = Path.Combine(_base, "Shared", "x.bin");
        Assert.StartsWith("Other/", DriveFiles.Relative(outside, _profile), StringComparison.Ordinal);
        if (OperatingSystem.IsWindows())
            Assert.Equal("Other/D/Videos/a.mp4", DriveFiles.Relative(@"D:\Videos\a.mp4", @"C:\Users\ada"));
    }

    // ------------------------------------------------------------------------------------------ the guard

    [Fact]
    public async Task The_guard_refuses_public_addresses_before_any_packet()
    {
        await Assert.ThrowsAsync<NotHomeNetworkException>(() => FtpTarget.ConnectAsync(new FtpSettings { Address = IPAddress.Parse("8.8.8.8") }, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<NotHomeNetworkException>(() => HomeGuard.PortOpenAsync(IPAddress.Parse("1.1.1.1"), 445, TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<NotHomeNetworkException>(() => SmbProbe.DialectAsync(IPAddress.Parse("100.64.0.1"), 445, TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<NotHomeNetworkException>(() => HomeGuard.ResolveAsync("0x7f.0.0.1", TestContext.Current.CancellationToken));
        Assert.Equal(IPAddress.Parse("192.168.1.1"), await HomeGuard.ResolveAsync(" 192.168.1.1 ", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_name_must_resolve_only_to_home_addresses()
    {
        var old = HomeGuard.Resolver;
        try
        {
            HomeGuard.Resolver = (h, _) => Task.FromResult(h switch
            {
                "nas.local" => new[] { IPAddress.Parse("192.168.1.20"), IPAddress.Parse("fe80::20") },
                "sneaky.example" => [IPAddress.Parse("192.168.1.20"), IPAddress.Parse("93.184.216.34")],
                _ => [],
            });
            Assert.Equal(IPAddress.Parse("192.168.1.20"), await HomeGuard.ResolveAsync("nas.local", TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<NotHomeNetworkException>(() => HomeGuard.ResolveAsync("sneaky.example", TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<System.Net.Sockets.SocketException>(() => HomeGuard.ResolveAsync("nothing.here", TestContext.Current.CancellationToken));
        }
        finally { HomeGuard.Resolver = old; }
    }

    [Fact]
    public void Typed_addresses()
    {
        Assert.Equal(new DriveAddress(AddressKind.Any, "192.168.1.1", 0, null, ""), DriveAddress.Parse("192.168.1.1"));
        Assert.Equal(new DriveAddress(AddressKind.Any, "router", 0, "usb", ""), DriveAddress.Parse("router/usb"));
        Assert.Equal(new DriveAddress(AddressKind.Smb, "nas", 445, "media", "films"), DriveAddress.Parse("smb://nas/media/films"));
        Assert.Equal(new DriveAddress(AddressKind.Ftp, "192.168.1.1", 2121, null, "usb1/backup"), DriveAddress.Parse("ftp://192.168.1.1:2121/usb1/backup"));
        Assert.Equal(new DriveAddress(AddressKind.Ftp, "192.168.1.1", 21, null, ""), DriveAddress.Parse("ftp://192.168.1.1"));
        Assert.Equal(new DriveAddress(AddressKind.Smb, "router", 445, "USB_Storage", ""), DriveAddress.Parse(@"\\router\USB_Storage"));
        Assert.Equal(new DriveAddress(AddressKind.Ftp, "fe80::1", 21, null, ""), DriveAddress.Parse("ftp://[fe80::1]/"));
        Assert.Null(DriveAddress.Parse(""));
        Assert.Null(DriveAddress.Parse("ftp://user:pw@192.168.1.1/"));      // a password never goes in an address
        Assert.Null(DriveAddress.Parse("https://example.com/"));
        Assert.Equal(@"\\router\usb\a\b", DriveAddress.Parse("smb://router/usb/a/b")!.Unc);
    }

    [Fact]
    public void Policy_limits_destinations()
    {
        var p = ArkCleanupPolicy.Load(new DictionaryPolicySource(new Dictionary<string, object>
        {
            ["AllowFtp"] = 0, ["RequireFtps"] = 1, ["AllowedDestinations"] = new[] { "192.168.1.*", "nas.local" },
        }), EmptyPolicySource.Instance);
        Assert.True(p.Managed);
        Assert.True(p.AllowMoveToDrive);
        Assert.False(p.AllowFtp);
        Assert.True(p.RequireFtps);
        Assert.True(p.AllowsDestination("192.168.1.20", false));
        Assert.True(p.AllowsDestination("NAS.local", false));
        Assert.False(p.AllowsDestination("192.168.2.1", false));
        Assert.False(p.AllowsDestination(null, true));                       // USB drives only with "usb" in the list
        Assert.True((p with { AllowedDestinations = ["usb"] }).AllowsDestination(null, true));
        Assert.True(ArkCleanupPolicy.None.AllowsDestination("10.0.0.5", false));
        Assert.False((ArkCleanupPolicy.None with { AllowMoveToDrive = false }).AllowsDestination(null, true));
        Assert.False(ArkCleanupPolicy.Load(new DictionaryPolicySource(new Dictionary<string, object> { ["AllowMoveToDrive"] = 0 }), EmptyPolicySource.Instance).AllowMoveToDrive);
    }

    [Fact]
    public void The_SMB_negotiate_offers_SMB2()
    {
        var packet = SmbProbe.NegotiateRequest();
        Assert.Equal(packet.Length - 4, (packet[1] << 16) | (packet[2] << 8) | packet[3]);
        Assert.Equal(0xFF, packet[4]);
        Assert.Equal(0x72, packet[8]);
        Assert.Contains("SMB 2.???", System.Text.Encoding.ASCII.GetString(packet), StringComparison.Ordinal);
    }
}

/// <summary>Reports synchronously (Progress&lt;T&gt; posts to a context the test does not pump).</summary>
internal sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}

/// <summary>A folder drive that can go away, fill up, corrupt a chunk, or call back on each write and rename.</summary>
internal sealed class TestTarget(string root, string? fs = "NTFS") : IMoveTarget, IMoveTargetSource
{
    private readonly FolderTarget _inner = new(root, new FixedVolume(fs));
    public Action<string, long, int>? OnWrite { get; set; }
    public Func<string, long, bool>? Corrupt { get; set; }
    public Action<string, string>? OnRename { get; set; }
    /// <summary>What reading this path gives instead of the file (or what it throws); null: the file itself.</summary>
    public Func<string, Stream?>? OnRead { get; set; }
    /// <summary>Called before the size of a path is looked at (the drive may be changed there).</summary>
    public Action<string>? OnSize { get; set; }
    public long Quota { get; set; } = long.MaxValue;
    public bool WasCut { get; set; }
    public int GoneFor { get; set; }
    public int Opens { get; private set; }
    public int Corrupted { get; set; }
    public long BytesWritten => Interlocked.Read(ref _written);
    /// <summary>Bytes written to ARK Cleanup's own small files (marker, index, status file, Read me).</summary>
    public long MetaBytes => Interlocked.Read(ref _meta);
    private long _written, _meta, _used;

    public string? FileSystem => fs;
    public bool CanRewriteInPlace => true;
    public bool IsPlain => false;

    public Task<IMoveTarget> OpenAsync(CancellationToken ct)
    {
        Opens++;
        if (GoneFor > 0) { GoneFor--; throw new DriveGoneException(); }
        return Task.FromResult<IMoveTarget>(this);
    }

    public Task EnsureFolderAsync(string path, CancellationToken ct) => Gone() ?? _inner.EnsureFolderAsync(path, ct);
    public Task<long> SizeAsync(string path, CancellationToken ct)
    {
        if (GoneT<long>() is { } gone) return gone;
        OnSize?.Invoke(path);
        return _inner.SizeAsync(path, ct);
    }
    public async Task<TargetWriter> OpenWriteAsync(string path, long offset, CancellationToken ct)
    {
        if (GoneFor > 0) throw new DriveGoneException();
        return new Writer(this, path, offset, await _inner.OpenWriteAsync(path, offset, ct));
    }
    public Task<Stream> OpenReadAsync(string path, long offset, CancellationToken ct)
    {
        if (GoneT<Stream>() is { } gone) return gone;
        try { return OnRead?.Invoke(path) is { } instead ? Task.FromResult(instead) : _inner.OpenReadAsync(path, offset, ct); }
        catch (IOException ex) { return Task.FromException<Stream>(ex); }
    }
    public async Task<bool> RenameAsync(string from, string to, CancellationToken ct)
    {
        bool ok = await _inner.RenameAsync(from, to, ct);
        if (ok) OnRename?.Invoke(from, to);
        return ok;
    }
    public Task DeleteAsync(string path, CancellationToken ct)
    {
        long size = File.Exists(_inner.Full(path)) ? new FileInfo(_inner.Full(path)).Length : 0;
        Interlocked.Add(ref _used, -size);
        return _inner.DeleteAsync(path, ct);
    }
    public Task<bool> SetModifiedAsync(string path, DateTime utc, CancellationToken ct) => _inner.SetModifiedAsync(path, utc, ct);
    public Task<long> FreeBytesAsync(CancellationToken ct) => Task.FromResult(Quota == long.MaxValue ? -1 : Quota - _used);
    public Task<bool> IsReachableAsync(CancellationToken ct) => Task.FromResult(GoneFor == 0);
    public Task<IReadOnlyList<string>> ListFoldersAsync(string path, CancellationToken ct) => GoneT<IReadOnlyList<string>>() ?? _inner.ListFoldersAsync(path, ct);
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private Task? Gone() => GoneFor > 0 ? Task.FromException(new DriveGoneException()) : null;
    private Task<T>? GoneT<T>() => GoneFor > 0 ? Task.FromException<T>(new DriveGoneException()) : null;

    private sealed class FixedVolume(string? fs) : IVolumeInfo
    {
        public (long Free, long Total, string? FileSystem) Query(string path) => (-1, -1, fs);
    }

    private sealed class Writer(TestTarget t, string path, long offset, TargetWriter inner) : TargetWriter
    {
        private long _pos = offset;
        private readonly bool _meta = path.Contains(".ark-index", StringComparison.Ordinal) || path.Contains(".ark-destination", StringComparison.Ordinal)
                                      || path.Contains(MoveCore.Status, StringComparison.Ordinal) || path.EndsWith("/" + MoveCore.Readme, StringComparison.Ordinal);

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
        {
            t.OnWrite?.Invoke(path, _pos, data.Length);
            if (t.GoneFor > 0) throw new DriveGoneException();
            if (Interlocked.Read(ref t._used) + data.Length > t.Quota) throw new DriveFullException();
            ReadOnlyMemory<byte> bytes = data;
            if (t.Corrupt is not null && _pos % MoveCore.Chunk == 0 && t.Corrupt(path, _pos))
            {
                var copy = data.ToArray();
                copy[0] ^= 0xFF;
                bytes = copy;
            }
            await inner.WriteAsync(bytes, ct);
            _pos += data.Length;
            Interlocked.Add(ref t._written, data.Length);
            Interlocked.Add(ref t._used, data.Length);
            if (_meta) Interlocked.Add(ref t._meta, data.Length);
        }

        public override ValueTask CommitAsync(CancellationToken ct) => inner.CommitAsync(ct);
        public override ValueTask CompleteAsync(long length, CancellationToken ct) => inner.CompleteAsync(length, ct);
        public override ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
