using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ArkCleanup.Moving;
using ArkCleanup.Platform;
using ArkCleanup.Policy;

namespace ArkCleanup.Tests;

/// <summary>
/// The third round (move-spec/SPEC.md, "What every port tests" > "Third round"): the one plain answer, this PC's status
/// file and everyone else's, the Read me, Check my backup, and the room that is left. The cases, and what is thrown at
/// them, are those of the Mac's tests (test_backup.py, classes Family and SaidWhen).
/// </summary>
public sealed class MoveThirdRoundTests : IDisposable
{
    private const int MiB = 1024 * 1024;
    private const long Day = 86_400;
    private const string Pc = "TEST-PC";
    private static readonly DateTimeOffset Start = new(2026, 12, 15, 9, 30, 0, TimeSpan.Zero);
    private readonly string _base = Path.Combine(Path.GetTempPath(), "ark-round3-tests", Guid.NewGuid().ToString("N")[..10]);
    private readonly KnownFolders _known;
    private readonly string _profile;
    private readonly string _data;
    private string _drive;
    private readonly MoveStore _store;
    private TestTarget _target;
    private readonly ManualTime _time = new(Start);
    private TestDrives _drives;

    public MoveThirdRoundTests()
    {
        _known = KnownFolders.Rooted(_base, "ada");
        _profile = _known.UserProfile;
        _drive = Path.Combine(_base, "drive");
        _data = Path.Combine(_base, "data");
        Directory.CreateDirectory(_known.Pictures);
        Directory.CreateDirectory(_known.Videos);
        Directory.CreateDirectory(_drive);
        _store = new MoveStore(_data);
        _target = new TestTarget(_drive);
        _drives = new TestDrives(ArkCleanupPolicy.None, _drive, _target);
    }

    public void Dispose()
    {
        try { Directory.Delete(_base, recursive: true); } catch (IOException) { }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private long Now => _time.GetUtcNow().ToUnixTimeSeconds();

    private void Later(long seconds) => _time.Advance(TimeSpan.FromSeconds(seconds));

    /// <summary>A file on this PC, two days old by the test's clock unless told otherwise.</summary>
    private string Local(string rel, int bytes, int seed = 1, DateTime? when = null)
    {
        string path = Path.Combine(_profile, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var data = new byte[bytes];
        new Random(seed).NextBytes(data);
        File.WriteAllBytes(path, data);
        File.SetLastWriteTimeUtc(path, when ?? Start.UtcDateTime.AddDays(-2));
        return path;
    }

    private static string Sha(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    private string OnDrive(string rel, string device = Pc) => Path.Combine(_drive, "ARK Cleanup", device, rel.Replace('/', Path.DirectorySeparatorChar));

    private string Readme => Path.Combine(_drive, "ARK Cleanup", MoveCore.Readme);

    private string StatusFile(string folder = Pc) => Path.Combine(_drive, "ARK Cleanup", folder, MoveCore.Status);

    private Dictionary<string, (long Ticks, long Length)> DriveNow() =>
        Directory.EnumerateFiles(_drive, "*", SearchOption.AllDirectories).ToDictionary(f => f, f => (File.GetLastWriteTimeUtc(f).Ticks, new FileInfo(f).Length), StringComparer.Ordinal);

    /// <summary>The drive is checked (marker, Read me) and remembered; Back up by itself is turned on for Pictures and Videos.</summary>
    private async Task<DriveRecord> TurnOnAsync()
    {
        var marker = await DriveFiles.EnsureMarkerAsync(_target, TimeProvider.System, Ct);
        var d = new DriveRecord { Id = marker.Id, Label = "Test drive", Kind = DriveKind.Folder, Path = _drive, PluggedIn = true };
        _store.SaveDrive(d);
        _store.SaveBackup(new BackupSettings { On = true, DriveId = d.Id, Folders = [_known.Pictures, _known.Videos] });
        return d;
    }

    private BackupOptions Options(Func<bool>? alsoYield = null) => new() { Store = _store, Drives = _drives, Profile = _profile, Time = _time, AlsoYield = alsoYield };

    private BackupRunner Runner(Func<bool>? alsoYield = null) => new(Options(alsoYield));

    /// <summary>The screen's side, with a 24-hour clock and UTC so the words are the same on every machine.</summary>
    private BackupKeeper Keeper() => new(Options(), _known) { Culture = Clock("H:mm"), Zone = TimeZoneInfo.Utc };

    private static CultureInfo Clock(string shortTime)
    {
        var c = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        c.DateTimeFormat.ShortTimePattern = shortTime;
        return c;
    }

    /// <summary>Pictures of 1 MiB each, backed up by an automatic run.</summary>
    private async Task<string[]> BackedUpAsync(params string[] names)
    {
        await TurnOnAsync();
        var files = names.Select((n, i) => Local("Pictures/" + n, MiB, i + 1)).ToArray();
        var r = await Runner().RunAsync(false, null, Ct);
        Assert.Equal((names.Length, 0, ""), (r.Copied, r.Failed, r.Wait));
        return files;
    }

    /// <summary>One byte goes bad on the drive: the same length, other content.</summary>
    private byte[] Spoil(string rel)
    {
        string copy = OnDrive(rel);
        var data = File.ReadAllBytes(copy);
        data[data.Length / 2] ^= 0xFF;
        File.WriteAllBytes(copy, data);
        return data;
    }

    /// <summary>The index as it is written on the drive.</summary>
    private JsonArray IndexOnDrive() => JsonNode.Parse(File.ReadAllText(OnDrive(MoveCore.Index)))!["files"]!.AsArray();

    private JsonObject EntryOnDrive(string remote) => IndexOnDrive().Select(e => e!.AsObject()).Single(e => (string?)e["remote"] == remote);

    private List<string> RemotesOnDrive() => IndexOnDrive().Select(e => (string)e!["remote"]!).Order(StringComparer.Ordinal).ToList();

    private static long Seconds(JsonNode? iso) => MoveCore.IsoSeconds((string?)iso);

    private Task<CheckResult> CheckAsync(int maxFiles = MoveCore.CheckNowFiles, long maxBytes = MoveCore.CheckNowBytes) => Runner().CheckNowAsync(null, Ct, maxFiles, maxBytes);

    // ------------------------------------------------------------------------------------- the drive explains itself

    [Fact]
    public async Task The_drive_explains_itself()
    {
        byte[] text = Encoding.ASCII.GetBytes(MoveCore.ReadmeText());
        await BackedUpAsync("a.jpg");
        Assert.Equal(text, File.ReadAllBytes(Readme));                           // written when the drive is first checked
        var before = File.GetLastWriteTimeUtc(Readme);
        Later(MoveCore.AutoEvery);
        await Runner().RunAsync(false, null, Ct);
        Assert.Equal(before, File.GetLastWriteTimeUtc(Readme));                  // not written again while it says the same

        byte[] noted = [.. text, .. Encoding.ASCII.GetBytes("Granny: the blue drive is the backup, the red one is the spare.\r\n")];
        File.WriteAllBytes(Readme, noted);
        Later(MoveCore.AutoEvery);
        await Runner().RunAsync(false, null, Ct);
        Assert.Equal(noted, File.ReadAllBytes(Readme));                          // notes the family added to it are kept

        File.WriteAllText(Readme, MoveCore.ReadmeText().Replace("\r\n", "\n", StringComparison.Ordinal));
        before = File.GetLastWriteTimeUtc(Readme);
        Later(MoveCore.AutoEvery);
        await Runner().RunAsync(false, null, Ct);
        Assert.Equal(before, File.GetLastWriteTimeUtc(Readme));                  // other line ends: a text no version wrote, left alone

        byte[] older = Encoding.ASCII.GetBytes(MoveCore.ReadmeFirst + "\r\nAn older text of the app's own.\r\n");
        File.WriteAllBytes(Readme, older);
        Later(MoveCore.AutoEvery);
        await Runner().RunAsync(false, null, Ct);
        Assert.Equal(older, File.ReadAllBytes(Readme));                          // a text no version of the app wrote is left alone
        Later(MoveCore.AutoEvery);
        MoveCore.ReadmeOldHere.Value = [Convert.ToHexStringLower(SHA256.HashData(older))];
        try { await Runner().RunAsync(false, null, Ct); }
        finally { MoveCore.ReadmeOldHere.Value = null; }
        Assert.Equal(text, File.ReadAllBytes(Readme));                           // exactly a text an earlier version wrote: renewed

        File.WriteAllText(Readme, "Granny's notes about this disk.\n");
        Later(MoveCore.AutoEvery);
        await Runner().RunAsync(false, null, Ct);
        Assert.Equal("Granny's notes about this disk.\n", File.ReadAllText(Readme));     // someone's own file is left alone

        byte[] big = [.. older, .. new byte[64 * 1024]];
        File.WriteAllBytes(Readme, big);
        Later(MoveCore.AutoEvery);
        MoveCore.ReadmeOldHere.Value = [Convert.ToHexStringLower(SHA256.HashData(big))];
        try { await Runner().RunAsync(false, null, Ct); }
        finally { MoveCore.ReadmeOldHere.Value = null; }
        Assert.Equal(big, File.ReadAllBytes(Readme));                            // one longer than 64 KiB is not even read

        File.Delete(Readme);
        Later(MoveCore.AutoEvery);
        await Runner().RunAsync(false, null, Ct);
        Assert.Equal(text, File.ReadAllBytes(Readme));                           // a drive without one gets it back at the next run
    }

    [Fact]
    public async Task A_drive_from_before_this_round_gets_its_read_me_at_the_next_check()
    {
        await TurnOnAsync();
        File.Delete(Readme);                                                     // as a drive that was set up by an older version
        var marker = await DriveFiles.ReadMarkerAsync(_target, Ct);
        Assert.Equal(marker!.Id, (await DriveFiles.EnsureMarkerAsync(_target, TimeProvider.System, Ct)).Id);
        Assert.Equal(Encoding.ASCII.GetBytes(MoveCore.ReadmeText()), File.ReadAllBytes(Readme));
        File.WriteAllText(Readme, "Granny's notes about this disk.\n");
        await DriveFiles.EnsureMarkerAsync(_target, TimeProvider.System, Ct);
        Assert.Equal("Granny's notes about this disk.\n", File.ReadAllText(Readme));
    }

    [Fact]
    public async Task A_link_where_the_read_me_goes_is_never_written_through()
    {
        TestEnv.RequireLinks();
        await TurnOnAsync();
        string victim = Path.Combine(_profile, "victim.txt");
        File.WriteAllText(victim, "mine");
        File.Delete(Readme);
        File.CreateSymbolicLink(Readme, victim);
        Local("Pictures/a.jpg", MiB, 1);
        Assert.Equal(1, (await Runner().RunAsync(false, null, Ct)).Copied);
        Assert.Equal("mine", File.ReadAllText(victim));
        Assert.False(await DriveFiles.EnsureReadmeAsync(_target, Ct));
        Assert.Equal("mine", File.ReadAllText(victim));
        var again = await Runner().RunAsync(true, null, Ct);
        Assert.Equal((0, ""), (again.Failed, again.Wait));                       // and the run does not mind
    }

    // ------------------------------------------------------------------- this PC's status, and everyone on the drive

    [Fact]
    public async Task A_run_leaves_this_devices_status_and_reads_the_others()
    {
        await BackedUpAsync("a.jpg", "b.jpg");
        var mine = JsonNode.Parse(File.ReadAllText(StatusFile()))!;
        Assert.Equal(("ARK Cleanup", 1, Pc, "Windows"), ((string?)mine["app"], (int)mine["v"]!, (string?)mine["device"], (string?)mine["system"]));
        Assert.Equal((2L, 2L * MiB, 2L * MiB), ((long)mine["files"]!, (long)mine["bytes"]!, (long)mine["recent"]!));
        Assert.Equal(_store.Backup().LastOk, Seconds(mine["lastOk"]));
        Assert.True(Seconds(mine["written"]) > 0);

        string root = Path.Combine(_drive, "ARK Cleanup");
        (string Folder, string? Status)[] others =
        [
            ("Pixel 8", JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["app"] = "ARK Cleanup", ["v"] = 1, ["device"] = "Pixel 8", ["system"] = "Android", ["files"] = 4212, ["bytes"] = 38_000_000_000, ["recent"] = 3_000_000_000,
                ["lastOk"] = DriveFiles.IsoOf(Now - 3600),
            })),
            ("Home PC", JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["app"] = "ARK Cleanup", ["v"] = 1, ["device"] = "HOME-PC", ["system"] = "Windows", ["files"] = 880, ["bytes"] = 9_000_000_000, ["recent"] = 0,
                ["lastOk"] = DriveFiles.IsoOf(Now - 23 * Day),
            })),
            ("Old phone", null),
            ("Liar", new string('[', 5000)),
            ("Huge", new string(' ', MoveCore.StatusMaxBytes + 1)),
            ("Script", """{"device":"<img src=x onerror=alert(1)>","files":"many","lastOk":"soon"}"""),
        ];
        foreach (var (folder, status) in others)
        {
            Directory.CreateDirectory(Path.Combine(root, folder));
            if (status is not null) File.WriteAllText(Path.Combine(root, folder, MoveCore.Status), status);
        }
        Directory.CreateDirectory(Path.Combine(root, ".hidden"));
        File.WriteAllText(Path.Combine(root, ".hidden", MoveCore.Status), """{"device":"Hidden","files":1}""");
        if (TestEnv.CanCreateLinks)
        {
            // A folder that is a link to somewhere else is not read through.
            string elsewhere = Directory.CreateDirectory(Path.Combine(_base, "elsewhere")).FullName;
            File.WriteAllText(Path.Combine(elsewhere, MoveCore.Status), """{"device":"Elsewhere","files":3}""");
            Directory.CreateSymbolicLink(Path.Combine(root, "Linked"), elsewhere);
        }

        Later(MoveCore.AutoEvery);
        await Runner().RunAsync(false, null, Ct);
        var st = Keeper().Status();
        var rows = st.Family.ToDictionary(r => r.Folder, StringComparer.Ordinal);
        Assert.Equal(Pc, st.Family[0].Folder);                                   // this PC's own row comes first
        Assert.Equal(["Home PC", "Huge", "Liar", "Old phone", "Pixel 8", "Script", Pc], rows.Keys.Order(StringComparer.Ordinal));
        Assert.True(rows[Pc].Own);
        Assert.StartsWith("TEST-PC (this PC) · 2 files · ", rows[Pc].Line, StringComparison.Ordinal);
        Assert.Contains(" · safe as of today at ", rows[Pc].Line, StringComparison.Ordinal);
        Assert.Equal((4212L, false, "Android"), (rows["Pixel 8"].Files, rows["Pixel 8"].Late, rows["Pixel 8"].SystemName));
        Assert.EndsWith(" · safe as of today at 8:30", rows["Pixel 8"].Line, StringComparison.Ordinal);
        Assert.True(rows["Home PC"].Late);
        Assert.Equal("HOME-PC", rows["Home PC"].Device);
        Assert.EndsWith(" · not backed up for 23 days", rows["Home PC"].Line, StringComparison.Ordinal);
        foreach (string name in new[] { "Old phone", "Liar", "Huge" })
        {
            Assert.Equal((name, -1L, 0L), (rows[name].Device, rows[name].Files, rows[name].LastOk));
            Assert.Equal(name + " · no backup date yet", rows[name].Line);
        }
        Assert.Equal("<img src=x onerror=alert(1)>", rows["Script"].Device);     // kept as text; the screen must show it as text
        Assert.Equal((-1L, 0L), (rows["Script"].Files, rows["Script"].LastOk));
        Assert.Equal(_store.Backup().LastOk, st.FamilyAt);
        Assert.Equal("Everyone on Test drive", st.FamilyTitle);
        Assert.Equal("As of today at 10:30.", st.FamilyNote);
        Assert.Empty(Directory.EnumerateFiles(_drive, "*" + MoveCore.PartSuffix, SearchOption.AllDirectories));
        foreach (var (folder, status) in others)                                 // read, never written
            if (status is not null) Assert.Equal(status, File.ReadAllText(Path.Combine(root, folder, MoveCore.Status)));
        Assert.False(File.Exists(Path.Combine(root, "Old phone", MoveCore.Status)));
    }

    [Fact]
    public async Task Everyone_on_the_drive_belongs_to_that_drive_only()
    {
        await BackedUpAsync("a.jpg");
        var k = Keeper();
        var st = k.Status();
        Assert.Single(st.Family);
        Assert.Equal("As of today at 9:30. Other phones and computers at home can back up to Test drive too. Each gets its own folder and shows up here.", st.FamilyNote);

        Later(600);
        _store.UpdateBackup(b => b with { Damaged = 2, Lost = 1, LostNames = ["x.jpg"], CheckedAt = 5 });
        Assert.Null(k.Configure(s => s with { DriveId = "a-drive-nobody-checked" }));            // not a drive the app knows: refused
        Assert.Single(k.Status().Family);
        _store.SaveDrive(new DriveRecord { Id = "second", Label = "Second drive", Kind = DriveKind.Folder, Path = Path.Combine(_base, "second"), PluggedIn = true });
        var saved = k.Configure(s => s with { DriveId = "second" });
        Assert.NotNull(saved);
        st = k.Status();
        Assert.Empty(st.Family);                                                 // nothing is known of the new drive yet
        Assert.Equal((0L, "", ""), (st.FamilyAt, st.FamilyNote, st.Runway.Text));
        var s = _store.Backup();
        Assert.Equal((Now, 0L, 0L, 0L, 0L, 0, 0), (s.Since, s.LastOk, s.CheckedAt, s.Damaged, s.Lost, s.Safe, s.Failures));
        Assert.Empty(s.LostNames);
        Assert.Equal("first", st.Health);
    }

    [Fact]
    public async Task An_idle_run_leaves_the_drive_untouched_and_a_day_later_says_it_is_still_safe()
    {
        await BackedUpAsync("a.jpg");
        var first = JsonNode.Parse(File.ReadAllText(StatusFile()))!;
        var before = DriveNow();
        long written = _target.BytesWritten;
        Later(MoveCore.AutoEvery);
        Assert.Equal(0, (await Runner().RunAsync(false, null, Ct)).Copied);
        Assert.Equal(before, DriveNow());
        Assert.Equal(written, _target.BytesWritten);
        Later(Day);
        Assert.Equal(0, (await Runner().RunAsync(false, null, Ct)).Copied);
        var later = JsonNode.Parse(File.ReadAllText(StatusFile()))!;
        Assert.True(Seconds(later["lastOk"]) - Seconds(first["lastOk"]) >= Day);
        Assert.Equal(((long)first["files"]!, (long)first["bytes"]!), ((long)later["files"]!, (long)later["bytes"]!));
        Assert.Equal(_store.Backup().LastOk, Seconds(later["lastOk"]));
    }

    [Fact]
    public async Task A_status_file_that_cannot_be_read_is_written_again_and_decides_nothing()
    {
        string[] files = await BackedUpAsync("a.jpg");
        File.WriteAllText(StatusFile(), """{"device":"TEST-PC","system":"Windows","files":0,"bytes":0,"lastOk":"2099-01-01T00:00:00Z","remove":["Pictures/a.jpg"]}""");
        Later(MoveCore.AutoEvery);
        Assert.Equal(0, (await Runner().RunAsync(false, null, Ct)).Copied);       // the status file does not say what is backed up: the index does
        Assert.Equal(1L, (long)JsonNode.Parse(File.ReadAllText(StatusFile()))!["files"]!);
        File.WriteAllText(StatusFile(), "[");
        Later(MoveCore.AutoEvery);
        await Runner().RunAsync(false, null, Ct);
        Assert.Equal(Pc, (string?)JsonNode.Parse(File.ReadAllText(StatusFile()))!["device"]);
        Assert.True(File.Exists(files[0]) && File.Exists(OnDrive("Pictures/a.jpg")));
    }

    [Fact]
    public async Task What_this_pc_remembers_of_the_drive_is_only_ever_shown()
    {
        await BackedUpAsync("a.jpg");
        var before = DriveNow();
        string note = Path.Combine(_data, "family.json");
        Assert.True(File.Exists(note));
        string id = _store.Backup().DriveId;
        string[] spoiled =
        [
            "", "[", "[]", "null", "7", new string('[', 100_000), """{"driveId":"other","folders":[{"folder":"X","status":null}]}""",
            $$$"""{"driveId":"{{{id}}}","folders":"all"}""", $$$"""{"driveId":"{{{id}}}","at":"now","free":"lots","folders":[7,null,"x",{"folder":7},{"status":{}}]}""",
        ];
        foreach (string text in spoiled)
        {
            File.WriteAllText(note, text);
            var st = Keeper().Status();
            Assert.Empty(st.Family);
            Assert.Equal("", st.Runway.Text);
        }
        File.WriteAllText(note, $$$"""{"driveId":"{{{id}}}","at":{{{Now}}},"free":1,"folders":[{"folder":"../../Windows","status":{"device":"<b>x</b>","files":-1,"bytes":1e400,"recent":1.5}}]}""");
        var odd = Keeper().Status();
        Assert.Equal(("../../Windows", "<b>x</b>", -1L, -1L, -1L), (odd.Family[0].Folder, odd.Family[0].Device, odd.Family[0].Files, odd.Family[0].Bytes, odd.Family[0].Recent));
        Assert.Equal(before, DriveNow());
    }

    [Fact]
    public async Task Room_on_the_drive()
    {
        _target.Quota = 1L << 40;                                                // a drive that says how much room it has
        await BackedUpAsync("a.jpg");
        var st = Keeper().Status();
        Assert.True(st.Runway.Days >= 0);
        Assert.StartsWith("Test drive ", st.Runway.Text, StringComparison.Ordinal);
        Assert.False(st.Runway.Tight);

        string path = Path.Combine(_data, "family.json");
        var note = JsonNode.Parse(File.ReadAllText(path))!;
        note["free"] = MiB / 4;                                                  // a quarter of what the last 90 days added
        File.WriteAllText(path, note.ToJsonString());
        st = Keeper().Status();
        Assert.Equal(MoveCore.Runway(MiB / 4, MiB, "Test drive"), st.Runway);
        Assert.Equal("Test drive is filling up: room for about 3 more weeks of new files.", st.Runway.Text);
        Assert.True(st.Runway.Tight);
        note["free"] = -1;                                                       // a drive that does not say (FTP, a cloud folder)
        File.WriteAllText(path, note.ToJsonString());
        Assert.Equal("", Keeper().Status().Runway.Text);
    }

    [Fact]
    public async Task A_bigger_drive_carries_on_where_the_old_one_stopped()
    {
        await BackedUpAsync("a.jpg", "b.jpg");
        var d = _store.Drive(_store.Backup().DriveId)!;
        string old = _drive, bigger = Path.Combine(_base, "bigger");
        CopyFolder(Path.Combine(old, "ARK Cleanup"), Path.Combine(bigger, "ARK Cleanup"));      // what the Read me tells people to do
        _drive = bigger;
        _target = new TestTarget(bigger);
        _drives = new TestDrives(ArkCleanupPolicy.None, bigger, _target);
        var marker = await DriveFiles.EnsureMarkerAsync(_target, TimeProvider.System, Ct);       // the person chooses the bigger drive: it is checked
        Assert.Equal(d.Id, marker.Id);                                           // the marker came along, so it is the same drive to the app
        _store.SaveDrive(d with { Path = bigger });
        Local("Pictures/new.jpg", MiB, 9);
        Later(MoveCore.AutoEvery);
        var r = await Runner().RunAsync(false, null, Ct);
        Assert.Equal((1, 0), (r.Copied, r.Failed));                              // only what is new is copied
        Assert.True(File.Exists(Path.Combine(bigger, "ARK Cleanup", Pc, "Pictures", "new.jpg")));
        Assert.False(File.Exists(Path.Combine(old, "ARK Cleanup", Pc, "Pictures", "new.jpg")));
        Assert.Equal(3L, (long)JsonNode.Parse(File.ReadAllText(StatusFile()))!["files"]!);
    }

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string f in Directory.EnumerateFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
        foreach (string dir in Directory.EnumerateDirectories(from)) CopyFolder(dir, Path.Combine(to, Path.GetFileName(dir)));
    }

    // --------------------------------------------------------------------------------------- is everything safe?

    [Fact]
    public async Task The_one_plain_answer()
    {
        Local("Pictures/a.jpg", MiB, 1);
        var k = Keeper();
        var st = k.Status();
        Assert.Equal(("off", "Not backed up yet", "Set up backup"), (st.Health, st.Headline, st.Button));
        Assert.Null(k.Configure(s => s with { On = true }));                     // on, with no drive: refused
        Assert.False(_store.Backup().On);

        var marker = await DriveFiles.EnsureMarkerAsync(_target, TimeProvider.System, Ct);
        _store.SaveDrive(new DriveRecord { Id = marker.Id, Label = "Test drive", Kind = DriveKind.Folder, Path = _drive, PluggedIn = true });
        var on = k.Configure(s => s with { DriveId = marker.Id, On = true });
        Assert.Equal((true, Now), (on!.On, on.Since));
        Assert.Equal([_known.Pictures, _known.Videos], on.Folders);
        st = k.Status();
        Assert.Equal(("first", "The first backup is not finished yet"), (st.Health, st.Headline));
        Assert.Equal(1, (await Runner().RunAsync(false, null, Ct)).Copied);
        st = k.Status();
        Assert.Equal(("safe", "Everything is safe", ""), (st.Health, st.Headline, st.Button));
        Assert.Equal("1 file is on Test drive. Last backed up today at 9:30.", st.Sentence);

        _drives.FakePower.Charging = false;
        _drives.FakePower.Percent = 80;
        Local("Pictures/b.jpg", MiB, 2);
        Later(MoveCore.AutoEvery);
        Assert.Equal("wait_charger", (await Runner().RunAsync(false, null, Ct)).Wait);
        st = k.Status();
        Assert.Equal("waiting", st.Health);
        Assert.StartsWith("Waiting for the charger.", st.Sentence, StringComparison.Ordinal);
        Assert.Equal("Safe as of today at 9:30", st.Headline);

        Later(8 * Day);                                                          // a week on battery, away from home
        await Runner().RunAsync(false, null, Ct);
        st = k.Status();
        Assert.Equal(("late", 8L, "Back up now"), (st.Health, st.Days, st.Button));
        Assert.Equal("Not backed up for 8 days", st.Headline);
        Assert.Equal("Waiting for the charger. Anything new since then is only on this PC.", st.Sentence);

        _drives.FakePower.Charging = true;
        Assert.Equal(1, (await Runner().RunAsync(false, null, Ct)).Copied);
        Assert.Equal("safe", k.Status().Health);
    }

    [Fact]
    public async Task A_drive_that_stays_away_is_said_plainly()
    {
        await BackedUpAsync("a.jpg");
        _target.GoneFor = 1000;
        Later(9 * Day);
        Assert.Equal("wait_drive", (await Runner().RunAsync(false, null, Ct)).Wait);
        var st = Keeper().Status();
        Assert.Equal(("late", "Not backed up for 9 days"), (st.Health, st.Headline));
        Assert.Equal("Waiting for Test drive. Check that it is plugged in and switched on. Anything new since then is only on this PC.", st.Sentence);
        Assert.Single(st.Family);                                                // what the last run saw is still shown
        var found = await CheckAsync();
        Assert.Equal((0, MoveWords.ReasonGone, ""), (found.Checked, found.Error, found.Text));
    }

    [Fact]
    public async Task Photos_only_with_a_folder_of_papers_is_pointed_out()
    {
        Directory.CreateDirectory(_known.Documents);
        await TurnOnAsync();
        var k = Keeper();
        Assert.False(k.Status().KindsHint);
        Assert.NotNull(k.Configure(s => s with { Folders = [_known.Pictures, _known.Documents] }));
        Assert.True(k.Status().KindsHint);                                       // papers in Documents are not being copied: the screen says so
        Assert.NotNull(k.Configure(s => s with { Kinds = "all" }));
        Assert.False(k.Status().KindsHint);
    }

    // ----------------------------------------------------------------------------------------- check my backup

    [Fact]
    public async Task Check_my_backup_reads_copies_back_and_leaves_fresh_ones_alone()
    {
        string[] files = await BackedUpAsync("a.jpg", "b.jpg", "c.jpg");
        var found = await CheckAsync();
        Assert.Equal((0, "Every copy on Test drive was checked in the last 30 days."), (found.Checked, found.Text));
        Later(31 * Day);
        var before = files.Concat(new[] { "a.jpg", "b.jpg", "c.jpg" }.Select(n => OnDrive("Pictures/" + n))).ToDictionary(f => f, Sha, StringComparer.Ordinal);
        found = await CheckAsync();
        Assert.Equal((3, 0, 0, ""), (found.Checked, found.Damaged, found.Lost, found.Error));
        Assert.Equal("Checked 3 copies on Test drive. All of them are intact.", found.Text);
        Assert.All(IndexOnDrive(), e => Assert.Equal(Now, Seconds(e!["checked"])));
        Assert.Equal(Now, _store.Backup().CheckedAt);
        Assert.All(before, f => Assert.Equal(f.Value, Sha(f.Key)));
        Assert.Equal(0, (await CheckAsync()).Checked);                           // found right just now: left alone for 30 days
        var st = Keeper().Status();
        Assert.Equal("late", st.Health);                                         // (the clock ran a month on without a backup)
        Assert.Equal(("Last checked today at 9:30.", false, Now), (st.CheckLine, st.CheckBad, st.CheckedAt));
    }

    [Fact]
    public async Task A_helping_at_a_time()
    {
        await BackedUpAsync("a.jpg", "b.jpg", "c.jpg", "d.jpg");
        Later(31 * Day);
        Assert.Equal(3, (await CheckAsync(maxFiles: 3)).Checked);
        Assert.Equal(1, (await CheckAsync(maxFiles: 3)).Checked);                // the next helping takes what is left
        Later(31 * Day);
        Assert.Equal(2, (await CheckAsync(maxBytes: MiB + 1)).Checked);          // the copy that crosses the line is included
    }

    [Fact]
    public async Task A_damaged_copy_is_put_aside_and_copied_again()
    {
        string[] files = await BackedUpAsync("a.jpg", "c.jpg");
        byte[] bad = Spoil("Pictures/a.jpg");
        Later(31 * Day);
        var found = await CheckAsync();
        Assert.Equal((2, 1, 0), (found.Checked, found.Damaged, found.Lost));
        Assert.Equal("Checked 2 copies on Test drive. 1 could not be read back correctly.", found.Text);
        Assert.False(File.Exists(OnDrive("Pictures/a.jpg")));                    // out of the way of the good copy to come
        Assert.Equal(bad, File.ReadAllBytes(OnDrive("Pictures/a (damaged).jpg")));       // kept, not deleted
        Assert.Equal(["Pictures/c.jpg"], RemotesOnDrive());
        Assert.All(files, f => Assert.True(File.Exists(f)));                     // a check never removes an original

        var k = Keeper();
        var st = k.Status();
        Assert.Equal(("damaged", "Some copies on Test drive are damaged", "OK"), (st.Health, st.Headline, st.Button));
        Assert.Equal("1 copy could not be read back correctly. The original is still on this PC, so nothing is lost. If it happens again, the drive may be wearing out.", st.Sentence);
        Assert.Equal(1, (await Runner().RunAsync(true, null, Ct)).Copied);
        Assert.Equal(Sha(files[0]), Sha(OnDrive("Pictures/a.jpg")));             // the good copy has its own name again
        Assert.Equal(["Pictures/a.jpg", "Pictures/c.jpg"], RemotesOnDrive());
        Assert.Equal(bad, File.ReadAllBytes(OnDrive("Pictures/a (damaged).jpg")));
        Assert.Equal("damaged", k.Status().Health);                              // it stays said until the person has seen it
        var s = k.Acknowledge();
        Assert.Equal((0L, 0L), (s.Damaged, s.Lost));
        Assert.Empty(s.LostNames);
        Assert.Equal("safe", k.Status().Health);
    }

    [Fact]
    public async Task A_copy_put_aside_twice_keeps_both()
    {
        string[] files = await BackedUpAsync("a.jpg");
        byte[] first = Spoil("Pictures/a.jpg");
        Later(31 * Day);
        Assert.Equal(1, (await CheckAsync()).Damaged);
        Assert.Equal(1, (await Runner().RunAsync(true, null, Ct)).Copied);
        byte[] second = Spoil("Pictures/a.jpg");
        second[0] ^= 0x55;
        File.WriteAllBytes(OnDrive("Pictures/a.jpg"), second);
        Later(31 * Day);
        Assert.Equal(1, (await CheckAsync()).Damaged);
        Assert.Equal(first, File.ReadAllBytes(OnDrive("Pictures/a (damaged).jpg")));
        Assert.Equal(second, File.ReadAllBytes(OnDrive("Pictures/a (damaged 2).jpg")));
        Assert.True(File.Exists(files[0]));
        Assert.Equal(2L, _store.Backup().Damaged);
    }

    [Fact]
    public async Task A_copy_that_went_missing_is_copied_again()
    {
        string[] files = await BackedUpAsync("a.jpg");
        File.Delete(OnDrive("Pictures/a.jpg"));
        Later(31 * Day);
        var found = await CheckAsync();
        Assert.Equal((1, 1, 0), (found.Checked, found.Damaged, found.Lost));
        Assert.Equal(1, (await Runner().RunAsync(true, null, Ct)).Copied);
        Assert.Equal(Sha(files[0]), Sha(OnDrive("Pictures/a.jpg")));
    }

    [Fact]
    public async Task A_damaged_copy_whose_original_is_gone_is_reported_and_left_alone()
    {
        string[] files = await BackedUpAsync("a.jpg", "c.jpg");
        byte[] bad = Spoil("Pictures/a.jpg");
        File.Delete(files[0]);                                                   // as after Make room: the drive has the only copy
        Later(31 * Day);
        var found = await CheckAsync();
        Assert.Equal((2, 0, 1), (found.Checked, found.Damaged, found.Lost));
        Assert.Equal(["a.jpg"], found.Names);
        Assert.Equal(bad, File.ReadAllBytes(OnDrive("Pictures/a.jpg")));         // what is left of it is not touched
        var entry = EntryOnDrive("Pictures/a.jpg");
        Assert.Equal(Now, Seconds(entry["damaged"]));
        Assert.False(entry.ContainsKey("checked"));
        var st = Keeper().Status();
        Assert.Equal(("damaged", 1L), (st.Health, st.Settings.Lost));
        Assert.Equal("1 file could not be read back correctly, and it is no longer on this PC: a.jpg. The drive may be wearing out. Copy your ARK Cleanup folder to a new drive soon.",
            st.Sentence);
        string noted = (string)entry["damaged"]!;
        Later(31 * Day);
        var again = await CheckAsync();
        Assert.Equal((1, 0, 0), (again.Checked, again.Damaged, again.Lost));     // a month on only the sound copy is read again; the damaged one is not counted twice
        Assert.Equal(noted, (string?)EntryOnDrive("Pictures/a.jpg")["damaged"]);
        Assert.Equal(1L, _store.Backup().Lost);
        Assert.Equal(bad, File.ReadAllBytes(OnDrive("Pictures/a.jpg")));
        Assert.Equal(["Pictures/a.jpg", "Pictures/c.jpg"], RemotesOnDrive());
    }

    [Fact]
    public async Task A_damaged_copy_of_an_edited_file_gives_way_to_the_version_on_this_pc()
    {
        string[] files = await BackedUpAsync("a.jpg", "b.jpg");
        byte[] badA = Spoil("Pictures/a.jpg");
        byte[] badB = Spoil("Pictures/b.jpg");
        Local("Pictures/a.jpg", MiB, 77, Start.UtcDateTime.AddHours(-1));        // edited since: the file here is newer than its copy
        Local("Pictures/b.jpg", MiB, 78);                                        // other content with the very same size and date
        Later(31 * Day);
        var found = await CheckAsync();
        Assert.Equal((2, 2, 0), (found.Checked, found.Damaged, found.Lost));     // the files are still on this PC
        Assert.Empty(found.Names);
        Assert.Equal(badA, File.ReadAllBytes(OnDrive("Pictures/a (damaged).jpg")));       // put aside, not deleted
        Assert.Equal(badB, File.ReadAllBytes(OnDrive("Pictures/b (damaged).jpg")));
        Assert.Equal(2, (await Runner().RunAsync(true, null, Ct)).Copied);
        Assert.Equal(Sha(files[0]), Sha(OnDrive("Pictures/a.jpg")));             // the version on this PC has the copy's name
        Assert.Equal(Sha(files[1]), Sha(OnDrive("Pictures/b.jpg")));
    }

    [Fact]
    public async Task A_link_where_the_original_was_does_not_stand_in_either()
    {
        TestEnv.RequireLinks();
        string[] files = await BackedUpAsync("a.jpg");
        string sound = Path.Combine(_base, "a-copy.jpg");
        File.Copy(files[0], sound);
        File.SetLastWriteTimeUtc(sound, File.GetLastWriteTimeUtc(files[0]));
        Spoil("Pictures/a.jpg");
        File.Delete(files[0]);
        File.CreateSymbolicLink(files[0], sound);
        Later(31 * Day);
        var found = await CheckAsync();
        Assert.Equal((0, 1), (found.Damaged, found.Lost));
        Assert.True(File.Exists(OnDrive("Pictures/a.jpg")));
    }

    [Fact]
    public async Task A_link_where_a_copy_was_is_skipped_never_judged_and_never_followed()
    {
        TestEnv.RequireLinks();
        string[] files = await BackedUpAsync("a.jpg", "b.jpg");
        string[] sums = files.Select(Sha).ToArray();
        string elsewhere = Path.Combine(_base, "elsewhere.jpg");
        File.Copy(files[0], elsewhere);
        File.Delete(OnDrive("Pictures/a.jpg"));
        File.CreateSymbolicLink(OnDrive("Pictures/a.jpg"), elsewhere);           // the right bytes, but not a copy on the drive
        File.Delete(OnDrive("Pictures/b.jpg"));
        File.CreateSymbolicLink(OnDrive("Pictures/b.jpg"), files[0]);            // the wrong bytes, through a link into this PC
        Later(31 * Day);
        var found = await CheckAsync();
        // SPEC.md "Check my backup", One copy: a link there is never looked through, so the copy is left unjudged and
        // counted as skipped, like a read the drive refuses.
        Assert.Equal((0, 0, 0, 2), (found.Checked, found.Damaged, found.Lost, found.Skipped));
        Assert.Empty(found.Names);
        Assert.Equal(elsewhere, new FileInfo(OnDrive("Pictures/a.jpg")).LinkTarget);     // never put aside: the links stay as they were
        Assert.Equal(files[0], new FileInfo(OnDrive("Pictures/b.jpg")).LinkTarget);
        Assert.False(File.Exists(OnDrive("Pictures/a (damaged).jpg")));
        Assert.False(File.Exists(OnDrive("Pictures/b (damaged).jpg")));
        Assert.Equal(["Pictures/a.jpg", "Pictures/b.jpg"], RemotesOnDrive());   // the entries stay, unmarked
        Assert.All(RemotesOnDrive(), r => Assert.False(EntryOnDrive(r).ContainsKey("damaged")));
        Assert.Equal((0L, 0L), (_store.Backup().Damaged, _store.Backup().Lost));
        Assert.NotEqual("damaged", Keeper().Status().Health);
        Assert.Equal(sums, files.Select(Sha).ToArray());                         // nothing was read or written through a link
        Assert.Equal(sums[0], Sha(elsewhere));
        Assert.All(files, f => Assert.True(File.Exists(f)));
    }

    [Fact]
    public async Task A_link_at_a_copys_place_on_a_folder_drive_is_skipped_and_never_followed()
    {
        TestEnv.RequireLinks();
        string[] files = await BackedUpAsync("a.jpg", "c.jpg");
        string[] sums = files.Select(Sha).ToArray();
        File.Delete(OnDrive("Pictures/a.jpg"));
        File.CreateSymbolicLink(OnDrive("Pictures/a.jpg"), files[0]);            // the original itself, through a link
        File.Delete(OnDrive("Pictures/c.jpg"));
        File.CreateSymbolicLink(OnDrive("Pictures/c.jpg"), files[1]);
        File.Delete(files[1]);                                                   // as after Make room: c.jpg was only on the drive
        Later(31 * Day);

        // The drive as the app opens it (not the tests' stand-in): its own folder target refuses every link.
        var drive = new FolderTarget(_drive);
        var index = await DriveFiles.ReadIndexAsync(drive, Pc, Ct);
        var found = await BackupCheck.RunAsync(new CheckOptions
        {
            Target = drive, Index = index, Device = Pc, Store = _store, DriveId = _store.Backup().DriveId, NowS = Now,
            Folders = [_known.Pictures, _known.Videos], Kinds = "memories",
        }, Ct);
        Assert.Equal((0, 0, 0, 2), (found.Checked, found.Damaged, found.Lost, found.Skipped));     // neither damaged nor lost: unjudged
        Assert.Empty(found.Names);
        Assert.Equal(["Pictures/a.jpg", "Pictures/c.jpg"], RemotesOnDrive());
        Assert.All(RemotesOnDrive(), r => Assert.False(EntryOnDrive(r).ContainsKey("damaged")));
        Assert.Equal(files[0], new FileInfo(OnDrive("Pictures/a.jpg")).LinkTarget);
        Assert.Equal(files[1], new FileInfo(OnDrive("Pictures/c.jpg")).LinkTarget);
        Assert.False(File.Exists(OnDrive("Pictures/a (damaged).jpg")));
        Assert.Equal(sums[0], Sha(files[0]));                                    // the original was never read or written through the link
        Assert.Equal((0L, 0L), (_store.Backup().Damaged, _store.Backup().Lost));
        Assert.Equal(0, (await Runner().RunAsync(true, null, Ct)).Copied);      // still in the index: nothing is copied over or beside the link
        Assert.Equal(files[0], new FileInfo(OnDrive("Pictures/a.jpg")).LinkTarget);
        Assert.Equal(sums[0], Sha(files[0]));
    }

    [Fact]
    public async Task A_file_an_open_app_keeps_in_use_waits_and_never_makes_the_backup_late()
    {
        await TurnOnAsync();
        _store.UpdateBackup(b => b with { Since = Now });
        string held = Local("Pictures/mail.jpg", MiB, 1);
        Local("Pictures/a.jpg", MiB, 2);
        using (new FileStream(held, FileMode.Open, FileAccess.ReadWrite, FileShare.None))    // an app keeps it open, as Outlook its mail file
        {
            long first = Now;
            var r = await Runner().RunAsync(false, null, Ct);
            Assert.Equal((1, 0, 1, ""), (r.Copied, r.Failed, r.Waiting, r.Wait));
            var s = _store.Backup();
            Assert.Equal((first, first, 0, 1), (s.LastTry, s.LastOk, s.Failures, s.Waiting));     // not a failed file: lastOk moves on
            for (int day = 0; day < 8; day++)                                    // a week and a day with the app open
            {
                Local("Pictures/day" + day + ".jpg", MiB, 100 + day);
                Later(Day);
                r = await Runner().RunAsync(false, null, Ct);
                Assert.Equal((1, 0, 1), (r.Copied, r.Failed, r.Waiting));
            }
            s = _store.Backup();
            Assert.Equal((Now, 0, 1), (s.LastOk, s.Failures, s.Waiting));
            var st = Keeper().Status();
            Assert.Equal(("waiting", "1 new file is waiting"), (st.Health, st.Headline));     // said as waiting, never late
            Assert.DoesNotContain(RemotesOnDrive(), x => x.EndsWith("mail.jpg", StringComparison.Ordinal));
        }
        Later(MoveCore.AutoEvery);
        var after = await Runner().RunAsync(false, null, Ct);                    // the app was closed: the next run copies it
        Assert.Equal((1, 0, 0), (after.Copied, after.Failed, after.Waiting));
        Assert.Equal(Sha(held), Sha(OnDrive("Pictures/mail.jpg")));
        Assert.Equal("safe", Keeper().Status().Health);
    }

    [Fact]
    public async Task A_drive_that_stops_answering_is_not_called_damaged()
    {
        await BackedUpAsync("a.jpg");
        Later(31 * Day);
        _target.OnRead = path => path.EndsWith("a.jpg", StringComparison.Ordinal) ? throw new DriveGoneException() : null;
        var found = await CheckAsync();
        Assert.Equal((0, 0, 0, "", true), (found.Checked, found.Damaged, found.Lost, found.Error, found.Gone));
        Assert.False(EntryOnDrive("Pictures/a.jpg").ContainsKey("checked"));
        Assert.Equal(0L, _store.Backup().Damaged);
        Assert.True(File.Exists(OnDrive("Pictures/a.jpg")));
    }

    [Fact]
    public async Task One_bad_read_is_not_enough()
    {
        await BackedUpAsync("a.jpg");
        Later(31 * Day);
        int calls = 0;
        _target.OnRead = path => path.EndsWith("a.jpg", StringComparison.Ordinal) && ++calls == 1 ? new MemoryStream(new byte[MiB]) : null;   // the right length, the wrong bytes, once
        var found = await CheckAsync();
        Assert.Equal((1, 0, 0, 2), (found.Checked, found.Damaged, found.Lost, calls));
        Assert.True(EntryOnDrive("Pictures/a.jpg").ContainsKey("checked"));
    }

    [Fact]
    public async Task A_check_that_is_stopped_judges_nothing_more()
    {
        string[] files = await BackedUpAsync("a.jpg", "b.jpg", "c.jpg");
        Spoil("Pictures/b.jpg");
        long checkedAt = _store.Backup().CheckedAt;
        Later(31 * Day);
        int opened = 0;
        IDisposable? move = null;
        _target.OnRead = path =>
        {
            if (path.EndsWith(".jpg", StringComparison.Ordinal) && ++opened == 2) move = _store.TryLock(MoveStore.MoveLock);     // a move asks for the drive after the first copy
            return null;
        };
        CheckResult found;
        try { found = await CheckAsync(); }
        finally { move?.Dispose(); }
        Assert.Equal((1, 0, 0, false), (found.Checked, found.Damaged, found.Lost, found.Complete));
        Assert.Equal((0L, checkedAt), (_store.Backup().Damaged, _store.Backup().CheckedAt));      // a check cut short is not dated
        _target.OnRead = null;
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var stopped = await Runner().CheckNowAsync(null, cts.Token);
        Assert.Equal((0, 0, 0), (stopped.Checked, stopped.Damaged, stopped.Lost));
        Assert.True(File.Exists(OnDrive("Pictures/b.jpg")));
        Assert.All(files, f => Assert.True(File.Exists(f)));
    }

    [Fact]
    public async Task The_index_cannot_make_the_check_touch_anything_outside_the_device_folder()
    {
        string[] files = await BackedUpAsync("a.jpg");
        string outside = Path.Combine(_drive, "keep.txt");
        File.WriteAllText(outside, "not ours");
        string other = Path.Combine(_drive, "ARK Cleanup", "Pixel 8", "Pictures", "theirs.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.WriteAllText(other, "someone else's");
        string indexPath = OnDrive(MoveCore.Index);
        var index = JsonNode.Parse(File.ReadAllText(indexPath))!;
        var list = index["files"]!.AsArray();
        string good = list[0]!.ToJsonString();
        JsonObject With(string key, JsonNode? value)
        {
            var e = JsonNode.Parse(good)!.AsObject();
            e[key] = value;
            return e;
        }
        foreach (string remote in new[] { "../../keep.txt", "../Pixel 8/Pictures/theirs.jpg", "/etc/hosts", "Pictures\\a.jpg", "", "Pictures/./a.jpg", "Pictures//a.jpg", "C:/Windows/win.ini" })
            list.Add(With("remote", remote));
        list.Add(With("sha256", "short"));
        list.Add(With("size", -1));
        list.Add(With("remote", null));
        list.Add(With("sha256", null));
        File.WriteAllText(indexPath, index.ToJsonString());
        Later(31 * Day);
        var before = DriveNow();
        var found = await CheckAsync();
        // Only the sound entries are looked at. "C:/Windows/win.ini" is a sound name for a file inside the device folder
        // (ARK Cleanup/TEST-PC/C:/Windows/win.ini): there is none, the original it names is still good, so the entry just leaves.
        Assert.Equal((2, 1, 0), (found.Checked, found.Damaged, found.Lost));
        Assert.Empty(found.Names);
        Assert.Equal("not ours", File.ReadAllText(outside));
        Assert.Equal("someone else's", File.ReadAllText(other));
        Assert.True(File.Exists(files[0]) && File.Exists(OnDrive("Pictures/a.jpg")));
        var after = DriveNow();
        Assert.Equal(before.Keys.Order(StringComparer.Ordinal), after.Keys.Order(StringComparer.Ordinal));        // nothing renamed, nothing made
        Assert.All(before.Where(f => !f.Key.EndsWith(MoveCore.Index, StringComparison.Ordinal)), f => Assert.Equal(f.Value, after[f.Key]));

        // An index that is not one (an entry that is no entry, a size that is text) is not acted on at all.
        list.Add(With("size", "1048576"));
        list.Add("not an entry");
        File.WriteAllText(indexPath, index.ToJsonString());
        Later(31 * Day);
        found = await CheckAsync();
        Assert.Equal((0, 0, 0), (found.Checked, found.Damaged, found.Lost));
        Assert.Equal("not ours", File.ReadAllText(outside));
        Assert.Equal("someone else's", File.ReadAllText(other));
        Assert.True(File.Exists(files[0]) && File.Exists(OnDrive("Pictures/a.jpg")));
    }

    [Fact]
    public async Task An_automatic_run_checks_a_little_once_a_day()
    {
        await BackedUpAsync("a.jpg", "b.jpg");
        Assert.Equal(Now, _store.Backup().CheckedAt);                            // the first run looked, and found nothing old enough
        Later(31 * Day);
        var seen = new List<CheckProgress>();
        Assert.Equal(0, (await Runner().RunAsync(false, null, Ct, null, new SyncProgress<CheckProgress>(seen.Add))).Copied);
        Assert.All(IndexOnDrive(), e => Assert.Equal(Now, Seconds(e!["checked"])));     // an automatic run read both back
        Assert.Equal([new CheckProgress(0, 2), new CheckProgress(1, 2), new CheckProgress(2, 2)], seen);
        long first = _store.Backup().CheckedAt;
        Assert.Equal(Now, first);
        Later(MoveCore.AutoEvery);
        await Runner().RunAsync(false, null, Ct);
        Assert.Equal(first, _store.Backup().CheckedAt);                          // not again within the day
        Later(-2 * Day);                                                         // the clock went backwards: it looks again
        await Runner().RunAsync(false, null, Ct);
        Assert.Equal(Now, _store.Backup().CheckedAt);
    }

    [Fact]
    public async Task An_automatic_check_that_gives_way_to_a_move_is_not_dated()
    {
        await BackedUpAsync("a.jpg", "b.jpg");
        long checkedAt = _store.Backup().CheckedAt;
        Later(31 * Day);
        IDisposable? move = null;
        _target.OnRead = path =>
        {
            if (path.EndsWith(".jpg", StringComparison.Ordinal)) move ??= _store.TryLock(MoveStore.MoveLock);     // a move by hand asks for the drive
            return null;
        };
        try
        {
            var r = await Runner().RunAsync(false, null, Ct);
            Assert.Equal((0, ""), (r.Failed, r.Wait));                           // the run itself was done, and stays done
            Assert.NotNull(move);
        }
        finally { move?.Dispose(); }
        Assert.DoesNotContain(IndexOnDrive(), e => e!.AsObject().ContainsKey("checked"));   // it stepped aside within the copy it was reading
        Assert.Equal((Now, checkedAt), (_store.Backup().LastOk, _store.Backup().CheckedAt));    // and a check cut short is not dated
        _target.OnRead = null;
        Later(MoveCore.AutoEvery);
        await Runner().RunAsync(false, null, Ct);
        Assert.Equal(Now, _store.Backup().CheckedAt);                            // the next run's check goes through, and is
        Assert.All(IndexOnDrive(), e => Assert.Equal(Now, Seconds(e!["checked"])));
    }

    [Fact]
    public async Task Back_up_now_does_not_wait_for_a_check()
    {
        await BackedUpAsync("a.jpg");
        Later(31 * Day);
        await Runner().RunAsync(true, null, Ct);
        Assert.False(EntryOnDrive("Pictures/a.jpg").ContainsKey("checked"));     // Back up now copies and is done; the check has its own button
    }

    [Fact]
    public async Task Check_my_backup_from_the_screen_works_in_the_background_and_copies_again()
    {
        string[] files = await BackedUpAsync("a.jpg");
        Spoil("Pictures/a.jpg");
        Later(31 * Day);
        using var reading = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        int reads = 0;
        _target.OnRead = path =>
        {
            if (path.EndsWith("a.jpg", StringComparison.Ordinal) && Interlocked.Increment(ref reads) == 1)
            {
                reading.Set();
                go.Wait(TimeSpan.FromSeconds(30));
            }
            return null;
        };
        var k = Keeper();
        int changes = 0;
        k.Changed += () => Interlocked.Increment(ref changes);
        Assert.True(k.StartCheck());
        Assert.True(reading.Wait(TimeSpan.FromSeconds(30), Ct));
        var st = k.Status();
        Assert.True(st.Running);
        Assert.Equal(("check", "working", "Checking your backup"), (st.Job, st.Health, st.Headline));
        Assert.Equal(new CheckProgress(0, 1), st.Checking);
        Assert.Equal(("Checking: 0 of 1", "Checking: 0 of 1", ""), (st.Progress, st.Sentence, st.CheckLine));
        Assert.False(k.StartCheck());                                            // one job at a time
        Assert.False(k.StartBackup());
        Assert.False(k.StartRoom());
        go.Set();
        await k.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(60), Ct);

        st = k.Status();
        Assert.False(st.Running);
        Assert.Null(st.Checking);
        Assert.Equal((1, 1, 0, ""), (st.Checked!.Checked, st.Checked.Damaged, st.Checked.Lost, st.Checked.Error));
        Assert.Equal(Sha(files[0]), Sha(OnDrive("Pictures/a.jpg")));             // the copy was made again straight away
        Assert.Equal("Checked 1 copy on Test drive. 1 could not be read back correctly.", st.Checked.Text);
        Assert.Equal((st.Checked.Text, true), (st.CheckLine, st.CheckBad));
        Assert.Equal(("damaged", "OK"), (st.Health, st.Button));
        Assert.True(changes >= 2);
        k.Acknowledge();
        Assert.Equal("safe", k.Status().Health);
    }

    [Fact]
    public async Task A_check_that_cannot_run_says_why()
    {
        var k = Keeper();
        Assert.True(k.StartCheck());
        await k.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var st = k.Status();
        Assert.Equal((MoveWords.ChooseDriveFirst, "Could not check your backup: choose a drive first.", true), (st.Checked!.Error, st.CheckLine, st.CheckBad));

        await BackedUpAsync("a.jpg");
        using (_store.TryLock(MoveStore.MoveLock))
            Assert.Equal(MoveWords.BusyWithMove, (await CheckAsync()).Error);
        using (_store.TryLock(MoveStore.BackupLock))
            Assert.Equal(MoveWords.BusyWithBackup, (await CheckAsync()).Error);
        _drives.NeedsSignIn = true;
        Assert.Equal(MoveWords.ReasonSignIn, (await CheckAsync()).Error);
        _drives.NeedsSignIn = false;
        _drives = new TestDrives(new ArkCleanupPolicy { AllowBackup = false }, _drive, _target);
        var refused = await CheckAsync();
        Assert.True(refused.ByPolicy);
        Assert.False(Keeper().Status().Allowed);
    }

    [Fact]
    public async Task The_screen_changes_only_what_the_person_can_change()
    {
        await BackedUpAsync("a.jpg");
        var k = Keeper();
        var was = _store.Backup();
        var saved = k.Configure(s => s with
        {
            LastOk = 0, Since = 1, Safe = 99, Damaged = 5, LostNames = ["x"], Wait = "full", Kinds = "everything", Room = "always", OnBattery = true,
        });
        Assert.Equal((was.LastOk, was.Since, was.Safe, 0L, ""), (saved!.LastOk, saved.Since, saved.Safe, saved.Damaged, saved.Wait));
        Assert.Empty(saved.LostNames);
        Assert.Equal(("memories", "never", true), (saved.Kinds, saved.Room, saved.OnBattery));
        var kept = _store.Backup();
        Assert.Equal((was.LastOk, was.Safe, 0L, true), (kept.LastOk, kept.Safe, kept.Damaged, kept.OnBattery));

        Later(10 * Day);                                                         // switched off for a while, then on again: the days count from now
        Assert.NotNull(k.Configure(s => s with { On = false }));
        Assert.Equal(("off", "Set up backup"), (k.Status().Health, k.Status().Button));
        var on = k.Configure(s => s with { On = true });
        Assert.Equal((Now, 0L, was.LastOk), (on!.Since, on.LastTry, on.LastOk));
        Assert.Equal(("safe", 0L), (k.Status().Health, k.Status().Days));

        _drives = new TestDrives(new ArkCleanupPolicy { AllowBackup = false }, _drive, _target);
        var held = Keeper();
        Assert.NotNull(held.Configure(s => s with { On = false }));
        Assert.Null(held.Configure(s => s with { On = true }));                  // the organisation has it turned off
        Assert.False(_store.Backup().On);
    }

    [Fact]
    public async Task Make_room_now_from_the_screen_says_what_it_did()
    {
        string[] files = await BackedUpAsync("a.jpg");
        string sum = Sha(files[0]);
        var k = Keeper();
        Assert.Equal("", k.Status().MadeLine);
        Assert.True(k.StartRoom());
        await k.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(60), Ct);
        var st = k.Status();
        Assert.Equal((1, MoveWords.RoomResult(MiB, "Test drive")), (st.Made!.Removed, st.MadeLine));
        Assert.False(File.Exists(files[0]));
        Assert.Equal(sum, Sha(OnDrive("Pictures/a.jpg")));
        Assert.True(k.StartRoom());
        await k.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(60), Ct);
        Assert.Equal(MoveWords.RoomNowNothing, k.Status().MadeLine);
        using (_store.TryLock(MoveStore.MoveLock))
        {
            Assert.True(k.StartRoom());
            await k.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(60), Ct);
            Assert.Equal("Could not make room: ARK Cleanup is busy with another move; try again in a moment.", k.Status().MadeLine);
        }
    }

    [Fact]
    public async Task Settings_from_before_this_round_read_as_they_were()
    {
        await TurnOnAsync();
        string path = Path.Combine(_data, "backup.json");
        var old = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        foreach (string key in new[] { "since", "checkedAt", "damaged", "lost", "lostNames", "cannot", "cannotWhy", "cannotNames" }) old.Remove(key);
        Assert.True(old.ContainsKey("driveId"));
        File.WriteAllText(path, old.ToJsonString());
        var s = _store.Backup();
        Assert.Equal((0L, 0L, 0L, 0L, 0L, ""), (s.Since, s.CheckedAt, s.Damaged, s.Lost, s.Cannot, s.CannotWhy));
        Assert.Empty(s.LostNames);
        Assert.Empty(s.CannotNames);
        Assert.True(s.On);

        old["since"] = "x";
        old["checkedAt"] = 1.5;
        old["damaged"] = -3;
        old["lost"] = true;
        old["lostNames"] = new JsonArray("a", 7, "b", null, new JsonArray("x"), "c", "d");
        old["cannot"] = -2;
        old["cannotWhy"] = "wet";
        old["cannotNames"] = new JsonArray("x.mov", 3, "y.mov", "z.mov", "w.mov");
        File.WriteAllText(path, old.ToJsonString());
        s = _store.Backup();
        Assert.Equal((0L, 0L, 0L, 0L, 0L, ""), (s.Since, s.CheckedAt, s.Damaged, s.Lost, s.Cannot, s.CannotWhy));
        Assert.Equal(["a", "b", "c"], s.LostNames);
        Assert.Equal(["x.mov", "y.mov", "z.mov"], s.CannotNames);
        Assert.Equal((true, old["driveId"]!.GetValue<string>()), (s.On, s.DriveId));
        Assert.Contains(Keeper().Status().Health, new[] { "first", "late" });

        old["lostNames"] = "none";
        old["damaged"] = new JsonObject { ["n"] = 4 };
        old["cannot"] = "4";
        old["cannotWhy"] = 7;
        old["cannotNames"] = "none";
        File.WriteAllText(path, old.ToJsonString());
        s = _store.Backup();
        Assert.Empty(s.LostNames);
        Assert.Empty(s.CannotNames);
        Assert.Equal((0L, 0L, "", true), (s.Damaged, s.Cannot, s.CannotWhy, s.On));

        // And what this round writes is read back as written.
        _store.UpdateBackup(b => b with { Since = 5, CheckedAt = 6, Damaged = 7, Lost = 8, LostNames = ["x.jpg", "y.jpg"], Cannot = 9, CannotWhy = "fat32", CannotNames = ["long.mov"] });
        s = _store.Backup();
        Assert.Equal((5L, 6L, 7L, 8L, 9L, "fat32"), (s.Since, s.CheckedAt, s.Damaged, s.Lost, s.Cannot, s.CannotWhy));
        Assert.Equal(["x.jpg", "y.jpg"], s.LostNames);
        Assert.Equal(["long.mov"], s.CannotNames);
    }

    [Fact]
    public void A_file_that_is_copied_again_starts_without_what_a_check_noted()
    {
        using var doc = JsonDocument.Parse("""{"checked":"2026-12-01T00:00:00Z","damaged":"2026-12-02T00:00:00Z","note":"kept"}""");
        var old = doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);
        var fresh = BackupCheck.FreshExtra(old)!;
        Assert.Equal(["note"], fresh.Keys);
        Assert.Equal(3, old.Count);
        Assert.Null(BackupCheck.FreshExtra(null));
        Assert.Null(BackupCheck.FreshExtra(old.Where(p => p.Key != "note").ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal)));
    }

    // ------------------------------- what the review of the Mac reference found (2026-12-15), as test_backup.py Family
    // A check calls nothing damaged on a drive that has gone away; a damaged copy never goes on counting as safe; a file
    // that cannot be copied is said, and does not make the backup late; one bad entry, a busy lock or a switch of drives
    // never leaves a wrong answer behind.

    [Fact]
    public async Task A_drive_that_goes_away_during_a_check_calls_nothing_damaged()
    {
        await BackedUpAsync("a.jpg", "c.jpg");
        string before = File.ReadAllText(OnDrive(MoveCore.Index));
        long checkedAt = _store.Backup().CheckedAt;
        string away = _drive + ".away";
        _target.OnSize = path =>
        {
            if (path.EndsWith(".jpg", StringComparison.Ordinal) && Directory.Exists(_drive)) Directory.Move(_drive, away);     // unplugged in the middle of the check
        };
        Later(31 * Day);
        CheckResult found;
        try { found = await CheckAsync(); }
        finally
        {
            _target.OnSize = null;
            if (Directory.Exists(away)) Directory.Move(away, _drive);
        }
        Assert.Equal((0, 0, 0, 1, true), (found.Checked, found.Damaged, found.Lost, found.Skipped, found.Gone));
        Assert.Equal("Could not check the copies on Test drive just now. ARK Cleanup tries again later.", found.Text);
        Assert.Equal(before, File.ReadAllText(OnDrive(MoveCore.Index)));        // nothing marked, nothing put aside
        var s = _store.Backup();
        Assert.Equal((0L, 0L, checkedAt), (s.Damaged, s.Lost, s.CheckedAt));     // and a check cut short is not dated
    }

    [Fact]
    public async Task Another_drive_in_its_place_calls_nothing_damaged()
    {
        await BackedUpAsync("a.jpg");
        File.Delete(OnDrive("Pictures/a.jpg"));
        string marker = Path.Combine(_drive, "ARK Cleanup", MoveCore.Marker);
        byte[] kept = File.ReadAllBytes(marker);
        _target.OnSize = path =>
        {
            if (path.EndsWith(".jpg", StringComparison.Ordinal)) File.WriteAllText(marker, """{"app":"ARK Cleanup","v":1,"id":"someone-elses-drive"}""");   // another drive answers at the same place
        };
        Later(31 * Day);
        CheckResult found;
        try { found = await CheckAsync(); }
        finally
        {
            _target.OnSize = null;
            File.WriteAllBytes(marker, kept);
        }
        Assert.Equal((0, 0, 0, true), (found.Checked, found.Damaged, found.Lost, found.Gone));
        Assert.False(EntryOnDrive("Pictures/a.jpg").ContainsKey("damaged"));
        Assert.Equal((0L, 0L), (_store.Backup().Damaged, _store.Backup().Lost));
    }

    // ------------------------------------------------------------------- the security review of 2026-12-17 (SPEC.md)

    [Fact]
    public async Task Signing_in_again_finds_the_drives_own_marker_or_writes_nothing()
    {
        var d = await TurnOnAsync();
        Assert.Equal(d.Id, (await DriveFiles.ExpectMarkerAsync(_target, d.Id, Ct)).Id);

        string marker = Path.Combine(_drive, DriveFiles.MarkerPath.Replace('/', Path.DirectorySeparatorChar));
        const string other = """{"app":"ARK Cleanup","v":1,"id":"someone-elses-drive","created":"2026-01-01T00:00:00Z"}""";
        File.WriteAllText(marker, other);                                           // another drive at the same address
        var before = DriveNow();
        await Assert.ThrowsAsync<NotTheDriveException>(() => DriveFiles.ExpectMarkerAsync(_target, d.Id, Ct));
        Assert.Equal(other, File.ReadAllText(marker));
        Assert.Equal(before, DriveNow());                                           // nothing written, the Read me included

        Directory.Delete(Path.Combine(_drive, MoveCore.Root), recursive: true);     // a new disk in its place
        await Assert.ThrowsAsync<NotTheDriveException>(() => DriveFiles.ExpectMarkerAsync(_target, d.Id, Ct));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_drive));                 // no marker, folder or Read me made
        await Assert.ThrowsAsync<NotTheDriveException>(() => DriveFiles.ExpectMarkerAsync(_target, "", Ct));

        var fresh = await DriveFiles.EnsureMarkerAsync(_target, TimeProvider.System, Ct);   // Change: the usual check
        Assert.NotEqual(d.Id, fresh.Id);
    }

    [Fact]
    public void With_windows_rules_only_a_drive_letter_or_a_backed_up_folder_is_looked_at()
    {
        string[] folders = [@"C:\Users\ada\Pictures", @"\\nas\photos\"];
        foreach (string ok in new[]
        {
            @"C:\Users\ada\Pictures\a.jpg", @"D:\Films\big.mkv", "D:/Films/big.mkv",     // this PC's own disks
            @"\\NAS\Photos\2026\a.jpg", "//nas/photos/a.jpg",                           // inside a folder the backup copies
            "a.jpg", "", @"\Films\a.jpg",                                                // names no full place: Gone, never looked up
        })
            Assert.True(BackupCheck.MayLookAt(ok, folders, windows: true), ok);
        foreach (string no in new[]
        {
            @"\\203.0.113.7\s\a.jpg", "//203.0.113.7/s/a.jpg", @"\/203.0.113.7\s\a.jpg", @"/\203.0.113.7\s\a.jpg",
            @"\\?\UNC\203.0.113.7\s\a.jpg", @"\??\UNC\203.0.113.7\s\a.jpg", @"\\.\pipe\x", @"\\203.0.113.7@SSL\DavWWWRoot\a.jpg",
            @"\\?\C:\Users\ada\Pictures\a.jpg",                                         // a device path: never the backup's own form
            @"\\nas\photos\..\..\203.0.113.7\s\a.jpg", @"\\nas\photos\ \..\a.jpg", @"\\nas\photos\...\a.jpg", @"\\nas\photos\\a.jpg",
            @"\\nas\photosx\a.jpg", @"\\nas\photos",
        })
            Assert.False(BackupCheck.MayLookAt(no, folders, windows: true), no);
        Assert.False(BackupCheck.MayLookAt(@"\\203.0.113.7\s\a.jpg", [], windows: true));
        Assert.True(BackupCheck.MayLookAt(@"\\203.0.113.7\s\a.jpg", folders, windows: false));    // other systems: as before
    }

    [Fact]
    public async Task A_network_path_the_index_names_is_never_looked_at()
    {
        string[] files = await BackedUpAsync("a.jpg");
        Spoil("Pictures/a.jpg");
        Later(31 * Day);
        string indexFile = OnDrive(MoveCore.Index);

        async Task<CheckResult> CheckWithSourceAsync(string source)
        {
            var json = JsonNode.Parse(File.ReadAllText(indexFile))!.AsObject();
            json["files"]![0]!["source"] = source;
            File.WriteAllText(indexFile, json.ToJsonString());
            var index = await DriveFiles.ReadIndexAsync(_target, Pc, Ct);
            return await BackupCheck.RunAsync(new CheckOptions
            {
                Target = _target, Index = index, Device = Pc, Store = _store, DriveId = _store.Backup().DriveId, NowS = Now,
                Folders = [_known.Pictures, _known.Videos], Kinds = "memories", WindowsPaths = true,
            }, Ct);
        }

        // Someone who can write the drive names a server as the original's place: the PC must never sign in there.
        foreach (string source in new[] { @"\\203.0.113.7\s\a.jpg", "//203.0.113.7/s/a.jpg", @"\??\UNC\203.0.113.7\s\a.jpg" })
        {
            var found = await CheckWithSourceAsync(source);
            Assert.Equal((0, 0, 0, 1), (found.Checked, found.Damaged, found.Lost, found.Skipped));   // not looked at: unjudged, never "lost"
            Assert.False(EntryOnDrive("Pictures/a.jpg").ContainsKey("damaged"));
            Assert.False(File.Exists(OnDrive("Pictures/a (damaged).jpg")));
        }
        Assert.Equal((0L, 0L), (_store.Backup().Damaged, _store.Backup().Lost));

        // The original's real place is still looked at under the same rules: the copy is put aside and made again.
        var again = await CheckWithSourceAsync(files[0]);
        Assert.Equal((1, 1, 0), (again.Checked, again.Damaged, again.Lost));
        Assert.True(File.Exists(OnDrive("Pictures/a (damaged).jpg")));
    }

    [Fact]
    public async Task An_original_this_pc_cannot_look_at_leaves_the_copy_for_next_time()
    {
        TestEnv.RequireModes();
        string[] files = await BackedUpAsync("a.jpg");
        Spoil("Pictures/a.jpg");
        Later(31 * Day);
        string pictures = Path.GetDirectoryName(files[0])!;
        TestEnv.Deny(pictures);                                                  // Pictures cannot be looked into just now
        CheckResult found;
        try { found = await CheckAsync(); }
        finally { TestEnv.Allow(pictures); }
        Assert.Equal((0, 0, 0, 1), (found.Checked, found.Damaged, found.Lost, found.Skipped));
        Assert.Equal("Could not check the copies on Test drive just now. ARK Cleanup tries again later.", found.Text);
        Assert.False(EntryOnDrive("Pictures/a.jpg").ContainsKey("damaged"));
        found = await CheckAsync();
        Assert.Equal((1, 1, 0), (found.Checked, found.Damaged, found.Lost));     // it comes first again, and is found
    }

    [Fact]
    public async Task An_original_the_app_may_not_read_is_never_called_lost()
    {
        TestEnv.RequireModes();
        string[] files = await BackedUpAsync("a.jpg");
        Spoil("Pictures/a.jpg");
        Later(31 * Day);
        TestEnv.Deny(files[0]);
        try
        {
            var found = await CheckAsync();
            Assert.Equal((1, 1, 0), (found.Checked, found.Damaged, found.Lost));     // it is still on this PC
            Assert.Empty(IndexOnDrive());                                            // put aside, so the next backup copies it again
            Later(MoveCore.AutoEvery);
            var r = await Runner().RunAsync(true, null, Ct);
            Assert.Equal((0, 0, 1L), (r.Copied, r.Failed, r.Cannot));
            var k = Keeper();
            k.Acknowledge();
            var st = k.Status();
            Assert.Equal(("cannot", "1 file cannot be backed up", ""), (st.Health, st.Headline, st.Button));
            Assert.StartsWith("ARK Cleanup is not allowed to read a.jpg. Everything else is safe. Last backed up today at ", st.Sentence, StringComparison.Ordinal);
            Assert.Equal((1L, "denied"), (st.Cannot, st.Settings.CannotWhy));
            Assert.Equal(["a.jpg"], st.Settings.CannotNames);
        }
        finally { TestEnv.Allow(files[0]); }
        Later(MoveCore.AutoEvery);
        Assert.Equal(1, (await Runner().RunAsync(false, null, Ct)).Copied);
        Assert.Equal(("safe", 0L), (Keeper().Status().Health, _store.Backup().Cannot));
        Assert.Equal(Sha(files[0]), Sha(OnDrive("Pictures/a.jpg")));
    }

    [Fact]
    public async Task An_added_folder_on_a_disk_that_is_not_connected()
    {
        await TurnOnAsync();
        string disk = Path.Combine(_base, "PhotoDisk"), trips = Path.Combine(disk, "Trips"), t = Path.Combine(trips, "t.jpg");
        Directory.CreateDirectory(trips);
        File.WriteAllBytes(t, RandomNumberGenerator.GetBytes(MiB));
        File.SetLastWriteTimeUtc(t, Start.UtcDateTime.AddDays(-2));
        _store.UpdateBackup(b => b with { Added = [new AddedFolder { Path = trips, Target = "Trips" }], Folders = [.. b.Folders, trips] });
        Assert.Equal(1, (await Runner().RunAsync(true, null, Ct)).Copied);
        string copy = OnDrive("Trips/t.jpg");
        byte[] data = File.ReadAllBytes(copy);
        data[10] ^= 0xFF;
        File.WriteAllBytes(copy, data);
        Directory.Move(disk, disk + ".unplugged");
        Later(31 * Day);
        CheckResult found;
        try { found = await CheckAsync(); }
        finally { Directory.Move(disk + ".unplugged", disk); }
        Assert.Equal((0, 0, 0, 1), (found.Checked, found.Damaged, found.Lost, found.Skipped));     // not lost: not here
        found = await CheckAsync();
        Assert.Equal((1, 1, 0), (found.Checked, found.Damaged, found.Lost));     // the disk is back
        Later(MoveCore.AutoEvery);
        Assert.Equal(1, (await Runner().RunAsync(true, null, Ct)).Copied);
        Assert.Equal(Sha(t), Sha(copy));
    }

    [Fact]
    public async Task A_copy_marked_damaged_no_longer_counts_as_one()
    {
        string[] files = await BackedUpAsync("a.jpg", "c.jpg");
        byte[] bad = Spoil("Pictures/a.jpg");
        string path = OnDrive(MoveCore.Index);
        var index = JsonNode.Parse(File.ReadAllText(path))!;
        foreach (var e in index["files"]!.AsArray())
            if ((string?)e!["remote"] == "Pictures/a.jpg") e["damaged"] = "2026-12-01T00:00:00Z";     // as a check leaves it while the original is away
        File.WriteAllText(path, index.ToJsonString());
        Later(MoveCore.AutoEvery);
        Assert.Equal(1, (await Runner().RunAsync(false, null, Ct)).Copied);      // its original is here: a good copy is made again
        Assert.Equal(Sha(files[0]), Sha(OnDrive("Pictures/a (2).jpg")));
        Assert.Equal(bad, File.ReadAllBytes(OnDrive("Pictures/a.jpg")));         // what is left of the damaged one is not touched
        Assert.Equal(2, _store.Backup().Safe);                                   // the damaged copy is not counted as safe
        var mine = JsonNode.Parse(File.ReadAllText(StatusFile()))!;
        Assert.Equal((2L, 2L * MiB), ((long)mine["files"]!, (long)mine["bytes"]!));
        var kept = MakeRoom.Candidates(await DriveFiles.ReadIndexAsync(_target, Pc, Ct), _store.Backup().Folders, [], new PortableFileFacts(), _store.Backup().Kinds);
        Assert.Equal(["Pictures/a (2).jpg", "Pictures/c.jpg"], kept.Select(e => e.Remote).Order(StringComparer.Ordinal));     // Make room never counts on a damaged copy
        var back = (await RestoreAll.ListAsync(_target, Pc, Ct)).Single();
        Assert.Equal(["Pictures/a (2).jpg", "Pictures/c.jpg"], back.Files.Select(e => e.Remote).Order(StringComparer.Ordinal));  // nor does Bring everything back
    }

    [Fact]
    public async Task A_busy_check_or_make_room_says_so_and_stops()
    {
        await BackedUpAsync("a.jpg");
        var k = Keeper();
        using (_store.TryLock(MoveStore.BackupLock))                              // the background task's backup has the drive
        {
            Assert.True(k.StartCheck());
            await k.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30), Ct);
            Assert.True(k.StartRoom());
            await k.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30), Ct);
        }
        var st = k.Status();
        Assert.Equal((MoveWords.BusyWithBackup, "Could not check your backup: ARK Cleanup is busy with the backup; try again in a moment."), (st.Checked!.Error, st.CheckLine));
        Assert.Equal("Could not make room: ARK Cleanup is busy with the backup; try again in a moment.", st.MadeLine);
        Assert.False(st.Running);
        Assert.Null(st.Checking);
        Assert.Equal("safe", st.Health);
    }

    [Fact]
    public async Task A_move_that_asks_for_the_drive_stops_the_check_within_a_file()
    {
        await BackedUpAsync("a.jpg");
        Local("Videos/long.mp4", 3 * MiB, 5);
        Later(MoveCore.AutoEvery);
        Assert.Equal(1, (await Runner().RunAsync(true, null, Ct)).Copied);
        Later(31 * Day);
        long before = _store.Backup().CheckedAt;
        int reads = 0;
        bool asked = false;
        _target.OnRead = path => path.EndsWith(".jpg", StringComparison.Ordinal) || path.EndsWith(".mp4", StringComparison.Ordinal)
            ? new Watched(File.OpenRead(Path.Combine(_drive, path.Replace('/', Path.DirectorySeparatorChar))), () => { reads++; asked = true; })   // a move asks for the drive after one block
            : null;
        var found = await Runner(() => asked).CheckNowAsync(null, Ct);
        Assert.Equal(1, reads);                                                  // it steps aside within the file
        Assert.Equal((0, 0, false), (found.Checked, found.Skipped, found.Complete));
        Assert.Equal(before, _store.Backup().CheckedAt);                         // a check cut short is not dated
        Assert.DoesNotContain(IndexOnDrive(), e => e!.AsObject().ContainsKey("checked"));
    }

    [Fact]
    public async Task Everyone_on_the_drive_is_this_pc_and_at_most_49_others()
    {
        await BackedUpAsync("a.jpg");
        for (int i = 0; i < MoveCore.FamilyMax + 5; i++)
            Directory.CreateDirectory(Path.Combine(_drive, "ARK Cleanup", "A" + i.ToString("000", CultureInfo.InvariantCulture)));
        Later(MoveCore.AutoEvery);
        await Runner().RunAsync(false, null, Ct);
        var names = JsonNode.Parse(_store.FamilyNote()!)!["folders"]!.AsArray().Select(f => (string)f!["folder"]!).ToList();
        Assert.Equal((MoveCore.FamilyMax, Pc, "A000", "A001"), (names.Count, names[0], names[1], names[2]));
        Assert.Equal(MoveCore.FamilyMax, Keeper().Status().Family.Count);
        var note = JsonNode.Parse(_store.FamilyNote()!)!;
        for (int i = 0; i < 5; i++) note["folders"]!.AsArray().Add(new JsonObject { ["folder"] = "Z" + i, ["status"] = null });
        File.WriteAllText(Path.Combine(_data, "family.json"), note.ToJsonString());
        Assert.Equal(MoveCore.FamilyMax, Keeper().Status().Family.Count);       // a longer note is read only that far
    }

    [Fact]
    public async Task A_name_that_cannot_be_written_stops_nothing()
    {
        await BackedUpAsync("a.jpg");
        string path = OnDrive(MoveCore.Index);
        var index = JsonNode.Parse(File.ReadAllText(path))!;
        var odd = JsonNode.Parse(index["files"]![0]!.ToJsonString())!.AsObject();
        odd["remote"] = "Pictures/@HALF@.jpg";
        odd["source"] = Path.Combine(_base, "nowhere", "@HALF@.jpg");
        odd["moved"] = "2020-01-01T00:00:00Z";
        odd["note"] = "@HALF@ kept as it is";                                    // a key this app does not know, kept with the entry
        index["files"]!.AsArray().Add(odd);
        File.WriteAllText(path, index.ToJsonString().Replace("@HALF@", "\\ud800", StringComparison.Ordinal));     // as JSON's own escape: half of a UTF-16 pair
        File.Delete(Readme);
        File.Delete(StatusFile());
        Local("Pictures/b.jpg", MiB, 9);
        Later(2 * Day);
        var r = await Runner().RunAsync(false, null, Ct);
        Assert.Equal((1, 0, ""), (r.Copied, r.Failed, r.Wait));
        Assert.True(File.Exists(StatusFile()) && File.Exists(Readme));
        Assert.Equal(3, IndexOnDrive().Count);                                   // the index still reads, odd entry and all
        Assert.Contains("\"note\":\"\\ud800 kept as it is\"", File.ReadAllText(path), StringComparison.Ordinal);    // written back as it was
        Assert.NotNull(_store.FamilyNote());
        var k = Keeper();
        Assert.True(k.StartCheck());
        await k.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(60), Ct);
        var st = k.Status();
        Assert.Equal("", st.Checked!.Error);
        Assert.Equal((0L, 0L), (st.Settings.Damaged, st.Settings.Lost));       // nothing is called damaged or lost for it
        Assert.Equal(2, (await RestoreAll.ListAsync(_target, Pc, Ct)).Single().Files.Count);     // Bring everything back leaves it out
        Assert.Equal(2, (await Runner().RoomSizeAsync(Ct))!.Value.Files);       // and so does Make room
    }

    [Fact]
    public async Task A_check_that_could_read_nothing_says_so()
    {
        await BackedUpAsync("a.jpg", "b.jpg");
        Later(31 * Day);
        _target.OnRead = path => path.EndsWith(".jpg", StringComparison.Ordinal) ? throw new IOException("The drive refused the read.") : null;
        var found = await CheckAsync();
        Assert.Equal((0, 2, true), (found.Checked, found.Skipped, found.Complete));
        Assert.Equal("Could not check the copies on Test drive just now. ARK Cleanup tries again later.", found.Text);
    }

    // ------------------------------------- what the security review of 2026-12-17 found: "safe" when nothing showed it

    [Fact]
    public async Task A_check_with_no_copies_or_an_index_it_cannot_read_says_so_and_is_not_dated()
    {
        await TurnOnAsync();
        var found = await CheckAsync();                                         // nothing backed up yet: no index on the drive
        Assert.Equal((0, 0, "ARK Cleanup found no copies on Test drive to check."), (found.Copies, found.Checked, found.Text));
        Assert.Equal(0L, _store.Backup().CheckedAt);                            // a check of nothing is not dated
        Assert.True((await Runner().RunAsync(false, null, Ct)).Ran);           // nothing to copy: its own check is not dated either
        Assert.Equal(0L, _store.Backup().CheckedAt);

        await BackedUpAsync("a.jpg", "b.jpg");
        long dated = _store.Backup().CheckedAt;                                 // the run's own check, of copies it had
        Assert.True(dated > 0);
        Later(31 * Day);
        const string cannot = "ARK Cleanup could not read the list of copies on Test drive, so nothing was checked.";
        string index = OnDrive(MoveCore.Index);
        string[] bad = ["", "{not json", "{\"files\": 3}", "[1, 2]", new string('[', 100_000)];
        foreach (string b in bad)
        {
            File.WriteAllText(index, b);
            found = await CheckAsync();
            Assert.Equal((-1, 0, cannot), (found.Copies, found.Checked, found.Text));
            Assert.Equal(dated, _store.Backup().CheckedAt);
        }
        File.WriteAllText(index, "{\"files\": [{\"remote\": \"Pictures/a.jpg\", \"size\": 1}]}");     // no hash: no copy to check
        found = await CheckAsync();
        Assert.Equal((0, "ARK Cleanup found no copies on Test drive to check."), (found.Copies, found.Text));
        Assert.Equal(dated, _store.Backup().CheckedAt);
    }

    [Fact]
    public async Task Make_room_removes_nothing_while_copies_are_damaged()
    {
        string[] files = await BackedUpAsync("a.jpg", "c.jpg");
        _store.UpdateBackup(b => b with { Room = "moved" });
        Spoil("Pictures/c.jpg");
        Later(31 * Day);
        Assert.Equal(1, (await CheckAsync()).Damaged);
        var run = await Runner().RunAsync(true, null, Ct);                     // c is copied again; nothing is removed
        Assert.Equal((1, 0), (run.Copied, run.Room?.Removed ?? 0));
        Assert.True(File.Exists(files[0]) && File.Exists(files[1]));
        string why = "";
        Assert.Null(await Runner().MakeRoomNowAsync(null, Ct, w => why = w));
        Assert.Equal("some copies on Test drive are damaged; press OK first", why);
        var k = Keeper();
        Assert.True(k.StartRoom());
        await k.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(60), Ct);
        Assert.Equal("Could not make room: some copies on Test drive are damaged; press OK first.", k.Status().MadeLine);
        Assert.True(File.Exists(files[0]) && File.Exists(files[1]));

        k.Acknowledge();                                                        // the person has seen it: Make room goes on
        Later(MoveCore.AutoEvery);
        Assert.True((await Runner().RunAsync(true, null, Ct)).Room?.Removed > 0);
        Assert.False(File.Exists(files[0]) || File.Exists(files[1]));
    }

    [Fact]
    public async Task A_folder_this_pc_will_not_open_cannot_be_backed_up()
    {
        TestEnv.RequireModes();
        Local("Pictures/a.jpg", MiB, 1);
        Local("Videos/clip.mp4", MiB, 2);
        TestEnv.Deny(_known.Videos);
        try
        {
            await TurnOnAsync();
            var r = await Runner().RunAsync(false, null, Ct);
            Assert.Equal((1, 0, 1L), (r.Copied, r.Failed, r.Cannot));
            var s = _store.Backup();
            Assert.Equal((1L, "denied"), (s.Cannot, s.CannotWhy));
            Assert.Equal(["Videos"], s.CannotNames);
            var st = Keeper().Status();
            Assert.Equal(("cannot", "1 file cannot be backed up"), (st.Health, st.Headline));
            Assert.StartsWith("ARK Cleanup is not allowed to read Videos. Everything else is safe. Last backed up today at ", st.Sentence, StringComparison.Ordinal);
            Later(MoveCore.AutoEvery);
            r = await Runner().RunAsync(false, null, Ct);                       // nothing new to copy: still said
            Assert.Equal((0, 1L), (r.Copied, _store.Backup().Cannot));
        }
        finally
        {
            TestEnv.Allow(_known.Videos);
        }
        Later(MoveCore.AutoEvery);
        Assert.Equal(1, (await Runner().RunAsync(false, null, Ct)).Copied);    // once it may be read, its files are copied
        Assert.Equal((0L, "safe"), (_store.Backup().Cannot, Keeper().Status().Health));
    }

    [Fact]
    public void The_same_place_is_its_address_not_its_name()
    {
        var ftp = new DriveRecord { Id = "a", Label = "NAS", Kind = DriveKind.Ftp, Host = "NAS.local", Port = 21, FtpPath = "/usb1/" };
        Assert.True(DriveService.SamePlace(ftp, ftp with { Id = "b", Label = "renamed", Host = "nas.local", Port = 0, FtpPath = "/usb1", User = "other" }));
        Assert.True(DriveService.SamePlace(ftp with { FtpPath = "" }, ftp with { FtpPath = "/" }));
        foreach (var other in new[]
                 {
                     ftp with { Host = "nas2.local" }, ftp with { Port = 2121 }, ftp with { FtpPath = "/usb2" },
                     ftp with { Kind = DriveKind.Folder, Path = "/usb1" },
                 })
            Assert.False(DriveService.SamePlace(ftp, other));

        string at = Path.Combine(_base, "share");
        var share = new DriveRecord { Id = "a", Label = "Share", Kind = DriveKind.Folder, Path = at };
        Assert.True(DriveService.SamePlace(share, share with { Label = "renamed", Path = at + Path.DirectorySeparatorChar }));
        Assert.False(DriveService.SamePlace(share, share with { Path = Path.Combine(_base, "other") }));
        Assert.False(DriveService.SamePlace(share, share with { Kind = DriveKind.Cloud }));
        // A drive plugged in is found by its marker on whatever letter Windows gives it today (OpenKnownAsync):
        // another letter is the same drive, not another place.
        var usb = share with { PluggedIn = true, Path = "E:\\" };
        Assert.True(DriveService.SamePlace(usb, usb with { Path = "F:\\" }));
    }

    [Fact]
    public async Task Online_only_copies_are_taken_on_the_sync_apps_word()
    {
        string folder = Path.Combine(_profile, "OneDrive");
        Directory.CreateDirectory(folder);
        var cloud = _drives.FakeCloud;
        cloud.Folders.Add(new CloudFolder("OneDrive", folder));
        var target = new CloudTarget(CloudTarget.RootFor(folder), cloud);
        var marker = await DriveFiles.EnsureMarkerAsync(target, TimeProvider.System, Ct);
        var d = new DriveRecord { Id = marker.Id, Label = "OneDrive", Kind = DriveKind.Cloud, Path = target.Root };
        _store.SaveDrive(d);
        _store.SaveBackup(new BackupSettings { On = true, DriveId = d.Id, Folders = [_known.Pictures, _known.Videos] });
        string[] names = ["a1.jpg", "a2.jpg", "z1.jpg"];
        for (int i = 0; i < names.Length; i++) Local("Pictures/" + names[i], MiB, i + 1);
        Assert.Equal(3, (await Runner().RunAsync(false, null, Ct)).Copied);
        string devdir = Path.Combine(folder, "ARK Cleanup", Pc);
        string[] evicted = [Path.Combine(devdir, "Pictures", "a1.jpg"), Path.Combine(devdir, "Pictures", "a2.jpg")];
        cloud.Unsure.UnionWith(evicted);                                         // online-only, and the sync app does not say where they are
        Later(31 * Day);
        var found = await CheckAsync();
        Assert.Equal((1, 2), (found.Checked, found.Skipped));                    // the sync app does not say: not read, not called
        cloud.Unsure.Clear();
        cloud.OnlineOnly.UnionWith(evicted);
        found = await CheckAsync();
        Assert.Equal((2, 0), (found.Checked, found.Skipped));                    // it says they are in the cloud
        var index = JsonNode.Parse(File.ReadAllText(Path.Combine(devdir, MoveCore.Index)))!["files"]!.AsArray();
        Assert.All(index, e => Assert.True(e!.AsObject().ContainsKey("checked")));
    }

    [Fact]
    public async Task A_file_too_big_for_the_drive_is_said_and_the_backup_is_not_late()
    {
        _target = new TestTarget(_drive, "FAT32");
        _drives = new TestDrives(ArkCleanupPolicy.None, _drive, _target);
        await TurnOnAsync();
        _store.UpdateBackup(b => b with { Since = Now });
        Local("Pictures/a.jpg", MiB, 1);
        string big = Path.Combine(_known.Videos, "long.mp4");
        TestEnv.SparseFile(big, MoveCore.FatLimit + 1);                          // sparse: takes no room here
        File.SetLastWriteTimeUtc(big, Start.UtcDateTime.AddDays(-2));
        var r = await Runner().RunAsync(false, null, Ct);
        Assert.Equal((1, 0, 1L), (r.Copied, r.Failed, r.Cannot));
        for (int day = 0; day < 8; day++)                                        // a week and a day of new photos
        {
            Local("Pictures/day" + day + ".jpg", MiB, 100 + day);
            Later(Day);
            r = await Runner().RunAsync(false, null, Ct);
            Assert.Equal((1, 0, 1L), (r.Copied, r.Failed, r.Cannot));
        }
        var st = Keeper().Status();
        Assert.Equal(("cannot", "1 file cannot be backed up", ""), (st.Health, st.Headline, st.Button));
        Assert.StartsWith("long.mp4 is over 4 GB. The format of Test drive (FAT32) cannot hold files that big. Everything else is safe. Last backed up today at ",
            st.Sentence, StringComparison.Ordinal);
        Assert.Contains(" · safe as of today at ", Assert.Single(st.Family, f => f.Own).Line, StringComparison.Ordinal);
        File.Delete(big);
        Later(MoveCore.AutoEvery);
        await Runner().RunAsync(false, null, Ct);
        Assert.Equal(("safe", 0L), (Keeper().Status().Health, _store.Backup().Cannot));
    }

    [Fact]
    public async Task A_folder_named_by_the_index_is_never_renamed()
    {
        await BackedUpAsync("a.jpg", "c.jpg");
        string known = Path.Combine(_known.Videos, "known.bin");                // any file whose bytes and date are known
        File.WriteAllBytes(known, Encoding.ASCII.GetBytes(new string('x', 1000)));
        string path = OnDrive(MoveCore.Index);
        var index = JsonNode.Parse(File.ReadAllText(path))!;
        index["files"]!.AsArray().Add(new JsonObject
        {
            ["remote"] = "Pictures", ["source"] = known, ["size"] = 1000, ["mtime"] = DriveFiles.Ms(File.GetLastWriteTimeUtc(known)), ["sha256"] = Sha(known),
            ["moved"] = "2020-01-01T00:00:00Z", ["kept"] = true,
        });
        File.WriteAllText(path, index.ToJsonString());
        Later(2 * Day);
        await CheckAsync();
        string dev = Path.Combine(_drive, "ARK Cleanup", Pc);
        Assert.Equal(["Pictures"], Directory.EnumerateFileSystemEntries(dev).Select(f => Path.GetFileName(f)).Where(n => !n.StartsWith('.')).Order(StringComparer.Ordinal));
        Assert.True(File.Exists(OnDrive("Pictures/a.jpg")) && File.Exists(OnDrive("Pictures/c.jpg")));
    }

    [Fact]
    public async Task A_drive_changed_during_a_check_keeps_its_findings_to_itself()
    {
        string[] files = await BackedUpAsync("a.jpg");
        File.Delete(files[0]);
        Spoil("Pictures/a.jpg");
        string second = Path.Combine(_base, "second");
        Directory.CreateDirectory(second);
        var other = await DriveFiles.EnsureMarkerAsync(new FolderTarget(second), TimeProvider.System, Ct);
        _store.SaveDrive(new DriveRecord { Id = other.Id, Label = "Second drive", Kind = DriveKind.Folder, Path = second, PluggedIn = true });
        _store.UpdateBackup(b => b with { Cannot = 1, CannotWhy = "fat32", CannotNames = ["long.mov"] });     // as the first drive left them
        var k = Keeper();
        _target.OnSize = path =>
        {
            if (path.EndsWith(".jpg", StringComparison.Ordinal) && _store.Backup().DriveId != other.Id) k.Configure(s => s with { DriveId = other.Id });   // the person chooses another drive meanwhile
        };
        Later(31 * Day);
        var found = await CheckAsync();
        _target.OnSize = null;
        Assert.Equal(1, found.Lost);                                             // what it found on the first drive is said
        var s = _store.Backup();
        Assert.Equal((other.Id, 0L, 0L, 0L), (s.DriveId, s.Damaged, s.Lost, s.CheckedAt));
        Assert.Equal((0L, ""), (s.Cannot, s.CannotWhy));                       // another drive starts with nothing said about the old one
        Assert.Empty(s.CannotNames);
        Assert.Equal("first", k.Status().Health);
    }

    [Fact]
    public async Task An_automatic_check_in_the_app_says_it_is_checking()
    {
        await BackedUpAsync("a.jpg");
        Later(31 * Day);
        var k = Keeper();
        var seen = new List<BackupStatus>();
        _target.OnRead = path =>
        {
            if (path.EndsWith(".jpg", StringComparison.Ordinal)) lock (seen) seen.Add(k.Status());
            return null;
        };
        Assert.True(k.StartBackup(byHand: false));
        await k.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(60), Ct);
        BackupStatus first;
        lock (seen) first = seen[0];
        Assert.Equal(("working", "Checking your backup", "Checking: 0 of 1"), (first.Health, first.Headline, first.Sentence));
        Assert.Null(k.Status().Checking);
        Assert.Equal(Now, _store.Backup().CheckedAt);
    }

    // ------------------------------ decided after the Android port's questions (2026-12-16): restore, kinds, sign-in,
    // a refused check, safe after the check, and the check's clock

    [Fact]
    public async Task Bring_everything_back_takes_the_newest_version_that_is_not_damaged()
    {
        string[] files = await BackedUpAsync("a.jpg", "c.jpg");
        string first = Sha(files[0]);
        Local("Pictures/a.jpg", 2 * MiB, 77, Start.UtcDateTime.AddHours(-1));    // edited: the next run keeps both versions
        Later(MoveCore.AutoEvery);
        Assert.Equal(1, (await Runner().RunAsync(true, null, Ct)).Copied);
        Assert.Equal(["Pictures/a (2).jpg", "Pictures/a.jpg", "Pictures/c.jpg"], RemotesOnDrive());
        File.Delete(files[0]);                                                   // gone from this PC, and the newer copy goes bad
        Spoil("Pictures/a (2).jpg");
        Later(31 * Day);
        var found = await CheckAsync();
        Assert.Equal((3, 0, 1), (found.Checked, found.Damaged, found.Lost));
        Assert.True(EntryOnDrive("Pictures/a (2).jpg").ContainsKey("damaged"));
        var back = (await RestoreAll.ListAsync(_target, Pc, Ct)).Single();
        Assert.Equal(["Pictures/a.jpg", "Pictures/c.jpg"], back.Files.Select(e => e.Remote).Order(StringComparer.Ordinal));   // the older version, which is sound
        Assert.Equal((2, 2L * MiB), (back.Files.Count, back.Bytes));            // the damaged one is neither offered nor counted
        var r = await RestoreAll.RunAsync(_target, back, _profile, _store.Backup().DriveId, "Test drive", _store, null, null, Ct);
        Assert.Equal((1, 1, 0), (r.Restored, r.AlreadyHere, r.Failed));
        Assert.Equal(first, Sha(files[0]));
    }

    [Fact]
    public async Task Bring_everything_back_holds_the_drive_like_any_other_work()
    {
        // SPEC.md "Bring everything back": while it runs, no backup run, check or Make room works on that drive, and a
        // tap on one of them gets the busy words.
        await BackedUpAsync("a.jpg", "b.jpg");
        var drive = _store.Drive(_store.Backup().DriveId)!;
        var back = (await RestoreAll.ListAsync(_target, Pc, Ct)).Single();
        var seen = new List<string>();
        var during = new SyncProgress<RestoreProgress>(p =>
        {
            if (p.Done != 1) return;                                              // one file back, the other on its way
            var runner = Runner();
            seen.Add(runner.CheckNowAsync(null, Ct).GetAwaiter().GetResult().Error);
            string why = "";
            seen.Add(runner.MakeRoomNowAsync(null, Ct, w => why = w).GetAwaiter().GetResult() is null ? why : "made room");
            var run = runner.RunAsync(true, null, Ct).GetAwaiter().GetResult();
            seen.Add(run.Ran ? "ran" : run.Wait.Length == 0 ? "held" : run.Wait);
        });
        var r = await RestoreAll.RunHoldingAsync(_target, back, Path.Combine(_base, "new-pc"), drive, _store, during, null, Ct);
        Assert.Equal(("", 2, 0), (r.Error, r.Restored, r.Failed));
        Assert.Equal([MoveWords.BusyWithBackup, MoveWords.BusyWithBackup, "held"], seen);
        Assert.False(_store.IsLocked(MoveStore.BackupLock));                     // let go at the end
        Assert.False(_store.IsLocked(MoveStore.MoveLock));
        Assert.Equal("", (await CheckAsync()).Error);

        // Asked for while a backup keeps the drive (and does not let go): refused in the busy words, nothing brought back.
        using (_store.TryLock(MoveStore.BackupLock, tries: 1))
        {
            var refused = await RestoreAll.RunHoldingAsync(_target, back, Path.Combine(_base, "third-pc"), drive, _store, null, null, Ct, TimeSpan.Zero);
            Assert.Equal((MoveWords.BusyWithBackup, 0), (refused.Error, refused.Restored));
            Assert.False(_store.IsLocked(MoveStore.MoveLock));                    // what it took, it gave back
        }
        Assert.False(Directory.Exists(Path.Combine(_base, "third-pc")));
        using (_store.TryLock(MoveStore.MoveLock, tries: 1))                      // a move by hand has the drive
            Assert.Equal(MoveWords.BusyWithMove, (await RestoreAll.RunHoldingAsync(_target, back, Path.Combine(_base, "fourth-pc"), drive, _store, null, null, Ct)).Error);
    }

    [Fact]
    public async Task A_file_of_a_kind_no_longer_backed_up_is_marked_never_put_aside_and_never_removed()
    {
        await TurnOnAsync();
        _store.UpdateBackup(b => b with { Kinds = "all" });
        string photo = Local("Pictures/a.jpg", MiB, 1), notes = Local("Pictures/notes.txt", MiB, 2);
        Assert.Equal(2, (await Runner().RunAsync(false, null, Ct)).Copied);
        Assert.NotNull(Keeper().Configure(s => s with { Kinds = "memories" }));   // photos and videos only, from now on
        Assert.Equal((1, (long)MiB), (await Runner().RoomSizeAsync(Ct))!.Value);  // Make room would take the photo only
        byte[] bad = Spoil("Pictures/notes.txt");
        Later(31 * Day);
        var found = await CheckAsync();
        Assert.Equal((2, 1, 0), (found.Checked, found.Damaged, found.Lost));     // still on this PC: nothing is lost
        Assert.Equal(bad, File.ReadAllBytes(OnDrive("Pictures/notes.txt")));     // not put aside: no backup would copy it again
        Assert.False(File.Exists(OnDrive("Pictures/notes (damaged).txt")));
        Assert.Equal(Now, Seconds(EntryOnDrive("Pictures/notes.txt")["damaged"]));
        Assert.Equal(1L, _store.Backup().Damaged);
        Assert.Null(await Runner().MakeRoomNowAsync(null, Ct));                 // not while copies are damaged…
        Keeper().Acknowledge();                                                  // …until the person has seen it
        Assert.Equal(1, (await Runner().MakeRoomNowAsync(null, Ct))!.Removed);
        Assert.False(File.Exists(photo));
        Assert.True(File.Exists(notes));                                         // never removed
        Later(MoveCore.AutoEvery);
        Assert.Equal(0, (await Runner().RunAsync(true, null, Ct)).Copied);       // nor copied again
    }

    [Fact]
    public async Task A_drive_that_asks_to_be_signed_in_again_during_a_check_is_a_drive_that_went_away()
    {
        // An FTP server that now refuses the stored password says 530, also when the client signs in again by itself.
        Assert.IsType<DriveSignInException>(FtpTarget.Map(new FluentFTP.Exceptions.FtpCommandException("530", "Login incorrect."), connected: true));
        Assert.IsType<DriveSignInException>(FtpTarget.Map(new FluentFTP.Exceptions.FtpAuthenticationException("530", "Login incorrect."), connected: false));

        await BackedUpAsync("a.jpg", "c.jpg");
        string before = File.ReadAllText(OnDrive(MoveCore.Index));
        long checkedAt = _store.Backup().CheckedAt;
        Later(31 * Day);
        Exception[] asks =
        [
            new DriveSignInException(),                                          // the stored password is refused
            new ServerTrustException("changed", "00ff"),                         // a certificate question
            FtpTarget.Map(new FluentFTP.Exceptions.FtpInvalidCertificateException("The certificate was refused."), connected: false),     // the same, met when
            FtpTarget.Map(new System.Security.Authentication.AuthenticationException("The certificate was rejected."), connected: false), // the client reconnects
        ];
        foreach (var ask in asks)
        {
            _target.OnRead = path => path.EndsWith(".jpg", StringComparison.Ordinal) ? throw ask : null;
            var found = await CheckAsync();
            Assert.Equal((0, 0, 0, 1, true, false), (found.Checked, found.Damaged, found.Lost, found.Skipped, found.Gone, found.Complete));
        }
        _target.OnRead = null;
        _target.OnSize = path =>
        {
            if (path.EndsWith(".jpg", StringComparison.Ordinal)) throw new ServerTrustException("changed", "00ff");
        };
        Assert.True((await CheckAsync()).Gone);                                  // also when only its size was asked
        Assert.Equal(before, File.ReadAllText(OnDrive(MoveCore.Index)));        // nothing judged, nothing marked
        Assert.Equal(checkedAt, _store.Backup().CheckedAt);                      // and not dated

        // In a run, the rest of "after the copying" waits for the next run.
        File.Delete(StatusFile());
        File.Delete(Readme);
        string? family = _store.FamilyNote();
        var r = await Runner().RunAsync(false, null, Ct);
        Assert.Equal((0, ""), (r.Failed, r.Wait));
        Assert.False(File.Exists(StatusFile()) || File.Exists(Readme));
        Assert.Equal(family, _store.FamilyNote());
        Assert.Equal(checkedAt, _store.Backup().CheckedAt);
        _target.OnSize = null;
        Later(MoveCore.AutoEvery);
        await Runner().RunAsync(false, null, Ct);
        Assert.True(File.Exists(StatusFile()) && File.Exists(Readme));          // signed in again: all of it
        Assert.Equal(Now, _store.Backup().CheckedAt);
    }

    [Fact]
    public async Task A_check_refused_while_one_runs_leaves_its_progress_alone()
    {
        await BackedUpAsync("a.jpg", "c.jpg");
        Later(31 * Day);
        using var reading = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        int reads = 0;
        _target.OnRead = path =>
        {
            if (path.EndsWith(".jpg", StringComparison.Ordinal) && Interlocked.Increment(ref reads) == 2)
            {
                reading.Set();
                go.Wait(TimeSpan.FromSeconds(30));
            }
            return null;
        };
        var k = Keeper();
        var other = Keeper();                                                    // another window of the app, with the backup busy
        Assert.True(k.StartCheck());
        try
        {
            Assert.True(reading.Wait(TimeSpan.FromSeconds(30), Ct));             // reading the second copy
            Assert.Equal(new CheckProgress(1, 2), k.Status().Checking);
            Assert.False(k.StartCheck());                                        // refused: one job at a time
            Assert.True(other.StartCheck());
            await other.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30), Ct);
            Assert.Equal(MoveWords.BusyWithBackup, other.Status().Checked!.Error);     // refused: the check has the drive
            var st = k.Status();
            Assert.Equal(("check", new CheckProgress(1, 2), "Checking: 1 of 2"), (st.Job, st.Checking, st.Progress));     // its progress untouched
        }
        finally { go.Set(); }
        await k.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(60), Ct);
        var done = k.Status().Checked!;
        Assert.Equal((2, 0, "", "Checked 2 copies on Test drive. All of them are intact."), (done.Checked, done.Damaged, done.Error, done.Text));
    }

    [Fact]
    public async Task Safe_counts_the_index_as_the_check_after_the_copying_left_it()
    {
        string[] files = await BackedUpAsync("a.jpg", "b.jpg", "c.jpg");
        Assert.Equal(3, _store.Backup().Safe);
        File.Delete(files[0]);                                                   // the drive has the only copy of a.jpg
        Spoil("Pictures/a.jpg");
        Spoil("Pictures/b.jpg");                                                 // b.jpg is still here: put aside, copied again next time
        Later(31 * Day);
        var r = await Runner().RunAsync(false, null, Ct);                        // nothing to copy; then a few copies are read back
        Assert.Equal((0, 0), (r.Copied, r.Failed));
        Assert.Equal((1L, 1L), (_store.Backup().Damaged, _store.Backup().Lost));
        Assert.Equal((1, 1), (r.Safe, _store.Backup().Safe));                    // c.jpg alone
        Assert.Equal(1L, (long)JsonNode.Parse(File.ReadAllText(StatusFile()))!["files"]!);   // as this PC's status on the drive says
        Later(MoveCore.AutoEvery);
        Assert.Equal(1, (await Runner().RunAsync(false, null, Ct)).Copied);      // b.jpg again
        Assert.Equal(2, _store.Backup().Safe);
    }

    [Fact]
    public async Task The_check_after_a_long_run_goes_by_the_clock_as_it_starts()
    {
        await BackedUpAsync("a.jpg", "c.jpg");                                   // copied now: they rest for 30 days
        Later(MoveCore.CheckRestDays * Day - 2 * 3600);                          // two hours before a check would read them
        long runAt = Now;
        _store.UpdateBackup(b => b with { CheckedAt = runAt - MoveCore.CheckEvery + 3600 });     // and a check is due an hour into the run
        Local("Pictures/b.jpg", MiB, 9);
        bool started = false;
        var r = await Runner().RunAsync(false, new SyncProgress<BackupProgress>(_ =>
        {
            if (!started) { started = true; Later(4 * 3600); }                   // the copying takes four hours
        }), Ct);
        Assert.Equal((1, 0, ""), (r.Copied, r.Failed, r.Wait));
        long afterAt = runAt + 4 * 3600;
        var s = _store.Backup();
        Assert.Equal((runAt, runAt, afterAt), (s.LastTry, s.LastOk, s.CheckedAt));    // lastOk is the run's time; the check's is its own
        Assert.Equal(runAt, Seconds(JsonNode.Parse(File.ReadAllText(StatusFile()))!["lastOk"]));
        Assert.Equal(afterAt, Seconds(EntryOnDrive("Pictures/a.jpg")["checked"]));    // what had rested 30 days by then was read back
        Assert.Equal(afterAt, Seconds(EntryOnDrive("Pictures/c.jpg")["checked"]));
        Assert.False(EntryOnDrive("Pictures/b.jpg").ContainsKey("checked"));     // the copy just made rests
    }

    /// <summary>A copy on the drive as the check reads it, block by block.</summary>
    private sealed class Watched(Stream inner, Action onRead) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => Count(await inner.ReadAsync(buffer, cancellationToken));
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private int Count(int n)
        {
            if (n > 0) onRead();
            return n;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }

    // ------------------------------------------------------------------------------------------------ said when

    [Fact]
    public void Today_yesterday_and_a_date()
    {
        static long At(int y, int mo, int d, int h, int mi) => new DateTimeOffset(y, mo, d, h, mi, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        long now = At(2026, 12, 15, 9, 30);
        var utc = TimeZoneInfo.Utc;
        var day24 = Clock("H:mm");
        Assert.Equal("today at 7:42", BackupWhen.Said(At(2026, 12, 15, 7, 42), now, day24, utc));
        Assert.Equal("yesterday at 21:05", BackupWhen.Said(At(2026, 12, 14, 21, 5), now, day24, utc));
        Assert.Equal("on 1 December", BackupWhen.Said(At(2026, 12, 1, 8, 0), now, day24, utc));
        Assert.Equal("on 31 December 2025", BackupWhen.Said(At(2025, 12, 31, 8, 0), now, day24, utc));
        Assert.Equal("", BackupWhen.Said(0, now, day24, utc));
        Assert.Equal("", BackupWhen.Said(-5, now, day24, utc));
        Assert.Equal("", BackupWhen.Said(long.MaxValue, now, day24, utc));
        Assert.Equal("", DriveFiles.IsoOf(0));
        Assert.Equal(1_800_000_000, MoveCore.IsoSeconds(DriveFiles.IsoOf(1_800_000_000)));

        // The time is written the way the PC writes it; the month is the English name whatever the PC's language.
        var day12 = Clock("h:mm tt");
        Assert.Equal("today at 7:42 AM", BackupWhen.Said(At(2026, 12, 15, 7, 42), now, day12, utc));
        Assert.Equal("yesterday at 9:05 PM", BackupWhen.Said(At(2026, 12, 14, 21, 5), now, day12, utc));
        Assert.Equal("today at 7:42 PM", BackupWhen.Said(At(2026, 12, 15, 19, 42), now, day12, utc));
        Assert.Equal("yesterday at 12:05 AM", BackupWhen.Said(At(2026, 12, 14, 0, 5), now, day12, utc));
        Assert.Equal("yesterday at 12:30 PM", BackupWhen.Said(At(2026, 12, 14, 12, 30), now, day12, utc));
        Assert.Equal("1 December", MoveCore.AsOf(BackupWhen.Said(At(2026, 12, 1, 8, 0), now, day12, utc)));     // "Safe as of 1 December"
        Assert.Equal("today at 7:42 PM", BackupWhen.Said(At(2026, 12, 15, 19, 42), now, Clock("hh:mm tt"), utc));
        Assert.Equal("today at 7:42 PM", BackupWhen.Said(At(2026, 12, 15, 19, 42), now, Clock("tt h:mm"), utc));   // the words are the Mac's, wherever the PC puts AM/PM
        Assert.Equal("today at 19:42", BackupWhen.Said(At(2026, 12, 15, 19, 42), now, Clock("'h' HH:mm"), utc)); // an h in quotes is no clock
        var other = Clock("HH:mm");
        other.DateTimeFormat.MonthNames = ["Januar", "Februar", "März", "April", "Mai", "Juni", "Juli", "August", "September", "Oktober", "November", "Dezember", ""];
        other.DateTimeFormat.MonthGenitiveNames = other.DateTimeFormat.MonthNames;
        Assert.Equal("today at 7:42", BackupWhen.Said(At(2026, 12, 15, 7, 42), now, other, utc));      // the hour as the Mac writes it, without a leading zero
        Assert.Equal("on 1 December", BackupWhen.Said(At(2026, 12, 1, 8, 0), now, other, utc));

        // Today and yesterday are the PC's own days, not UTC's.
        var east = TimeZoneInfo.CreateCustomTimeZone("test-east", TimeSpan.FromHours(5.5), "test-east", "test-east");
        Assert.Equal("today at 1:30", BackupWhen.Said(At(2026, 12, 14, 20, 0), now, day24, east));
        Assert.Equal("yesterday at 1:30", BackupWhen.Said(At(2026, 12, 13, 20, 0), now, day24, east));
        Assert.Equal("on 13 December", BackupWhen.Said(At(2026, 12, 13, 18, 0), now, day24, east));
    }
}
