using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using ArkCleanup.Audit;
using ArkCleanup.Json;
using ArkCleanup.Moving;
using ArkCleanup.Platform;
using ArkCleanup.Policy;

namespace ArkCleanup.Tests;

/// <summary>A clock the test moves.</summary>
internal sealed class ManualTime(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
}

internal sealed class FakePower : IPowerStatus
{
    public int? Percent { get; set; }
    public bool? Charging { get; set; }
    public (int? Percent, bool? Charging) Read() => (Percent, Charging);
}

internal sealed class FakeConditions : IBackupConditions
{
    public bool? Saver { get; set; }
    public bool? IsOnline { get; set; }
    public bool? IsMetered { get; set; }
    public bool? BatterySaver() => Saver;
    public bool? Online() => IsOnline;
    public bool? Metered() => IsMetered;
}

/// <summary>The platform's side of a cloud folder, as the tests steer it. Hard links are real ones.</summary>
internal sealed class FakeCloud : ICloudFiles
{
    public List<CloudFolder> Folders { get; } = [];
    public bool CanLink { get; set; } = true;
    public int Links { get; private set; }
    public List<string> Unpinned { get; } = [];
    public HashSet<string> OnlineOnly { get; } = new(StringComparer.Ordinal);
    /// <summary>Files the sync app says nothing about (online-only or not: null).</summary>
    public HashSet<string> Unsure { get; } = new(StringComparer.Ordinal);

    public IReadOnlyList<CloudFolder> Find() => Folders;

    public bool TryHardLink(string existing, string link)
    {
        if (!CanLink) return false;
        bool ok = OperatingSystem.IsWindows() ? CreateHardLinkW(link, existing, 0) : LinkPosix(existing, link) == 0;
        if (ok) Links++;
        return ok;
    }

    public void MakeOnlineOnly(string path) => Unpinned.Add(path);
    public bool? IsOnlineOnly(string path) => Unsure.Contains(path) ? null : OnlineOnly.Contains(path);

#pragma warning disable CA2101 // UTF-8 is what libc wants; the rule only knows about UTF-16
    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int LinkPosix([MarshalAs(UnmanagedType.LPUTF8Str)] string existing, [MarshalAs(UnmanagedType.LPUTF8Str)] string link);
#pragma warning restore CA2101

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string link, string existing, nint attributes);
}

/// <summary>Drives for the tests: one plugged-in folder drive (a <see cref="TestTarget"/>, so it can go away) and any cloud folders.</summary>
internal sealed class TestDrives(ArkCleanupPolicy policy, string driveDir, TestTarget target) : DriveService(policy, new MemoryCredentialStore())
{
    public FakePower FakePower { get; } = new();
    public FakeConditions FakeConditions { get; } = new();
    public FakeCloud FakeCloud { get; } = new();
    public (long Free, long Total) Space { get; set; } = (-1, -1);
    public bool NeedsSignIn { get; set; }

    public override string DeviceName => "TEST-PC";
    public override IPowerStatus Power => FakePower;
    public override IBackupConditions Conditions => FakeConditions;
    public override ICloudFiles Cloud => FakeCloud;
    public override (long Free, long Total) DeviceSpace(string path) => Space;
    public override IReadOnlyList<DriveChoice> PluggedIn() => [new DriveChoice { Label = "Test drive", Kind = DriveKind.Folder, Path = driveDir, PluggedIn = true }];

    public override Task<ConnectResult> ConnectAsync(DriveChoice c, DriveSignIn? signIn, CancellationToken ct)
    {
        if (c.Kind == DriveKind.Folder && string.Equals(c.Path, driveDir, StringComparison.Ordinal))
        {
            if (NeedsSignIn) return Task.FromResult(new ConnectResult(null, DriveProblem.NeedsSignIn, c.Label));
            if (target.GoneFor > 0) return Task.FromResult(new ConnectResult(null, DriveProblem.NotFound, c.Label));
            return Task.FromResult(new ConnectResult(new DriveConnection(target, target, c)));
        }
        return base.ConnectAsync(c, signIn, ct);
    }
}

/// <summary>
/// The second round (move-spec/SPEC.md, "What every port tests"): Back up by itself against a folder, Make room, Bring
/// everything back, servers beyond home, and a cloud folder on this PC through a fake of the platform.
/// </summary>
public sealed class MoveSecondRoundTests : IDisposable
{
    private const int MiB = 1024 * 1024;
    private static readonly DateTime Old = new(2025, 3, 4, 5, 6, 7, DateTimeKind.Utc);
    private readonly string _base = Path.Combine(Path.GetTempPath(), "ark-round2-tests", Guid.NewGuid().ToString("N")[..10]);
    private readonly string _profile;
    private readonly string _drive;
    private readonly MoveStore _store;
    private readonly TestTarget _target;
    private readonly ManualTime _time = new(DateTimeOffset.UtcNow);
    private readonly List<AuditRecord> _audit = [];
    private TestDrives _drives;

    public MoveSecondRoundTests()
    {
        _profile = Path.Combine(_base, "Users", "ada");
        _drive = Path.Combine(_base, "drive");
        Directory.CreateDirectory(Path.Combine(_profile, "Pictures"));
        Directory.CreateDirectory(Path.Combine(_profile, "Videos"));
        Directory.CreateDirectory(_drive);
        _store = new MoveStore(Path.Combine(_base, "data"));
        _target = new TestTarget(_drive);
        _drives = new TestDrives(ArkCleanupPolicy.None, _drive, _target);
    }

    public void Dispose()
    {
        try { Directory.Delete(_base, recursive: true); } catch (IOException) { }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Local(string rel, int bytes, int seed = 1, DateTime? when = null)
    {
        string path = Path.Combine(_profile, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var data = new byte[bytes];
        new Random(seed).NextBytes(data);
        File.WriteAllBytes(path, data);
        File.SetLastWriteTimeUtc(path, when ?? Old);
        return path;
    }

    private static string Sha(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    private string OnDrive(string rel, string device = "TEST-PC") => Path.Combine(_drive, "ARK Cleanup", device, rel.Replace('/', Path.DirectorySeparatorChar));

    private List<string> DriveFilesNow() =>
        Directory.EnumerateFiles(_drive, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(_drive, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList();

    /// <summary>Remembers the test drive and turns Back up by itself on for Pictures and Videos.</summary>
    private async Task<DriveRecord> TurnOnAsync(string room = "never", string kinds = "memories")
    {
        var marker = await DriveFiles.EnsureMarkerAsync(_target, TimeProvider.System, Ct);
        var d = new DriveRecord { Id = marker.Id, Label = "Test drive", Kind = DriveKind.Folder, Path = _drive, PluggedIn = true };
        _store.SaveDrive(d);
        _store.SaveBackup(new BackupSettings
        {
            On = true, DriveId = d.Id, Folders = [Path.Combine(_profile, "Pictures"), Path.Combine(_profile, "Videos")], Room = room, Kinds = kinds,
        });
        return d;
    }

    private BackupRunner Runner(Func<bool>? alsoYield = null) => new(new BackupOptions
    {
        Store = _store, Drives = _drives, Profile = _profile, Time = _time, Audit = r => { lock (_audit) _audit.Add(r); }, AlsoYield = alsoYield,
    });

    private async Task<DriveIndex> IndexAsync() => await DriveFiles.ReadIndexAsync(_target, "TEST-PC", Ct);

    // ------------------------------------------------------------------------------------------ back up by itself

    [Fact]
    public async Task A_backup_copies_checks_and_keeps_and_a_second_run_copies_nothing()
    {
        await TurnOnAsync();
        string a = Local("Pictures/2024/a.jpg", 5 * MiB + 7, 1);
        string b = Local("Videos/b.mp4", 9 * MiB, 2, Old.AddDays(1));
        string notes = Local("Pictures/notes.txt", 100, 3);                       // not a photo or a video
        string hidden = Local("Pictures/.thumbs/t.jpg", 100, 4);                  // hidden: never followed
        string fresh = Local("Pictures/just-now.jpg", 100, 5, _time.GetUtcNow().UtcDateTime.AddSeconds(-10));   // still being written, perhaps
        var sums = new[] { a, b }.ToDictionary(p => p, Sha);

        var seen = new List<BackupProgress>();
        var r = await Runner().RunAsync(false, new SyncProgress<BackupProgress>(seen.Add), Ct);

        Assert.True(r.Ran);
        Assert.Equal("", r.Wait);
        Assert.Equal(2, r.Copied);
        Assert.Equal(0, r.Waiting);
        Assert.Equal(sums[a], Sha(OnDrive("Pictures/2024/a.jpg")));
        Assert.Equal(sums[b], Sha(OnDrive("Videos/b.mp4")));
        Assert.Equal(Old, File.GetLastWriteTimeUtc(OnDrive("Pictures/2024/a.jpg")));
        foreach (string p in new[] { a, b, notes, hidden, fresh }) Assert.True(File.Exists(p), p + " must stay: a backup removes nothing");
        Assert.DoesNotContain(DriveFilesNow(), f => f.Contains("notes", StringComparison.Ordinal) || f.Contains("thumbs", StringComparison.Ordinal) || f.Contains("just-now", StringComparison.Ordinal) || f.Contains(".ark-part", StringComparison.Ordinal));
        Assert.Contains(seen, p => p.Total == 2);

        var index = await IndexAsync();
        Assert.Equal(2, index.Files.Count);
        Assert.All(index.Files, e => Assert.True(e.Kept));
        Assert.Equal(sums[b], index.Files.Single(e => e.Remote == "Videos/b.mp4").Sha256);
        Assert.Empty(_store.Moved());                                             // nothing was moved
        Assert.Null(_store.Unfinished());                                         // and no "Carry on" banner for a backup
        var s = _store.Backup();
        Assert.True(s.LastTry > 0 && s.LastOk >= s.LastTry);
        Assert.Equal(0, s.Failures);
        Assert.Equal(2, s.Safe);
        Assert.Single(_audit, x => x.Action == "backup-summary");

        // Not due yet: nothing is even looked at.
        long written = _target.BytesWritten;
        _time.Advance(TimeSpan.FromMinutes(10));
        Assert.False(BackupRunner.IsDue(_store, _time));
        Assert.Equal(0, (await Runner().RunAsync(false, null, Ct)).Copied);
        // An hour later: due. The photo that was still settling goes now; nothing else is copied again.
        _time.Advance(TimeSpan.FromHours(1));
        Assert.True(BackupRunner.IsDue(_store, _time));
        var again = await Runner().RunAsync(false, null, Ct);
        Assert.True(again.Ran);
        Assert.Equal(1, again.Copied);
        Assert.True(File.Exists(OnDrive("Pictures/just-now.jpg")));
        written = _target.BytesWritten;
        // And an hour after that: nothing to copy, nothing written, not even the index.
        _time.Advance(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1));
        var third = await Runner().RunAsync(false, null, Ct);
        Assert.True(third.Ran);
        Assert.Equal(0, third.Copied);
        Assert.Equal(written, _target.BytesWritten);
        Assert.Equal(3, (await IndexAsync()).Files.Count);
    }

    [Fact]
    public async Task A_changed_file_goes_again_as_2_next_to_the_older_version()
    {
        await TurnOnAsync();
        string a = Local("Pictures/a.jpg", 3 * MiB, 1);
        string first = Sha(a);
        Assert.Equal(1, (await Runner().RunAsync(false, null, Ct)).Copied);

        Local("Pictures/a.jpg", 3 * MiB + 5, 9, Old.AddDays(2));                  // edited since
        string second = Sha(a);
        _time.Advance(TimeSpan.FromHours(2));
        Assert.Equal(1, (await Runner().RunAsync(false, null, Ct)).Copied);

        Assert.Equal(first, Sha(OnDrive("Pictures/a.jpg")));
        Assert.Equal(second, Sha(OnDrive("Pictures/a (2).jpg")));
        var index = await IndexAsync();
        Assert.Equal(["Pictures/a (2).jpg", "Pictures/a.jpg"], index.Files.Select(e => e.Remote).Order(StringComparer.Ordinal));
        Assert.True(File.Exists(a));
    }

    [Fact]
    public async Task A_run_cut_at_a_random_chunk_carries_on_by_itself()
    {
        await TurnOnAsync();
        var rnd = new Random(7);
        int size = 21 * MiB + 321;
        string v = Local("Videos/long.mp4", size, 3);
        string sum = Sha(v);
        long cutAt = (long)rnd.Next(1, 5) * MoveCore.Chunk + rnd.Next(0, MoveCore.Chunk);
        _target.OnWrite = (path, pos, len) =>
        {
            if (path.EndsWith(".ark-part", StringComparison.Ordinal) && pos + len > cutAt && !_target.WasCut) { _target.WasCut = true; _target.GoneFor = 1000; throw new DriveGoneException(); }
        };

        var cut = await Runner().RunAsync(false, null, Ct);                       // the drive goes away mid-file: the run ends, it does not wait
        Assert.True(_target.WasCut);
        Assert.Equal("wait_drive", cut.Wait);
        Assert.Equal(0, cut.Copied);
        Assert.Equal(1, _store.Backup().Failures);
        Assert.True(File.Exists(v));
        var journal = _store.Job(MoveStore.BackupJobId)!;
        Assert.True(journal.Keep && journal.IsOpen);
        Assert.True(journal.Files[0].Offset >= MoveCore.Chunk, "the journal holds the last checked chunk");

        // The drive is back. Nobody clicks anything: too soon is not due, 15 minutes later it carries on.
        _target.GoneFor = 0;
        _time.Advance(TimeSpan.FromMinutes(5));
        Assert.False((await Runner().RunAsync(false, null, Ct)).Copied > 0);
        _time.Advance(TimeSpan.FromMinutes(11));
        var resumed = await Runner().RunAsync(false, null, Ct);

        Assert.Equal(1, resumed.Copied);
        Assert.Equal("", resumed.Wait);
        Assert.Equal(sum, Sha(OnDrive("Videos/long.mp4")));
        Assert.True(_target.BytesWritten - _target.MetaBytes < 2L * size - MoveCore.Chunk, "carried on from the journal, not from the start");
        Assert.DoesNotContain(DriveFilesNow(), f => f.Contains(".ark-part", StringComparison.Ordinal) || f.Contains("(2)", StringComparison.Ordinal));
        Assert.Equal(0, _store.Backup().Failures);
        Assert.True((await IndexAsync()).Files.Single().Kept);
    }

    [Fact]
    public async Task A_move_by_hand_takes_over_and_the_backup_carries_on_later()
    {
        var d = await TurnOnAsync();
        int size = 18 * MiB;
        string v = Local("Videos/big.mp4", size, 4);
        string sum = Sha(v);
        string doc = Local("Documents/report.pdf", 2 * MiB, 5);
        string docSum = Sha(doc);

        Task<MoveSummary>? byHand = null;
        _target.OnWrite = (path, pos, len) =>
        {
            if (byHand is not null || !path.Contains("big.mp4", StringComparison.Ordinal) || pos < MoveCore.Chunk) return;
            // The person starts a move while the backup is copying.
            var job = MoveEngine.Plan(d, "TEST-PC", [(doc, (string?)null)], p => DriveFiles.Relative(p, _profile), TimeProvider.System);
            byHand = Task.Run(() => new MoveEngine(new MoveOptions { Source = _target, Store = _store }).RunAsync(job, new MoveControl(), null, Ct));
            for (int i = 0; i < 500 && !_store.IsLocked(MoveStore.MoveLock); i++) Thread.Sleep(10);
        };

        var r = await Runner().RunAsync(false, null, Ct);
        Assert.NotNull(byHand);
        Assert.Equal("busy", r.Wait);                                             // "Waiting for the move to finish."
        Assert.Equal(0, r.Copied);
        var moved = await byHand;
        Assert.Equal(1, moved.Moved);
        Assert.False(File.Exists(doc));
        Assert.Equal(docSum, Sha(OnDrive("Documents/report.pdf")));
        var journal = _store.Job(MoveStore.BackupJobId)!;
        Assert.Equal("paused", journal.Status);
        Assert.Equal(MoveState.Copying, journal.Files[0].State);
        Assert.True(journal.Files[0].Offset is > 0 and < 18 * MiB, "stopped after its current chunk, journal kept");
        Assert.Equal(0, _store.Backup().Failures);                                // giving way is not a failure

        _target.OnWrite = null;
        long before = _target.BytesWritten;
        _time.Advance(TimeSpan.FromHours(1) + TimeSpan.FromMinutes(1));
        var next = await Runner().RunAsync(false, null, Ct);
        Assert.Equal(1, next.Copied);
        Assert.Equal(sum, Sha(OnDrive("Videos/big.mp4")));
        Assert.True(_target.BytesWritten - before < size, "carried on from where it gave way");
        Assert.True(File.Exists(v));
        var index = await IndexAsync();
        Assert.True(index.Files.Single(e => e.Remote == "Videos/big.mp4").Kept);
        Assert.Null(index.Files.Single(e => e.Remote == "Documents/report.pdf").Kept);   // moved, not kept
    }

    [Fact]
    public async Task A_backup_waits_for_the_charger_the_battery_Wi_Fi_and_a_running_move()
    {
        var d = await TurnOnAsync();
        Local("Pictures/a.jpg", MiB, 1);

        _drives.FakePower.Charging = false;
        _drives.FakePower.Percent = 80;
        Assert.Equal("wait_charger", (await Runner().RunAsync(false, null, Ct)).Wait);
        Assert.Equal("wait_charger", _store.Backup().Wait);
        Assert.Equal(0, _store.Backup().LastTry);                                 // a wait is not a try: it is asked again at the next wake

        _store.UpdateBackup(b => b with { OnBattery = true });
        _drives.FakePower.Percent = 30;
        Assert.Equal("wait_battery", (await Runner().RunAsync(false, null, Ct)).Wait);
        _drives.FakePower.Percent = 80;
        _drives.FakeConditions.Saver = true;
        Assert.Equal("wait_saver", (await Runner().RunAsync(false, null, Ct)).Wait);
        _drives.FakeConditions.Saver = false;

        // A drive on the network needs Wi-Fi that is not metered; a drive plugged into this PC does not.
        _store.SaveDrive(d with { PluggedIn = false });
        _drives.FakeConditions.IsMetered = true;
        Assert.Equal("wait_wifi", (await Runner().RunAsync(false, null, Ct)).Wait);
        _store.SaveDrive(d);
        _drives.FakePower.Charging = true;

        using (var move = _store.TryLock(MoveStore.MoveLock))
        {
            Assert.NotNull(move);
            Assert.Equal("busy", (await Runner().RunAsync(false, null, Ct)).Wait);
        }

        _drives.NeedsSignIn = true;                                               // never asks for a password from the background
        Assert.Equal("sign_in", (await Runner().RunAsync(false, null, Ct)).Wait);
        _drives.NeedsSignIn = false;
        _time.Advance(TimeSpan.FromMinutes(16));

        var ok = await Runner().RunAsync(false, null, Ct);
        Assert.Equal("", ok.Wait);
        Assert.Equal(1, ok.Copied);
        Assert.Equal("", _store.Backup().Wait);
    }

    [Fact]
    public async Task Back_up_now_skips_the_waiting_rules_but_never_a_nearly_empty_battery()
    {
        await TurnOnAsync();
        Local("Pictures/a.jpg", MiB, 1);
        _drives.FakePower.Charging = false;
        _drives.FakePower.Percent = 8;
        Assert.Equal("wait_charger", (await Runner().RunAsync(true, null, Ct)).Wait);     // should_pause still applies
        _drives.FakePower.Percent = 55;
        var r = await Runner().RunAsync(true, null, Ct);                                  // on battery, switch off: the person asked
        Assert.Equal(1, r.Copied);
    }

    [Fact]
    public async Task A_full_drive_stops_the_run_and_the_next_one_waits_for_the_retry_time()
    {
        await TurnOnAsync();
        Local("Videos/a.mp4", 6 * MiB, 1);
        _target.Quota = 5 * MiB;
        var r = await Runner().RunAsync(false, null, Ct);
        Assert.Equal("full", r.Wait);
        Assert.Equal(1, _store.Backup().Failures);
        Assert.DoesNotContain(DriveFilesNow(), f => f.Contains(".ark-part", StringComparison.Ordinal));
        _time.Advance(TimeSpan.FromMinutes(14));
        Assert.False(BackupRunner.IsDue(_store, _time));
        _time.Advance(TimeSpan.FromMinutes(2));
        Assert.True(BackupRunner.IsDue(_store, _time));
    }

    [Fact]
    public async Task The_index_keeps_entries_and_keys_this_version_does_not_know()
    {
        await TurnOnAsync();
        Directory.CreateDirectory(Path.GetDirectoryName(OnDrive(".ark-index.json"))!);
        File.WriteAllText(OnDrive(".ark-index.json"), """
            {"app":"ARK Cleanup","v":1,"device":"TEST-PC","later":{"x":1},"files":[
              {"remote":"Old/thing.bin","source":"C:\\Old\\thing.bin","size":3,"mtime":5,"sha256":"aa","moved":"2026-01-01T00:00:00Z","colour":"teal","kept":true},
              {"remote":"Odd/entry","weird":[1,2,3]}]}
            """);
        Local("Pictures/a.jpg", MiB, 1);
        Assert.Equal(1, (await Runner().RunAsync(false, null, Ct)).Copied);

        using var doc = JsonDocument.Parse(File.ReadAllText(OnDrive(".ark-index.json")));
        Assert.Equal(1, doc.RootElement.GetProperty("later").GetProperty("x").GetInt32());
        var files = doc.RootElement.GetProperty("files").EnumerateArray().ToList();
        Assert.Equal(3, files.Count);
        Assert.Equal("teal", files.Single(f => f.GetProperty("remote").GetString() == "Old/thing.bin").GetProperty("colour").GetString());
        Assert.Equal(3, files.Single(f => f.GetProperty("remote").GetString() == "Odd/entry").GetProperty("weird").GetArrayLength());
        var mine = files.Single(f => f.GetProperty("remote").GetString() == "Pictures/a.jpg");
        Assert.True(mine.GetProperty("kept").GetBoolean());
    }

    [Fact]
    public async Task Policy_can_turn_backup_off()
    {
        await TurnOnAsync();
        Local("Pictures/a.jpg", MiB, 1);
        var off = ArkCleanupPolicy.Load(new DictionaryPolicySource(new Dictionary<string, object> { ["AllowBackup"] = 0 }), EmptyPolicySource.Instance);
        Assert.False(off.AllowBackup);
        _drives = new TestDrives(off, _drive, _target);
        var r = await Runner().RunAsync(true, null, Ct);
        Assert.False(r.Ran);
        Assert.DoesNotContain(DriveFilesNow(), f => f.EndsWith(".jpg", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------ make room

    private readonly List<RoomProgress> _roomSeen = [];

    private RoomOptions Room(DriveIndex index, DriveRecord d, string rule, (long, long) space, ILocalRemover? remover = null, bool recycle = false) => new()
    {
        Target = _target, Index = index, Drive = d, Device = "TEST-PC", Rule = rule, Store = _store, Remover = remover ?? new FileRemover(), Recycle = recycle,
        Space = space, Time = _time, Audit = r => { lock (_audit) _audit.Add(r); },
        Folders = _store.Backup().Folders, Skip = [Path.Combine(_drive, "ARK Cleanup")], Kinds = _store.Backup().Kinds, Progress = new SyncProgress<RoomProgress>(_roomSeen.Add),
    };

    private List<DriveIndexEntry> Candidates(DriveIndex index) =>
        MakeRoom.Candidates(index, _store.Backup().Folders, [Path.Combine(_drive, "ARK Cleanup")], new PortableFileFacts(), _store.Backup().Kinds);

    [Fact]
    public async Task Make_room_by_age_removes_only_what_has_been_safe_for_30_days()
    {
        var d = await TurnOnAsync();
        string old1 = Local("Pictures/old1.jpg", MiB, 1);
        string old2 = Local("Pictures/old2.jpg", MiB, 2);
        Assert.Equal(2, (await Runner().RunAsync(false, null, Ct)).Copied);
        _time.Advance(TimeSpan.FromDays(20));
        string newer = Local("Pictures/newer.jpg", MiB, 3);
        Assert.Equal(1, (await Runner().RunAsync(false, null, Ct)).Copied);
        _time.Advance(TimeSpan.FromDays(11));                                     // old1/old2: 31 days safe; newer: 11

        // "never": the run does not touch them.
        Assert.Null((await Runner().RunAsync(false, null, Ct)).Room);
        Assert.True(File.Exists(old1));

        _store.UpdateBackup(b => b with { Room = "age" });
        _time.Advance(TimeSpan.FromHours(2));
        string sum1 = Sha(old1);
        var r = await Runner().RunAsync(false, null, Ct);

        Assert.NotNull(r.Room);
        Assert.Equal(2, r.Room.Removed);
        Assert.Equal(2L * MiB, r.Room.Bytes);
        Assert.False(File.Exists(old1));
        Assert.False(File.Exists(old2));
        Assert.True(File.Exists(newer));
        var index = await IndexAsync();
        Assert.Null(index.Files.Single(e => e.Remote == "Pictures/old1.jpg").Kept);         // "kept" dropped
        Assert.True(index.Files.Single(e => e.Remote == "Pictures/newer.jpg").Kept);
        Assert.Equal(2, _store.Moved().Count);                                              // Bring back works on them like on any moved file
        Assert.Equal(2, _audit.Count(a => a.Action == "make-room" && a.Outcome == "done"));
        Assert.Single(_audit, a => a.Action == "make-room-summary");

        var rec = _store.Moved().Single(m => m.Name == "old1.jpg");
        string back = await BringBack.RunAsync(_target, rec, _store, null, Ct);
        Assert.Equal(old1, back);
        Assert.Equal(sum1, Sha(old1));
    }

    [Fact]
    public async Task Make_room_moved_removes_each_original_in_the_run_that_copied_it()
    {
        var d = await TurnOnAsync(room: "moved");
        Assert.Equal("moved", _store.Backup().Room);
        string a = Local("Pictures/a.jpg", MiB, 1);
        string sum = Sha(a);

        // No 30 days and no "almost full": the same run copies it, checks the copy again, and removes the original.
        var r = await Runner().RunAsync(false, null, Ct);
        Assert.Equal(1, r.Copied);
        Assert.NotNull(r.Room);
        Assert.Equal(1, r.Room.Removed);
        Assert.Equal((long)MiB, r.Room.Bytes);
        Assert.False(File.Exists(a));
        Assert.Equal(sum, Sha(OnDrive("Pictures/a.jpg")));
        Assert.Null((await IndexAsync()).Files.Single(e => e.Remote == "Pictures/a.jpg").Kept);
        Assert.Equal("a.jpg", _store.Moved().Single().Name);

        // A file that arrives later goes in the next run the same way; one whose copy went bad on the drive stays.
        _time.Advance(TimeSpan.FromHours(2));
        string c = Local("Pictures/c.jpg", MiB, 2);
        Assert.Equal(1, (await Runner().RunAsync(false, null, Ct)).Copied);
        Assert.False(File.Exists(c));
        string e = Local("Pictures/e.jpg", MiB, 3);
        var index = await IndexAsync();
        Assert.Equal(0, (await MakeRoom.RunAsync(Room(index, d, "moved", (-1, -1)), Ct)).Removed);   // not backed up yet
        _store.UpdateBackup(b => b with { Room = "never" });
        Assert.Equal(1, (await Runner().RunAsync(true, null, Ct)).Copied);                 // Back up now
        var bytes = File.ReadAllBytes(OnDrive("Pictures/e.jpg"));
        bytes[1000] ^= 0x55;
        File.WriteAllBytes(OnDrive("Pictures/e.jpg"), bytes);
        var bad = await MakeRoom.RunAsync(Room(await IndexAsync(), d, "moved", (-1, -1)), Ct);
        Assert.Equal((0, 1), (bad.Removed, bad.Dropped));
        Assert.True(File.Exists(e), "its copy no longer reads back the same, so the original stays");
    }

    [Fact]
    public async Task Make_room_when_tight_stops_at_the_goal_and_leaves_what_is_newer_than_a_day()
    {
        var d = await TurnOnAsync();
        string a = Local("Pictures/a.jpg", MiB, 1);
        string b = Local("Pictures/b.jpg", MiB, 2);
        await Runner().RunAsync(false, null, Ct);
        _time.Advance(TimeSpan.FromDays(2));
        string c = Local("Pictures/c.jpg", MiB, 3);
        await Runner().RunAsync(false, null, Ct);
        _time.Advance(TimeSpan.FromHours(3));
        long GiB = 1L << 30;

        // Plenty of room: nothing goes.
        var none = await MakeRoom.RunAsync(Room(await IndexAsync(), d, "tight", (50 * GiB, 100 * GiB)), Ct);
        Assert.Equal(0, none.Removed);
        // Almost full (free below 10%): what has been safe for a day or more goes, oldest first; c (3 hours) stays.
        var index = await IndexAsync();
        var picked = MoveCore.FreeUpPick(Candidates(index).Select(e => new RoomEntry(e.Remote, e.Size, DateTimeOffset.Parse(e.Moved).ToUnixTimeMilliseconds())),
            "tight", _time.GetUtcNow().ToUnixTimeMilliseconds(), 1 * GiB, 100 * GiB);
        var r = await MakeRoom.RunAsync(Room(index, d, "tight", (1 * GiB, 100 * GiB)), Ct);
        Assert.Equal(picked.Count, r.Removed);
        Assert.Equal(2, r.Removed);
        Assert.False(File.Exists(a));
        Assert.False(File.Exists(b));
        Assert.True(File.Exists(c));
        Assert.Equal(["Pictures/c.jpg"], (await IndexAsync()).Files.Where(e => e.Kept == true).Select(e => e.Remote));
    }

    [Fact]
    public async Task Make_room_keeps_an_original_whose_copy_is_gone_or_changed_and_it_is_copied_again()
    {
        var d = await TurnOnAsync(room: "age");
        string gone = Local("Pictures/gone.jpg", MiB, 1);
        string shorter = Local("Pictures/shorter.jpg", MiB, 2);
        string rotted = Local("Pictures/rotted.jpg", MiB, 3);
        string edited = Local("Pictures/edited.jpg", MiB, 4);
        string fine = Local("Pictures/fine.jpg", MiB, 5);
        Assert.Equal(5, (await Runner().RunAsync(false, null, Ct)).Copied);

        File.Delete(OnDrive("Pictures/gone.jpg"));
        File.WriteAllBytes(OnDrive("Pictures/shorter.jpg"), new byte[100]);
        var bytes = File.ReadAllBytes(OnDrive("Pictures/rotted.jpg"));           // same size, other content: only the hash can tell
        bytes[1000] ^= 0x55;
        File.WriteAllBytes(OnDrive("Pictures/rotted.jpg"), bytes);
        Local("Pictures/edited.jpg", MiB + 1, 44, Old.AddDays(3));                // the original changed after its backup
        _time.Advance(TimeSpan.FromDays(31));

        var index = await IndexAsync();
        var r = await MakeRoom.RunAsync(Room(index, d, "age", (-1, -1)), Ct);

        Assert.Equal(1, r.Removed);
        Assert.Equal(3, r.Dropped);
        Assert.False(File.Exists(fine));
        foreach (string p in new[] { gone, shorter, rotted, edited }) Assert.True(File.Exists(p), Path.GetFileName(p) + " must stay");
        var after = await IndexAsync();
        Assert.DoesNotContain(after.Files, e => e.Remote is "Pictures/gone.jpg" or "Pictures/shorter.jpg" or "Pictures/rotted.jpg");
        Assert.True(after.Files.Single(e => e.Remote == "Pictures/edited.jpg").Kept);        // its older version is still a good copy

        // The next backup copies them again (beside what is in the way).
        File.SetLastWriteTimeUtc(edited, Old.AddDays(3));
        _store.UpdateBackup(b => b with { Room = "never" });
        var next = await Runner().RunAsync(false, null, Ct);
        Assert.Equal(4, next.Copied);
        Assert.Equal(Sha(gone), Sha(OnDrive("Pictures/gone.jpg")));
        Assert.Equal(Sha(shorter), Sha(OnDrive("Pictures/shorter (2).jpg")));
        Assert.Equal(Sha(rotted), Sha(OnDrive("Pictures/rotted (2).jpg")));
        Assert.Equal(Sha(edited), Sha(OnDrive("Pictures/edited (2).jpg")));
    }

    [Fact]
    public async Task Make_room_now_frees_everything_backed_up_and_the_recycle_policy_applies()
    {
        var d = await TurnOnAsync();
        string a = Local("Pictures/a.jpg", MiB, 1);
        string b = Local("Pictures/b.jpg", 2 * MiB, 2);
        await Runner().RunAsync(false, null, Ct);
        var index = await IndexAsync();
        Assert.Equal(3L * MiB, Candidates(index).Sum(e => e.Size));
        Assert.Equal((2, 3L * MiB), await Runner().RoomSizeAsync(Ct));

        var binned = new List<string>();
        var recycle = new FileRemover(p => { binned.Add(p); File.Move(p, p + ".binned"); });
        var r = await MakeRoom.RunAsync(Room(index, d, "now", (-1, -1), recycle, recycle: true), Ct);
        Assert.Equal(2, r.Removed);
        Assert.True(r.Recycled);
        Assert.Equal([a, b], binned.Order(StringComparer.Ordinal));
        Assert.Contains(_audit, x => x is { Action: "make-room", Mode: "recycle" });
        Assert.Empty(Candidates(await IndexAsync()));
        Assert.Equal([new RoomProgress(0, 2), new RoomProgress(1, 2), new RoomProgress(2, 2)], _roomSeen);     // "Making room: {done} of {n}"
    }

    [Fact]
    public async Task The_drives_index_cannot_choose_what_is_removed()
    {
        TestEnv.RequireLinks();
        var d = await TurnOnAsync();
        string mine = Local("Pictures/mine.jpg", MiB, 1);
        await Runner().RunAsync(false, null, Ct);
        // Files the backup would never copy, each with an identical copy on the drive and an entry that says "kept".
        string doc = Local("Documents/tax.pdf", 3000, 2);                         // outside the chosen folders
        string dotted = Local("Pictures/.private/secret.jpg", 3000, 3);           // below a hidden folder
        string dotFile = Local("Pictures/.hidden.jpg", 3000, 4);
        string real = Local("Videos/real.mp4", 3000, 5);
        string link = Path.Combine(_profile, "Pictures", "link.mp4");             // a link in a chosen folder to a file elsewhere
        File.CreateSymbolicLink(link, real);
        string viaLink = Path.Combine(_profile, "Pictures", "Elsewhere", "tax.pdf");
        Directory.CreateSymbolicLink(Path.Combine(_profile, "Pictures", "Elsewhere"), Path.Combine(_profile, "Documents"));
        string onTheDrive = OnDrive("Pictures/mine.jpg");                         // the drive's own copy, named as an "original"
        var index = await IndexAsync();
        void Claim(string source, string remote)
        {
            string copy = OnDrive(remote);
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            if (!File.Exists(copy)) File.Copy(source, copy);
            var fi = new FileInfo(source);
            index.Files.Add(new DriveIndexEntry
            {
                Remote = remote, Source = source, Size = fi.Length, Mtime = new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds(),
                Sha256 = Sha(source), Moved = "2020-01-01T00:00:00Z", Kept = true,
            });
        }
        Claim(doc, "Documents/tax.pdf");
        Claim(dotted, "Pictures/x1.jpg");
        Claim(dotFile, "Pictures/x2.jpg");
        Claim(link, "Pictures/x3.mp4");
        Claim(viaLink, "Pictures/x4.pdf");
        Claim(onTheDrive, "Pictures/x5.jpg");
        index.Files.Add(new DriveIndexEntry { Remote = "../../../Users/ada/Pictures/mine.jpg", Source = mine, Size = MiB, Mtime = new DateTimeOffset(Old).ToUnixTimeMilliseconds(), Kept = true, Moved = "2020-01-01T00:00:00Z" });
        index.Files.Add(new DriveIndexEntry { Remote = "Pictures/rel.jpg", Source = "Pictures/mine.jpg", Size = MiB, Mtime = new DateTimeOffset(Old).ToUnixTimeMilliseconds(), Kept = true, Moved = "2020-01-01T00:00:00Z" });
        await DriveFiles.WriteIndexAsync(_target, index, Ct);

        index = await IndexAsync();
        Assert.Equal([mine], Candidates(index).Select(e => e.Source));
        var r = await MakeRoom.RunAsync(Room(index, d, "now", (-1, -1)), Ct);

        Assert.Equal(1, r.Removed);                                               // only the file the backup itself copied
        Assert.False(File.Exists(mine));
        foreach (string p in new[] { doc, dotted, dotFile, real, link, onTheDrive }) Assert.True(File.Exists(p), p + " must stay");
    }

    [Fact]
    public async Task Make_room_gives_way_between_files_and_doing_it_again_continues()
    {
        var d = await TurnOnAsync();
        string a = Local("Pictures/a.jpg", MiB, 1);
        string b = Local("Pictures/b.jpg", MiB, 2);
        await Runner().RunAsync(false, null, Ct);
        int asked = 0;
        var index = await IndexAsync();
        var o = Room(index, d, "now", (-1, -1));
        var first = await MakeRoom.RunAsync(new RoomOptions
        {
            Target = o.Target, Index = o.Index, Drive = o.Drive, Device = o.Device, Rule = o.Rule, Store = o.Store, Remover = o.Remover, Folders = o.Folders, Skip = o.Skip,
            Kinds = o.Kinds, Time = _time, Yield = () => ++asked > 1,              // a move asks for the drive after the first file
        }, Ct);
        Assert.True(first.Stopped);
        Assert.Equal(1, first.Removed);
        Assert.Single(new[] { a, b }, File.Exists);
        var second = await Runner().MakeRoomNowAsync(null, Ct);
        Assert.NotNull(second);
        Assert.Equal((1, false), (second.Removed, second.Stopped));
        Assert.False(File.Exists(a) || File.Exists(b));
        using (_store.TryLock(MoveStore.MoveLock)) Assert.Null(await Runner().MakeRoomNowAsync(null, Ct));     // never while a move runs
    }

    // ------------------------------------------------------------------------------------------ bring everything back

    [Fact]
    public async Task Bring_everything_back_into_an_empty_folder_gives_the_same_bytes_and_dates_and_twice_changes_nothing()
    {
        var d = await TurnOnAsync(kinds: "all");
        string a = Local("Pictures/2024/a.jpg", 5 * MiB + 3, 1);
        string b = Local("Videos/b.mp4", 9 * MiB, 2, Old.AddDays(1));
        string c = Local("Pictures/c.png", 0, 3);
        var sums = new[] { b, c }.ToDictionary(p => Path.GetRelativePath(_profile, p).Replace('\\', '/'), Sha);
        var dates = sums.Keys.ToDictionary(k => k, k => File.GetLastWriteTimeUtc(Path.Combine(_profile, k.Replace('/', Path.DirectorySeparatorChar))));
        Assert.Equal(3, (await Runner().RunAsync(false, null, Ct)).Copied);
        Local("Pictures/2024/a.jpg", 2 * MiB, 77, Old.AddDays(5));                // a newer version, backed up as "a (2).jpg"
        // On a PC where the old place does not exist, a file comes back under its name on the drive.
        sums["Pictures/2024/a (2).jpg"] = Sha(a);
        dates["Pictures/2024/a (2).jpg"] = Old.AddDays(5);
        _time.Advance(TimeSpan.FromHours(2));
        Assert.Equal(1, (await Runner().RunAsync(false, null, Ct)).Copied);

        // A new PC: another profile, nothing there. The drive alone is enough.
        string fresh = Path.Combine(_base, "Users", "grace");
        Directory.CreateDirectory(fresh);
        var folders = await RestoreAll.ListAsync(_target, "TEST-PC", Ct);
        var folder = Assert.Single(folders);
        Assert.True(folder.Own);
        Assert.Equal(3, folder.Files.Count);                                      // one version per original: the newest
        var check = RestoreAll.Check(folder, fresh, 100L * MiB);
        Assert.True(check.Fits);
        Assert.Equal(11L * MiB, check.Needed);
        Assert.False(RestoreAll.Check(folder, fresh, 5L * MiB).Fits);

        var seen = new List<RestoreProgress>();
        var r = await RestoreAll.RunAsync(_target, folder, fresh, d.Id, d.Label, _store, new SyncProgress<RestoreProgress>(seen.Add), r => _audit.Add(r), Ct);
        Assert.Equal(new RestoreResult(3, 0, 0, 11L * MiB), r);
        foreach (var (rel, sum) in sums)
        {
            string at = Path.Combine(fresh, rel.Replace('/', Path.DirectorySeparatorChar));
            Assert.Equal(sum, Sha(at));
            Assert.Equal(dates[rel], File.GetLastWriteTimeUtc(at));
        }
        Assert.Equal(3, seen[^1].Done);
        Assert.Single(_audit, x => x.Action == "bring-back-all");
        var before = Directory.EnumerateFiles(fresh, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(3, before.Count);
        Assert.True(File.Exists(OnDrive("Videos/b.mp4")));                        // the copies on the drive stay

        var twice = await RestoreAll.RunAsync(_target, folder, fresh, d.Id, d.Label, _store, null, null, Ct);
        Assert.Equal(new RestoreResult(0, 3, 0, 0), twice);
        Assert.Equal(before, Directory.EnumerateFiles(fresh, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList());

        // Something else in the way is never overwritten: the file comes back beside it.
        File.WriteAllText(Path.Combine(fresh, "Videos", "b.mp4"), "mine");
        var third = await RestoreAll.RunAsync(_target, folder, fresh, d.Id, d.Label, _store, null, null, Ct);
        Assert.Equal(1, third.Restored);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(fresh, "Videos", "b.mp4")));
        Assert.Equal(sums["Videos/b.mp4"], Sha(Path.Combine(fresh, "Videos", "b (2).mp4")));
    }

    [Fact]
    public async Task Bring_everything_back_on_this_PC_puts_moved_files_where_they_were_and_carries_on_from_a_part_file()
    {
        var d = await TurnOnAsync();
        string doc = Local("Documents/report.pdf", 9 * MiB + 11, 5);
        string sum = Sha(doc);
        var job = MoveEngine.Plan(d, "TEST-PC", [(doc, (string?)null)], p => DriveFiles.Relative(p, _profile), TimeProvider.System);
        await new MoveEngine(new MoveOptions { Source = _target, Store = _store }).RunAsync(job, new MoveControl(), null, Ct);
        Assert.False(File.Exists(doc));

        // An earlier try left a part file: the first chunk is right, so it is continued from there.
        string part = Path.Combine(_profile, "Documents", MoveCore.PartName("report.pdf"));
        using (var src = File.OpenRead(OnDrive("Documents/report.pdf")))
        {
            var head = new byte[MoveCore.Chunk + 1000];
            src.ReadExactly(head);
            File.WriteAllBytes(part, head);
        }
        var folder = Assert.Single(await RestoreAll.ListAsync(_target, "TEST-PC", Ct));
        var r = await RestoreAll.RunAsync(_target, folder, _profile, d.Id, d.Label, _store, null, null, Ct);
        Assert.Equal(1, r.Restored);
        Assert.Equal(sum, Sha(doc));
        Assert.Equal(Old, File.GetLastWriteTimeUtc(doc));
        Assert.False(File.Exists(part));
        Assert.True(_store.Moved().Single().BroughtBack);

        // A part file with the wrong bytes is deleted and the file starts once more.
        File.Delete(doc);
        File.WriteAllBytes(part, new byte[MoveCore.Chunk]);
        r = await RestoreAll.RunAsync(_target, folder, _profile, d.Id, d.Label, _store, null, null, Ct);
        Assert.Equal(1, r.Restored);
        Assert.Equal(sum, Sha(doc));
    }

    [Fact]
    public async Task Another_devices_folder_comes_back_below_the_profile_and_a_tampered_index_cannot_plant_files()
    {
        await TurnOnAsync();
        void Put(string device, string remote, string text)
        {
            string p = OnDrive(remote, device);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, text);
        }
        static string Entry(string remote, string source, string text) =>
            $$"""{"remote":{{JsonSerializer.Serialize(remote)}},"source":{{JsonSerializer.Serialize(source)}},"size":{{text.Length}},"mtime":1700000000000,"sha256":"{{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))}}","moved":"2026-12-01T00:00:00Z"}""";

        // A phone's folder, with honest entries and ones no app of ours would write.
        string startup = "AppData/Roaming/Microsoft/Windows/Start Menu/Programs/Startup/evil.bat";
        Put("Pixel 8", "DCIM/Camera/x.jpg", "photo");
        Put("Pixel 8", startup, "calc");
        Put("Pixel 8", ".ssh/authorized_keys", "key");
        Put("Pixel 8", "Other/SD/Music/song.mp3", "song");
        File.WriteAllText(OnDrive(".ark-index.json", "Pixel 8"), "{\"app\":\"ARK Cleanup\",\"v\":1,\"device\":\"Pixel 8\",\"files\":[" + string.Join(',',
            Entry("DCIM/Camera/x.jpg", "/storage/emulated/0/DCIM/Camera/x.jpg", "photo"),
            Entry(startup, Path.Combine(_profile, "AppData", "Roaming", "evil.bat"), "calc"),
            Entry(".ssh/authorized_keys", "/home/x/.ssh/authorized_keys", "key"),
            Entry("Other/SD/Music/song.mp3", "/storage/1234/Music/song.mp3", "song")) + "]}");
        // This PC's own folder, tampered: sources that point out of the profile and into a system folder.
        Put("TEST-PC", "Pictures/p.jpg", "mine");
        Put("TEST-PC", "Pictures/q.jpg", "sys");
        Put("TEST-PC", "Pictures/r.jpg", "out");
        File.WriteAllText(OnDrive(".ark-index.json"), "{\"app\":\"ARK Cleanup\",\"v\":1,\"device\":\"TEST-PC\",\"files\":[" + string.Join(',',
            Entry("Pictures/p.jpg", Path.Combine(_profile, "Pictures", "Trips", "p.jpg"), "mine"),
            Entry("Pictures/q.jpg", Path.Combine(_profile, "AppData", "Roaming", "Microsoft", "Windows", "Start Menu", "Programs", "Startup", "q.bat"), "sys"),
            Entry("Pictures/r.jpg", Path.Combine(_base, "Windows", "System32", "r.dll"), "out")) + "]}");
        Directory.CreateDirectory(Path.Combine(_drive, "ARK Cleanup", "No index here"));
        Put("Broken", "a.txt", "a");
        File.WriteAllText(OnDrive(".ark-index.json", "Broken"), "{ not json");

        var folders = await RestoreAll.ListAsync(_target, "TEST-PC", Ct);
        Assert.Equal(["TEST-PC", "Pixel 8"], folders.Select(f => f.Folder));       // this PC's own first; unreadable ones are not offered
        string fresh = Path.Combine(_base, "Users", "grace");
        Directory.CreateDirectory(fresh);

        var phone = await RestoreAll.RunAsync(_target, folders[1], fresh, "id", "Test drive", null, null, null, Ct);
        Assert.Equal(4, phone.Restored);
        string F(params string[] parts) => Path.Combine([fresh, .. parts]);
        Assert.Equal("photo", File.ReadAllText(F("DCIM", "Camera", "x.jpg")));
        Assert.Equal("calc", File.ReadAllText(F("ARK Cleanup restored", "AppData", "Roaming", "Microsoft", "Windows", "Start Menu", "Programs", "Startup", "evil.bat")));
        Assert.Equal("key", File.ReadAllText(F("ARK Cleanup restored", ".ssh", "authorized_keys")));
        Assert.Equal("song", File.ReadAllText(F("ARK Cleanup restored", "Other", "SD", "Music", "song.mp3")));
        Assert.False(Directory.Exists(F("AppData")));
        Assert.False(Directory.Exists(F(".ssh")));

        var own = await RestoreAll.RunAsync(_target, folders[0], _profile, "id", "Test drive", null, null, null, Ct);
        Assert.Equal(3, own.Restored);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(_profile, "Pictures", "Trips", "p.jpg")));      // an honest source below the profile
        Assert.Equal("sys", File.ReadAllText(Path.Combine(_profile, "Pictures", "q.jpg")));                // not into Startup
        Assert.Equal("out", File.ReadAllText(Path.Combine(_profile, "Pictures", "r.jpg")));                // not out of the profile
        Assert.False(Directory.Exists(Path.Combine(_profile, "AppData")));
        Assert.False(Directory.Exists(Path.Combine(_base, "Windows")));
    }

    [Fact]
    public async Task Entries_that_point_out_of_the_folder_are_ignored_and_a_longer_copy_is_refused()
    {
        await TurnOnAsync();
        string dir = Path.GetDirectoryName(OnDrive(".ark-index.json", "Old laptop"))!;
        Directory.CreateDirectory(Path.Combine(dir, "Pictures"));
        File.WriteAllText(Path.Combine(dir, "Pictures", "good.jpg"), "good");
        File.WriteAllText(Path.Combine(dir, "Pictures", "grown.jpg"), new string('x', 5000));      // the drive holds more than the index says
        File.WriteAllText(Path.Combine(_drive, "ARK Cleanup", "secret.txt"), "not this folder's");
        File.WriteAllText(Path.Combine(_drive, "outside.txt"), "not ARK Cleanup's");
        string sha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("good")));
        File.WriteAllText(Path.Combine(dir, ".ark-index.json"), $$"""
            {"app":"ARK Cleanup","v":1,"device":"Old laptop","files":[
              {"remote":"Pictures/good.jpg","source":"C:\\Users\\x\\Pictures\\good.jpg","size":4,"mtime":1700000000000,"sha256":"{{sha}}","moved":"2026-12-01T00:00:00Z"},
              {"remote":"Pictures/grown.jpg","source":"C:\\Users\\x\\Pictures\\grown.jpg","size":10,"mtime":1700000000000,"sha256":"","moved":"2026-12-01T00:00:00Z"},
              {"remote":"../secret.txt","size":17,"mtime":1},
              {"remote":"../../outside.txt","size":17,"mtime":1},
              {"remote":"/etc/passwd","size":1,"mtime":1},
              {"remote":"Pictures//double.jpg","size":1,"mtime":1},
              {"remote":"Pictures/./dot.jpg","size":1,"mtime":1},
              {"remote":"Pictures\\back.jpg","size":1,"mtime":1},
              {"remote":"nul\u0000.jpg","size":1,"mtime":1},
              {"remote":"","size":1,"mtime":1},
              {"remote":7,"size":1,"mtime":1},
              {"remote":"a.jpg","size":-1,"mtime":1},
              {"remote":"b.jpg","size":1.5,"mtime":1},
              {"remote":"c.jpg","size":"1","mtime":1},
              {"remote":"d.jpg","size":1,"mtime":"yesterday"},
              {"remote":"e.jpg","size":1},
              "text", 5, null, []]}
            """);

        var folder = Assert.Single(await RestoreAll.ListAsync(_target, "TEST-PC", Ct));
        Assert.Equal(["Pictures/good.jpg", "Pictures/grown.jpg"], folder.Files.Select(f => f.Remote));   // only the sound entries, and only they are counted
        Assert.False(folder.Own);

        string fresh = Path.Combine(_base, "Users", "grace");
        Directory.CreateDirectory(fresh);
        var r = await RestoreAll.RunAsync(_target, folder, fresh, "id", "Test drive", null, null, null, Ct);
        Assert.Equal(1, r.Restored);
        Assert.Equal(1, r.Failed);                                                // the longer copy: refused, and stopped as soon as it ran over
        Assert.Equal(["Pictures/good.jpg"], Directory.EnumerateFiles(fresh, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(fresh, f).Replace('\\', '/')));
        Assert.Equal("good", File.ReadAllText(Path.Combine(fresh, "Pictures", "good.jpg")));

        // A huge file behind a small entry stops after the first block: the PC is never filled.
        File.WriteAllBytes(Path.Combine(dir, "Pictures", "grown.jpg"), new byte[6 * MiB]);
        long before = _target.BytesWritten;
        r = await RestoreAll.RunAsync(_target, folder, fresh, "id", "Test drive", null, null, null, Ct);
        Assert.Equal((0, 1, 1), (r.Restored, r.AlreadyHere, r.Failed));
        Assert.DoesNotContain(Directory.EnumerateFiles(fresh, "*", SearchOption.AllDirectories), f => f.Contains("grown", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------ a cloud folder on this PC

    private (DriveRecord Drive, CloudTarget Target, string Folder) Cloud(string name = "OneDrive")
    {
        string folder = Path.Combine(_base, "Users", "ada", name);
        Directory.CreateDirectory(folder);
        _drives.FakeCloud.Folders.Add(new CloudFolder(name, folder));
        var target = new CloudTarget(CloudTarget.RootFor(folder), _drives.FakeCloud);
        var marker = DriveFiles.EnsureMarkerAsync(target, TimeProvider.System, Ct).GetAwaiter().GetResult();
        var d = new DriveRecord { Id = marker.Id, Label = name, Kind = DriveKind.Cloud, Path = target.Root };
        _store.SaveDrive(d);
        return (d, target, folder);
    }

    [Fact]
    public async Task A_move_to_a_cloud_folder_links_instead_of_copying_and_counts_the_room_only_once_it_is_online_only()
    {
        var (d, target, folder) = Cloud();
        var cloud = _drives.FakeCloud;
        string v = Local("Videos/holiday.mp4", 9 * MiB + 5, 1);
        string sum = Sha(v);
        var job = MoveEngine.Plan(d, "TEST-PC", [(v, (string?)null)], p => DriveFiles.Relative(p, _profile), TimeProvider.System);
        var summary = await new MoveEngine(new MoveOptions { Source = target, Store = _store, Time = _time }).RunAsync(job, new MoveControl(), null, Ct);

        string there = Path.Combine(folder, "ARK Cleanup", "TEST-PC", "Videos", "holiday.mp4");
        Assert.Equal(1, summary.Moved);
        Assert.True(summary.Cloud);
        Assert.Equal(1, cloud.Links);                                             // a second name for the file: no extra room, no second copy
        Assert.False(File.Exists(v));
        Assert.Equal(sum, Sha(there));
        Assert.Equal(Old, File.GetLastWriteTimeUtc(there));
        Assert.Equal(9L * MiB + 5, summary.BytesMoved);
        Assert.Equal(0, summary.BytesFreed);                                      // still uploading: not "free again" yet
        Assert.Equal([there], cloud.Unpinned);                                    // asked to be online-only
        Assert.Equal(9L * MiB + 5, CloudRelease.Waiting(_store));
        Assert.Equal(-1, await target.FreeBytesAsync(Ct));                        // free space unknown: no room check, no speed test
        Assert.DoesNotContain(Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories), f => f.Contains(".ark-part", StringComparison.Ordinal));

        Assert.Equal(0, CloudRelease.Sweep(_store, cloud, _time));                // still uploading: asked again, nothing counted
        Assert.Equal(2, cloud.Unpinned.Count);
        cloud.OnlineOnly.Add(there);                                              // the sync app has uploaded it and freed it
        Assert.Equal(9L * MiB + 5, CloudRelease.Sweep(_store, cloud, _time));
        Assert.Equal(0, CloudRelease.Waiting(_store));
        Assert.Equal(9L * MiB + 5, _store.Release().Freed);
        Assert.Equal(0, CloudRelease.Sweep(_store, cloud, _time));                // counted once

        // Bring back works as from any drive.
        string back = await BringBack.RunAsync(target, _store.Moved().Single(), _store, null, Ct);
        Assert.Equal(sum, Sha(back));
    }

    [Fact]
    public async Task A_cloud_folder_on_another_disk_gets_a_plain_copy_and_a_left_over_link_is_never_written_into()
    {
        var (d, target, folder) = Cloud();
        var cloud = _drives.FakeCloud;
        cloud.CanLink = false;                                                    // another volume: no hard link
        string a = Local("Videos/a.mp4", 5 * MiB, 1);
        string sumA = Sha(a);
        var job = MoveEngine.Plan(d, "TEST-PC", [(a, (string?)null)], p => DriveFiles.Relative(p, _profile), TimeProvider.System);
        var s1 = await new MoveEngine(new MoveOptions { Source = target, Store = _store }).RunAsync(job, new MoveControl(), null, Ct);
        Assert.Equal(1, s1.Moved);
        Assert.Equal(0, cloud.Links);
        Assert.Equal(sumA, Sha(Path.Combine(folder, "ARK Cleanup", "TEST-PC", "Videos", "a.mp4")));

        // The app stopped right after linking: the journal says "linked", the part name is a second name of the original.
        cloud.CanLink = true;
        string b = Local("Videos/b.mp4", 6 * MiB, 2);
        string sumB = Sha(b);
        var job2 = MoveEngine.Plan(d, "TEST-PC", [(b, (string?)null)], p => DriveFiles.Relative(p, _profile), TimeProvider.System);
        var item = job2.Files[0];
        string part = target.LocalPath(MoveEngine.PartOf(item));
        Directory.CreateDirectory(Path.GetDirectoryName(part)!);
        Assert.True(cloud.TryHardLink(b, part));
        item.Linked = true;
        item.State = MoveState.Copying;
        item.Offset = MoveCore.Chunk;
        item.Chunks.Add("not-a-real-hash");
        cloud.CanLink = false;                                                    // and this time it has to copy
        var s2 = await new MoveEngine(new MoveOptions { Source = target, Store = _store }).RunAsync(job2, new MoveControl(), null, Ct);
        Assert.Equal(1, s2.Moved);
        Assert.Equal(sumB, Sha(Path.Combine(folder, "ARK Cleanup", "TEST-PC", "Videos", "b.mp4")));
        Assert.False(File.Exists(part));
    }

    [Fact]
    public async Task A_backup_into_a_cloud_folder_is_a_copy_of_its_own_and_never_counts_as_freed()
    {
        var (d, target, folder) = Cloud();
        var cloud = _drives.FakeCloud;
        string inCloud = Path.Combine(folder, "Pictures");                        // Pictures redirected into OneDrive: already in that cloud
        Directory.CreateDirectory(inCloud);
        File.WriteAllBytes(Path.Combine(inCloud, "synced.jpg"), new byte[1000]);
        File.SetLastWriteTimeUtc(Path.Combine(inCloud, "synced.jpg"), Old);
        string a = Local("Pictures/a.jpg", 2 * MiB, 1);
        _store.SaveBackup(new BackupSettings { On = true, DriveId = d.Id, Folders = [Path.Combine(_profile, "Pictures"), inCloud] });
        Assert.Equal([inCloud], BackupRunner.InsideCloud(_store.Backup(), d, cloud));

        var r = await Runner().RunAsync(false, null, Ct);
        Assert.Equal(1, r.Copied);
        Assert.Equal(0, cloud.Links);                                             // never a hard link: editing the original must not change its backup
        string there = Path.Combine(folder, "ARK Cleanup", "TEST-PC", "Pictures", "a.jpg");
        File.AppendAllText(a, "edited");
        Assert.Equal(2L * MiB, new FileInfo(there).Length);
        Assert.Contains(there, cloud.Unpinned);                                   // the second copy on this disk goes once it is uploaded
        Assert.Equal(0, CloudRelease.Waiting(_store));
        cloud.OnlineOnly.Add(there);
        Assert.Equal(0, CloudRelease.Sweep(_store, cloud, _time));                // the original is still here: nothing is "free again"
        Assert.Empty(_store.Release().Files);
        Assert.DoesNotContain(Directory.EnumerateFiles(Path.Combine(folder, "ARK Cleanup"), "*", SearchOption.AllDirectories), f => f.Contains("synced", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Cloud_folders_are_found_never_typed_and_policy_can_turn_them_off()
    {
        var (d, _, folder) = Cloud();
        var choice = Assert.Single(_drives.CloudFolders());
        Assert.Equal((DriveKind.Cloud, "OneDrive", folder), (choice.Kind, choice.Label, choice.Path));
        var ok = await _drives.ConnectAsync(choice, null, Ct);
        Assert.IsType<CloudTarget>(ok.Connection!.Target);
        Assert.True(DriveService.IsLocal(d));
        Assert.Equal(d.Id, (await _drives.OpenKnownAsync(d, Ct)).Connection is { } c ? (await DriveFiles.ReadMarkerAsync(c.Target, Ct))!.Id : null);

        // A folder no sync app keeps is not a cloud folder, whatever it is called.
        string plain = Path.Combine(_base, "Dropbox");
        Directory.CreateDirectory(plain);
        Assert.Equal(DriveProblem.NotFound, (await _drives.ConnectAsync(new DriveChoice { Label = "Dropbox", Kind = DriveKind.Cloud, Path = plain }, null, Ct)).Problem);

        // A phone made Apps/ARK Cleanup there: that folder is used, so the phone's backup can be brought back here.
        string dropbox = Path.Combine(_base, "Users", "ada", "Dropbox");
        Directory.CreateDirectory(Path.Combine(dropbox, "Apps", "ARK Cleanup"));
        Assert.Equal(Path.Combine(dropbox, "Apps"), CloudTarget.RootFor(dropbox));
        Assert.Equal(folder, CloudTarget.RootFor(folder));
        Assert.Equal(["Dropbox", "Dropbox (work)"], DropboxInfo.Parse("""{"personal":{"path":"C:\\Users\\ada\\Dropbox","host":1},"business":{"path":"D:\\Work"}}""").Select(f => f.Label));
        Assert.Empty(DropboxInfo.Parse("not json"));

        ArkCleanupPolicy P(Dictionary<string, object> v) => ArkCleanupPolicy.Load(new DictionaryPolicySource(v), EmptyPolicySource.Instance);
        foreach (var policy in new[] { P(new() { ["AllowCloudFolders"] = 0 }), P(new() { ["AllowedDestinations"] = new[] { "usb", "192.168.1.*" } }) })
        {
            var limited = new TestDrives(policy, _drive, _target);
            limited.FakeCloud.Folders.Add(new CloudFolder("OneDrive", folder));
            Assert.Empty(limited.CloudFolders());
            Assert.Equal(DriveProblem.CloudNotAllowed, (await limited.ConnectAsync(choice, null, Ct)).Problem);
        }
        var listed = new TestDrives(P(new() { ["AllowedDestinations"] = new[] { "usb", "cloud" } }), _drive, _target);
        listed.FakeCloud.Folders.Add(new CloudFolder("OneDrive", folder));
        Assert.Single(listed.CloudFolders());
    }

    // ------------------------------------------------------------------------------------------ servers beyond home

    [Fact]
    public async Task Beyond_home_an_unchecked_certificate_asks_the_accepted_pin_passes_and_another_certificate_is_refused()
    {
        using var server = new FakeFtps(tls: true);
        var s = new FtpSettings { Address = IPAddress.None, Beyond = true, HostName = "localhost", Port = server.Port, TimeoutMs = 5000 };

        var ask = await Assert.ThrowsAsync<ServerTrustException>(() => FtpTarget.ConnectAsync(s, Ct));
        Assert.Equal("ask_cert", ask.Code);
        Assert.Equal(server.Fingerprint, ask.Fingerprint);
        Assert.DoesNotContain(server.Seen, c => c.StartsWith("USER", StringComparison.Ordinal) || c.StartsWith("PASS", StringComparison.Ordinal));

        await using (var t = await FtpTarget.ConnectAsync(s with { Pin = server.Fingerprint!.ToUpperInvariant() }, Ct))
            Assert.False(t.IsPlain);
        Assert.Contains(server.Seen, c => c.StartsWith("USER", StringComparison.Ordinal));

        var changed = await Assert.ThrowsAsync<ServerTrustException>(() => FtpTarget.ConnectAsync(s with { Pin = new string('0', 64) }, Ct));
        Assert.Equal("changed", changed.Code);
        // A changed certificate never carries on by itself (a move or a backup reconnecting).
        await Assert.ThrowsAsync<DriveGoneException>(() => new FtpSource("localhost", s with { Pin = new string('0', 64) }).OpenAsync(Ct));
    }

    [Fact]
    public async Task Beyond_home_a_server_that_does_not_encrypt_is_used_only_after_the_person_agreed()
    {
        using var server = new FakeFtps(tls: false);
        var s = new FtpSettings { Address = IPAddress.None, Beyond = true, HostName = "localhost", Port = server.Port, User = "ada", Password = "secret", TimeoutMs = 5000 };

        var ask = await Assert.ThrowsAsync<ServerTrustException>(() => FtpTarget.ConnectAsync(s, Ct));
        Assert.Equal("ask_plain", ask.Code);
        Assert.DoesNotContain(server.Seen, c => c.StartsWith("USER", StringComparison.Ordinal) || c.StartsWith("PASS", StringComparison.Ordinal));   // the sign-in never left

        await using (var t = await FtpTarget.ConnectAsync(s with { PlainOk = true }, Ct))
            Assert.True(t.IsPlain);
        Assert.Contains("USER ada", server.Seen);
        // An organisation that requires FTPS never gets the question.
        await Assert.ThrowsAsync<InvalidOperationException>(() => FtpTarget.ConnectAsync(s with { PlainOk = true, RequireTls = true }, Ct));
    }

    [Fact]
    public async Task Only_a_typed_address_marked_beyond_leaves_the_home_network()
    {
        // A typed public address: offered as a server beyond home, and nothing is sent until it is picked.
        var found = await _drives.FindAtAsync("ftp://203.0.113.9:2100/photos", Ct);
        var choice = Assert.Single(found.Drives);
        Assert.True(choice.Beyond);
        Assert.Equal((DriveKind.Ftp, "203.0.113.9", 2100, "/photos"), (choice.Kind, choice.Host, choice.Port, choice.FtpPath));
        Assert.True(Assert.Single((await _drives.FindAtAsync("203.0.113.9", Ct)).Drives).Beyond);
        // File sharing never leaves home.
        Assert.Equal(DriveProblem.NotHome, (await _drives.FindAtAsync(@"\\203.0.113.9\share", Ct)).Problem);
        Assert.Equal(DriveProblem.NotHome, (await _drives.FindAtAsync("smb://203.0.113.9/share", Ct)).Problem);
        // A drive without "beyond" is refused before any packet, whoever asks.
        Assert.Equal(DriveProblem.NotHome, (await _drives.ConnectAsync(choice with { Beyond = false }, null, Ct)).Problem);
        await Assert.ThrowsAsync<NotHomeNetworkException>(() => FtpTarget.ConnectAsync(new FtpSettings { Address = IPAddress.Parse("203.0.113.9") }, Ct));
        await Assert.ThrowsAsync<NotHomeNetworkException>(() => new FtpSource("203.0.113.9", new FtpSettings { Address = IPAddress.Parse("203.0.113.9") }).OpenAsync(Ct));

        ArkCleanupPolicy P(Dictionary<string, object> v) => ArkCleanupPolicy.Load(new DictionaryPolicySource(v), EmptyPolicySource.Instance);
        var noBeyond = new TestDrives(P(new() { ["AllowServersBeyondHome"] = 0 }), _drive, _target);
        Assert.Equal(DriveProblem.BeyondNotAllowed, (await noBeyond.FindAtAsync("ftp://203.0.113.9", Ct)).Problem);
        Assert.Equal(DriveProblem.BeyondNotAllowed, (await noBeyond.ConnectAsync(choice, null, Ct)).Problem);
        Assert.Equal(DriveProblem.NoFtp, (await new TestDrives(P(new() { ["AllowFtp"] = 0 }), _drive, _target).FindAtAsync("ftp://203.0.113.9", Ct)).Problem);
        Assert.Equal(DriveProblem.NotAllowed, (await new TestDrives(P(new() { ["AllowedDestinations"] = new[] { "192.168.*" } }), _drive, _target).FindAtAsync("ftp://203.0.113.9", Ct)).Problem);

        // The whole flow through the drive service, against a server with a certificate nobody can check.
        using var server = new FakeFtps(tls: true);
        var mine = new DriveChoice { Label = "FTP on localhost", Kind = DriveKind.Ftp, Host = "localhost", Port = server.Port, FtpPath = "/", Beyond = true };
        var first = await _drives.ConnectAsync(mine, null, Ct);
        Assert.Equal(DriveProblem.AskCert, first.Problem);
        Assert.Equal(server.Fingerprint, first.Fingerprint);
        var second = await _drives.ConnectAsync(mine with { Pin = first.Fingerprint }, null, Ct);       // "Use it anyway"
        Assert.NotNull(second.Connection);
        var record = DriveService.RecordOf(second.Connection, new DriveMarker { Id = "m", Created = "c" }, null, null);
        await second.Connection.Target.DisposeAsync();
        Assert.True(record.Beyond);
        Assert.Equal(server.Fingerprint, record.Pin);
        Assert.False(record.PlainOk);
        var again = DriveService.ChoiceOf(record);
        Assert.True(again.Beyond && again.Pin == server.Fingerprint);
        Assert.False(DriveService.IsLocal(record));
        using var other = new FakeFtps(tls: true);                               // something else answers at that name now
        Assert.Equal(DriveProblem.CertChanged, (await _drives.ConnectAsync(again with { Port = other.Port }, null, Ct)).Problem);
    }

    // ------------------------------------------------------------------------------------------ the scheduled task, the journal file, the lock

    [Fact]
    public void The_scheduled_task_runs_as_the_person_on_AC_power_and_never_elevated()
    {
        string xml = BackupTask.Xml(@"C:\Program Files\ARK Cleanup\ArkCleanup.exe", "S-1-5-21-1-2-3-1001", onBattery: false, needsNetwork: true);
        var doc = System.Xml.Linq.XDocument.Parse(xml[(xml.IndexOf("?>", StringComparison.Ordinal) + 2)..]);
        System.Xml.Linq.XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        string V(string name) => doc.Descendants(ns + name).Single().Value;
        Assert.Equal("LeastPrivilege", V("RunLevel"));
        Assert.Equal("InteractiveToken", V("LogonType"));
        Assert.Equal("true", V("DisallowStartIfOnBatteries"));
        Assert.Equal("true", V("RunOnlyIfNetworkAvailable"));
        Assert.Equal("true", V("StartWhenAvailable"));
        Assert.Equal("false", V("WakeToRun"));
        Assert.Equal("IgnoreNew", V("MultipleInstancesPolicy"));
        Assert.Equal("PT15M", V("Interval"));
        Assert.Equal(@"C:\Program Files\ARK Cleanup\ArkCleanup.exe", V("Command"));
        Assert.Equal("--backup", V("Arguments"));
        Assert.Equal(@"\ARK Cleanup - Back up by itself - S-1-5-21-1-2-3-1001", V("URI"));
        Assert.Equal(2, doc.Descendants(ns + "UserId").Count(e => e.Value == "S-1-5-21-1-2-3-1001"));
        Assert.Single(doc.Descendants(ns + "LogonTrigger"));

        string onBattery = BackupTask.Xml(@"C:\Tools\A&B\ArkCleanup.exe", "S-1-5-21-1-2-3-1001", onBattery: true, needsNetwork: false, atSignIn: false);
        Assert.Contains("<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>", onBattery, StringComparison.Ordinal);
        Assert.Contains("<RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>", onBattery, StringComparison.Ordinal);
        Assert.Contains(@"A&amp;B", onBattery, StringComparison.Ordinal);
        Assert.DoesNotContain("LogonTrigger", onBattery, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------ folders of your own

    /// <summary>The PC's folders around the test's profile: Windows, Program Files and ProgramData sit beside it.</summary>
    private KnownFolders Known() => KnownFolders.Rooted(_base, "ada") with
    {
        UserProfile = _profile,
        LocalAppData = Path.Combine(_profile, "AppData", "Local"),
        RoamingAppData = Path.Combine(_profile, "AppData", "Roaming"),
        LocalLow = Path.Combine(_profile, "AppData", "LocalLow"),
        Temp = Path.Combine(_profile, "AppData", "Local", "Temp"),
        Downloads = Path.Combine(_profile, "Downloads"),
        Documents = Path.Combine(_profile, "Documents"),
        Desktop = Path.Combine(_profile, "Desktop"),
        Pictures = Path.Combine(_profile, "Pictures"),
        Videos = Path.Combine(_profile, "Videos"),
        Music = Path.Combine(_profile, "Music"),
    };

    /// <summary>A file anywhere on the PC, outside the profile too.</summary>
    private static string Put(string path, int bytes, int seed = 1)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var data = new byte[bytes];
        new Random(seed).NextBytes(data);
        File.WriteAllBytes(path, data);
        File.SetLastWriteTimeUtc(path, Old);
        return path;
    }

    private static string Dir(string path)
    {
        Directory.CreateDirectory(path);
        return path;
    }

    private OwnFolderResult AddOwn(OwnFolders own, string path, string? target, DriveRecord? d = null) =>
        OwnFolders.Apply(_store, b => own.Add(b, path, target, OwnFolders.DriveRoot(d, _drives.Cloud)));

    [Fact]
    public async Task An_added_folder_goes_to_the_folder_named_for_it_and_the_innermost_ticked_one_decides()
    {
        await TurnOnAsync();
        var own = new OwnFolders(Known());
        string scans = Path.Combine(_base, "D", "Scans");
        string a = Put(Path.Combine(scans, "2026", "a.jpg"), 3000, 1);
        string b = Local("Pictures/Holidays/b.jpg", 2000, 2);
        string c = Local("Pictures/c.jpg", 1000, 3);
        string holidays = Path.GetDirectoryName(b)!;

        Assert.Equal("Scans", own.DefaultTarget(scans));                       // outside the profile: its own name
        Assert.Equal("Pictures/Holidays", own.DefaultTarget(holidays));        // inside: where a move would put it
        var r = AddOwn(own, scans, " Work / Client X/ ");
        Assert.True(r.Ok, r.Problem);
        Assert.True(AddOwn(own, holidays, "Trips").Ok);
        var s = _store.Backup();
        Assert.Equal(["Work/Client X", "Trips"], s.Added.Select(x => x.Target));
        Assert.Contains(scans, s.Folders);                                     // ticked at once
        Assert.Contains(holidays, s.Folders);

        var run = await Runner().RunAsync(false, null, Ct);
        Assert.Equal("", run.Wait);
        Assert.Equal(3, run.Copied);
        Assert.Equal(Sha(a), Sha(OnDrive("Work/Client X/2026/a.jpg")));
        Assert.Equal(Sha(b), Sha(OnDrive("Trips/b.jpg")));                     // the innermost ticked folder decides
        Assert.Equal(Sha(c), Sha(OnDrive("Pictures/c.jpg")));                  // everything else keeps its usual place
        Assert.Equal(a, (await IndexAsync()).Files.Single(e => e.Remote == "Work/Client X/2026/a.jpg").Source);

        // Unticked, Holidays goes with Pictures again. What is on the drive stays, and is not copied a second time.
        _store.UpdateBackup(x => x with { Folders = x.Folders.Where(f => f != holidays).ToList() });
        Local("Pictures/Holidays/d.jpg", 500, 4);
        _time.Advance(TimeSpan.FromHours(2));
        Assert.Equal(1, (await Runner().RunAsync(false, null, Ct)).Copied);
        Assert.True(File.Exists(OnDrive("Pictures/Holidays/d.jpg")));
        Assert.True(File.Exists(OnDrive("Trips/b.jpg")));
        Assert.Equal(2, _store.Backup().Added.Count);                          // still in the list, unticked
    }

    [Fact]
    public async Task Folders_that_cannot_be_added_and_names_that_cannot_be_used_are_refused_in_plain_words()
    {
        var d = await TurnOnAsync();
        var k = Known();
        var own = new OwnFolders(k);
        string Code(string path) => own.Check(path, _store.Backup(), OwnFolders.DriveRoot(d, _drives.Cloud));

        Assert.Equal("gone", Code(Path.Combine(_base, "nowhere")));
        Assert.Equal("gone", Code("relative" + Path.DirectorySeparatorChar + "folder"));
        Assert.Equal("too_big", Code(_profile));
        Assert.Equal("too_big", Code(Path.GetDirectoryName(_profile)!));      // the folder of every user
        Assert.Equal("too_big", Code(Path.GetPathRoot(_profile)!));           // a whole disk
        Assert.Equal("system", Code(Dir(Path.Combine(_profile, "AppData", "Roaming", "SomeApp"))));
        Assert.Equal("system", Code(Dir(Path.Combine(k.Windows, "System32"))));
        Assert.Equal("system", Code(Dir(k.ProgramFiles)));
        Assert.Equal("system", Code(Dir(Path.Combine(k.ProgramData, "Vendor"))));
        Assert.Equal("hidden", Code(Dir(Path.Combine(_profile, ".secret"))));
        Assert.Equal("hidden", Code(Dir(Path.Combine(_profile, "Documents", ".git", "objects"))));
        if (TestEnv.CanCreateLinks)                                            // the rest of this test needs no link
        {
            string link = Path.Combine(_profile, "Shortcut");
            Directory.CreateSymbolicLink(link, Dir(Path.Combine(_base, "D", "Real")));
            Assert.Equal("hidden", Code(link));
        }
        Assert.Equal("listed", Code(Path.Combine(_profile, "Pictures")));      // ticked
        Assert.Equal("listed", Code(Dir(Path.Combine(_profile, "Music"))));    // a usual folder, not ticked
        Assert.Equal("on_drive", Code(Dir(Path.Combine(_drive, "Photos"))));   // where the backup goes
        Assert.Equal("", Code(Dir(Path.Combine(_profile, "Projects", "client-x"))));

        string scans = Dir(Path.Combine(_base, "D", "Scans"));
        Assert.False(AddOwn(own, k.ProgramFiles, "Apps", d).Ok);
        var r = AddOwn(own, scans, "  / ", d);
        Assert.Equal(("no_target", "Type the name of a folder on Test drive."), (r.Problem, r.Text("Test drive")));
        r = AddOwn(own, scans, "Work/a:b", d);
        Assert.Equal(("bad_target", "Use names without \\ : * ? \" < > | that do not start or end with a dot."), (r.Problem, r.Text("Test drive")));
        Assert.Equal("own_target", AddOwn(own, scans, "x/ark cleanup", d).Problem);
        Assert.Equal("bad_target", AddOwn(own, scans, "con", d).Problem);     // a name Windows keeps for itself
        r = AddOwn(own, scans, "pictures", d);                                 // the usual folders keep their own
        Assert.Equal("taken_target", r.Problem);
        Assert.Equal(Path.Combine(_profile, "Pictures") + " already goes to Pictures. Choose another name.", r.Text("Test drive"));
        Assert.Equal("taken_target", AddOwn(own, scans, "Music", d).Problem);  // ticked or not
        Assert.Empty(_store.Backup().Added);                                   // nothing was saved

        Assert.True(AddOwn(own, scans, "Work", d).Ok);
        r = AddOwn(own, Path.Combine(_profile, "Projects", "client-x"), "WORK", d);
        Assert.Equal(("taken_target", scans, "Work"), (r.Problem, r.Folder, r.Target));
        r = AddOwn(own, scans + Path.DirectorySeparatorChar, "Other", d);
        Assert.Equal(("listed", "That folder is already in the list."), (r.Problem, r.Text("Test drive")));
        Assert.Equal("ARK Cleanup does not back up the folders of Windows or of your apps.", MoveWords.BackupFolderRefused("system", "Test drive"));
        Assert.Equal("That folder is on the drive, where the backup goes.", MoveWords.BackupFolderRefused("on_drive", null));
        Assert.Equal("Test drive › ARK Cleanup › TEST-PC › Work › Client X", MoveWords.BackupMapWhere("Test drive", MoveCore.DeviceFolder("TEST-PC"), " Work / Client X "));
        Assert.Equal("Test drive › ARK Cleanup › TEST-PC › …", MoveWords.BackupMapWhere("Test drive", "TEST-PC", ""));
    }

    [Fact]
    public async Task Another_name_keeps_what_is_on_the_drive_and_removing_a_folder_keeps_its_copies_and_its_originals()
    {
        var d = await TurnOnAsync(room: "moved");
        var own = new OwnFolders(Known());
        string scans = Path.Combine(_base, "D", "Scans");
        string a = Put(Path.Combine(scans, "a.jpg"), 3000, 1);
        Assert.True(AddOwn(own, scans, "Work", d).Ok);
        _store.UpdateBackup(x => x with { Room = "never" });
        Assert.Equal(1, (await Runner().RunAsync(true, null, Ct)).Copied);
        Assert.True(File.Exists(OnDrive("Work/a.jpg")));

        var r = OwnFolders.Apply(_store, b => own.Retarget(b, scans, "Archive/2026"));
        Assert.True(r.Ok, r.Problem);
        Assert.Equal("not_added", OwnFolders.Apply(_store, b => own.Retarget(b, Path.Combine(_base, "D", "Other"), "x")).Problem);
        string b2 = Put(Path.Combine(scans, "b.jpg"), 2000, 2);
        var run = await Runner().RunAsync(true, null, Ct);
        Assert.Equal(1, run.Copied);                                           // a.jpg is safe already: not copied again
        Assert.True(File.Exists(OnDrive("Work/a.jpg")));                       // and stays where it is
        Assert.Equal(Sha(b2), Sha(OnDrive("Archive/2026/b.jpg")));
        var s = _store.Backup();
        Assert.True(BackupRunner.WouldBackUp(a, s.Folders, [], new PortableFileFacts(), s.Kinds));

        // Removed: its copies stay on the drive and in the index, and Make room never touches its originals again.
        _store.UpdateBackup(x => OwnFolders.Remove(x, scans + Path.DirectorySeparatorChar) with { Room = "moved" });
        s = _store.Backup();
        Assert.Empty(s.Added);
        Assert.DoesNotContain(s.Folders, f => f.StartsWith(scans, StringComparison.Ordinal));
        Assert.False(BackupRunner.WouldBackUp(a, s.Folders, [], new PortableFileFacts(), s.Kinds));
        Put(Path.Combine(scans, "c.jpg"), 1000, 3);
        run = await Runner().RunAsync(true, null, Ct);
        Assert.Equal(0, run.Copied);
        Assert.True(File.Exists(a) && File.Exists(b2));                        // Make room ("moved") left them alone
        Assert.Equal(2, (await IndexAsync()).Files.Count);
        Assert.DoesNotContain(DriveFilesNow(), f => f.EndsWith("c.jpg", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Bring_everything_back_puts_an_added_folder_from_outside_the_profile_below_it()
    {
        var d = await TurnOnAsync();
        var own = new OwnFolders(Known());
        string scans = Path.Combine(_base, "D", "Scans");
        string a = Put(Path.Combine(scans, "x", "a.jpg"), 3000, 1);
        string b = Local("Pictures/Holidays/b.jpg", 2000, 2);
        Assert.True(AddOwn(own, scans, "Work/Client X", d).Ok);
        Assert.True(AddOwn(own, Path.GetDirectoryName(b)!, "Trips", d).Ok);
        Assert.Equal(2, (await Runner().RunAsync(true, null, Ct)).Copied);
        string sa = Sha(a), sb = Sha(b);
        File.Delete(a);
        File.Delete(b);

        var folder = Assert.Single(await RestoreAll.ListAsync(_target, "TEST-PC", Ct));
        var r = await RestoreAll.RunAsync(_target, folder, _profile, d.Id, d.Label, _store, null, null, Ct);
        Assert.Equal(2, r.Restored);
        Assert.Equal(sb, Sha(b));                                              // inside the profile: where it was
        Assert.Equal(sa, Sha(Path.Combine(_profile, "Work", "Client X", "x", "a.jpg")));   // outside: below the profile
        Assert.False(File.Exists(a));
    }

    [Fact]
    public void Added_folders_that_are_not_sound_are_dropped_never_the_whole_of_backup_json()
    {
        Directory.CreateDirectory(_store.DataDir!);
        string good = Path.Combine(_base, "D", "Scans");
        static string J(string text) => "\"" + JsonEncodedText.Encode(text) + "\"";
        string json = $$"""
            {"v":1,"on":true,"driveId":"d1","folders":[{{J(good)}}],"added":[
             {"path":"relative","target":"x"},{"path":{{J(good)}},"target":"a:b"},{"path":{{J(good)}}},
             {"path":{{J(good)}},"target":"Work"},{"path":{{J(good.ToUpperInvariant() + Path.DirectorySeparatorChar)}},"target":"Again"},
             {"target":"NoPath"}]}
            """;
        File.WriteAllText(Path.Combine(_store.DataDir!, "backup.json"), json);
        var raw = _store.Backup();
        Assert.True(raw.On);
        var s = OwnFolders.Clean(raw);
        var kept = Assert.Single(s.Added);
        Assert.Equal((good, "Work"), (kept.Path, kept.Target));
        Assert.Equal("Work/a.jpg", OwnFolders.Relative(Path.Combine(good, "a.jpg"), s, _profile));
        // Unticked, its files would keep the usual place.
        Assert.Equal(DriveFiles.Relative(Path.Combine(good, "a.jpg"), _profile), OwnFolders.Relative(Path.Combine(good, "a.jpg"), s with { Folders = [] }, _profile));
    }

    [Fact]
    public void Backup_json_has_the_shared_shape_and_keeps_what_it_does_not_know()
    {
        Assert.False(_store.Backup().On);
        Directory.CreateDirectory(_store.DataDir!);
        File.WriteAllText(Path.Combine(_store.DataDir!, "backup.json"), """
            {"v":1,"on":true,"driveId":"d1","folders":["C:\\Users\\ada\\Pictures"],"kinds":"all","onBattery":true,"onMetered":false,"room":"tight",
             "lastTry":1800000000,"lastOk":1799990000,"failures":2,"wait":"wait_drive","safe":12,"waiting":3,"future":"kept"}
            """);
        var s = _store.Backup();
        Assert.Equal((true, "d1", "all", true, "tight", 1800000000L, 2, "wait_drive", 12, 3), (s.On, s.DriveId, s.Kinds, s.OnBattery, s.Room, s.LastTry, s.Failures, s.Wait, s.Safe, s.Waiting));
        Assert.Empty(s.Added);                          // a file from before "added" existed reads as none, never null
        _store.UpdateBackup(b => b with { Failures = 0 });
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(_store.DataDir!, "backup.json")));
        Assert.Equal("kept", doc.RootElement.GetProperty("future").GetString());
        foreach (string key in new[] { "v", "on", "driveId", "folders", "added", "kinds", "onBattery", "onMetered", "room", "lastTry", "lastOk", "failures", "wait", "safe", "waiting" })
            Assert.True(doc.RootElement.TryGetProperty(key, out _), key);
    }

    [Fact]
    public void The_two_locks_keep_a_move_and_a_backup_apart()
    {
        Assert.False(_store.IsLocked(MoveStore.MoveLock));
        using (var a = _store.TryLock(MoveStore.MoveLock))
        {
            Assert.NotNull(a);
            Assert.True(_store.IsLocked(MoveStore.MoveLock));
            Assert.False(_store.IsLocked(MoveStore.BackupLock));
            Assert.Null(_store.TryLock(MoveStore.MoveLock, tries: 1));
            Assert.Null(new MoveStore(_store.DataDir).TryLock(MoveStore.MoveLock, tries: 1));     // as another process would see it
        }
        Assert.False(_store.IsLocked(MoveStore.MoveLock));
        using var again = _store.TryLock(MoveStore.MoveLock);
        Assert.NotNull(again);
    }

    /// <summary>
    /// The least of an FTP server that FluentFTP will sign in to: with <c>tls</c> it accepts AUTH TLS with a
    /// self-signed certificate nobody can check; without, it refuses AUTH. It records every command it is sent.
    /// </summary>
    private sealed class FakeFtps : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly X509Certificate2? _cert;
        private readonly List<string> _seen = [];

        public FakeFtps(bool tls)
        {
            if (tls)
            {
                using var key = RSA.Create(2048);
                var req = new CertificateRequest("CN=someone-else.example", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                using var made = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
                _cert = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx, "x"), "x", X509KeyStorageFlags.Exportable);
                Fingerprint = Convert.ToHexStringLower(SHA256.HashData(_cert.RawData));
            }
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptAsync);
        }

        public int Port { get; }
        public string? Fingerprint { get; }
        public List<string> Seen { get { lock (_seen) return [.. _seen]; } }

        private async Task AcceptAsync()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    _ = Task.Run(() => ServeAsync(client));
                }
            }
            catch (Exception) { /* stopping */ }
        }

        private async Task ServeAsync(TcpClient client)
        {
            try
            {
                using var _ = client;
                Stream stream = client.GetStream();
                async Task Say(string line) => await stream.WriteAsync(Encoding.ASCII.GetBytes(line + "\r\n"), _stop.Token);
                async Task<string?> Hear()
                {
                    var sb = new StringBuilder();
                    var one = new byte[1];
                    while (true)
                    {
                        int n = await stream.ReadAsync(one, _stop.Token);
                        if (n == 0) return sb.Length > 0 ? sb.ToString() : null;
                        if (one[0] == '\n') return sb.ToString().TrimEnd('\r');
                        sb.Append((char)one[0]);
                    }
                }
                await Say("220 test server");
                while (await Hear() is { } line)
                {
                    lock (_seen) _seen.Add(line);
                    string verb = line.Split(' ')[0].ToUpperInvariant();
                    switch (verb)
                    {
                        case "AUTH" when _cert is not null:
                            await Say("234 go on");
                            var ssl = new SslStream(stream, leaveInnerStreamOpen: false);
                            await ssl.AuthenticateAsServerAsync(_cert, false, false);
                            stream = ssl;
                            break;
                        case "AUTH": await Say("502 not here"); break;
                        case "USER": await Say("331 password"); break;
                        case "PASS": await Say("230 welcome"); break;
                        case "FEAT": await Say("211-Features:\r\n EPSV\r\n SIZE\r\n211 End"); break;
                        case "SYST": await Say("215 UNIX Type: L8"); break;
                        case "PWD": await Say("257 \"/\" is the current directory"); break;
                        case "QUIT": await Say("221 bye"); return;
                        default: await Say("200 ok"); break;
                    }
                }
            }
            catch (Exception) { /* the client hung up, as it does when it refuses the certificate */ }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
            _cert?.Dispose();
            _stop.Dispose();
        }
    }
}
