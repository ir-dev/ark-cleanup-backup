using System.Text.Json;
using ArkCleanup.Moving;

namespace ArkCleanup.Tests;

/// <summary>
/// Every answer in move-vectors.json (written by move-spec/make_vectors.py from mac-cleanup/ark_cleanup/movecore.py,
/// the reference) must come out of MoveCore exactly. A failure names the section and the input.
/// </summary>
public class MoveCoreTests
{
    private static readonly JsonElement V = Load();

    private static JsonElement Load()
    {
        string file = Path.Combine(AppContext.BaseDirectory, "move-vectors.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        return doc.RootElement.Clone();
    }

    private static IEnumerable<JsonElement> Section(string name) => V.GetProperty(name).EnumerateArray();

    private static double? Num(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static bool? Bool(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    /// <summary>The copy here keeps win-cleanup self-contained; in the repo it must be byte for byte the shared one.</summary>
    [Fact]
    public void The_vectors_are_the_shared_ones()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ArkCleanup.slnx"))) dir = dir.Parent;
        Assert.NotNull(dir);
        string shared = Path.Combine(dir.FullName, "..", "move-spec", "vectors.json");
        if (!File.Exists(shared)) Assert.Skip("move-spec/ is not beside win-cleanup");
        Assert.True(File.ReadAllBytes(shared).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(dir.FullName, "tests", "ArkCleanup.Core.Tests", "move-vectors.json"))),
            "tests/ArkCleanup.Core.Tests/move-vectors.json differs from move-spec/vectors.json: copy it again");
    }

    [Fact]
    public void Constants_match_the_reference()
    {
        var c = V.GetProperty("constants");
        Assert.Equal(MoveCore.Chunk, c.GetProperty("chunk").GetInt64());
        Assert.Equal(MoveCore.FatLimit, c.GetProperty("fatLimit").GetInt64());
        Assert.Equal(MoveCore.TightBytes, c.GetProperty("tightBytes").GetInt64());
        Assert.Equal(MoveCore.Root, c.GetProperty("root").GetString());
        Assert.Equal(MoveCore.Marker, c.GetProperty("marker").GetString());
        Assert.Equal(MoveCore.Index, c.GetProperty("index").GetString());
        Assert.Equal(MoveCore.PartSuffix, c.GetProperty("partSuffix").GetString());
    }

    [Fact]
    public void Home_addresses()
    {
        foreach (var e in Section("is_home_address"))
            Assert.True(e.GetProperty("out").GetBoolean() == MoveCore.IsHomeAddress(e.GetProperty("in").GetString()), "is_home_address(" + e.GetProperty("in").GetString() + ")");
    }

    [Fact]
    public void Safe_names()
    {
        foreach (var e in Section("safe_name"))
        {
            string input = e.GetProperty("in").GetString()!;
            Assert.True(e.GetProperty("out").GetString() == MoveCore.SafeName(input), "safe_name(" + input + ") = " + MoveCore.SafeName(input));
        }
    }

    [Fact]
    public void Remote_paths_collisions_and_part_names()
    {
        foreach (var e in Section("remote_path"))
            Assert.Equal(e.GetProperty("out").GetString(), MoveCore.RemotePath(e.GetProperty("device").GetString(), e.GetProperty("relative").GetString()!));
        foreach (var e in Section("collision_name"))
            Assert.Equal(e.GetProperty("out").GetString(), MoveCore.CollisionName(e.GetProperty("name").GetString()!, e.GetProperty("n").GetInt32()));
        foreach (var e in Section("part_name"))
            Assert.Equal(e.GetProperty("out").GetString(), MoveCore.PartName(e.GetProperty("in").GetString()!));
    }

    [Fact]
    public void Resume_and_chunks()
    {
        foreach (var e in Section("resume_from"))
            Assert.Equal(e.GetProperty("out").GetInt64(), MoveCore.ResumeFrom(e.GetProperty("journal").GetInt64(), e.GetProperty("part").GetInt64(), e.GetProperty("chunk").GetInt64()));
        foreach (var e in Section("chunk_count"))
            Assert.Equal(e.GetProperty("out").GetInt64(), MoveCore.ChunkCount(e.GetProperty("size").GetInt64()));
    }

    [Fact]
    public void Fit_check()
    {
        foreach (var e in Section("fit_check"))
        {
            var items = e.GetProperty("items").EnumerateArray().Select(i => (i.GetProperty("id").GetString()!, i.GetProperty("size").GetInt64())).ToList();
            string? fs = e.GetProperty("fs").ValueKind == JsonValueKind.Null ? null : e.GetProperty("fs").GetString();
            var r = MoveCore.FitCheck(e.GetProperty("free").GetInt64(), items, fs);
            var o = e.GetProperty("out");
            Assert.Equal(o.GetProperty("fits").GetBoolean(), r.Fits);
            Assert.Equal(o.GetProperty("unknown").GetBoolean(), r.Unknown);
            Assert.Equal(o.GetProperty("needed").GetInt64(), r.Needed);
            Assert.Equal(o.GetProperty("overBy").GetInt64(), r.OverBy);
            Assert.Equal(o.GetProperty("tooBig").EnumerateArray().Select(x => x.GetString()!), r.TooBig);
            Assert.Equal(o.GetProperty("pick").EnumerateArray().Select(x => x.GetString()!), r.Pick);
        }
        foreach (var e in Section("device_space_tight"))
            Assert.Equal(e.GetProperty("out").GetBoolean(), MoveCore.DeviceSpaceTight(e.GetProperty("free").GetInt64(), e.GetProperty("total").GetInt64()));
    }

    [Fact]
    public void Estimates_and_their_words()
    {
        foreach (var e in Section("estimate"))
        {
            var r = MoveCore.Estimate(e.GetProperty("bytes").GetInt64(), e.GetProperty("files").GetInt64(), e.GetProperty("write").GetDouble(),
                e.GetProperty("read").GetDouble(), e.GetProperty("perFile").GetDouble(), e.GetProperty("verify").GetBoolean(), e.GetProperty("cv").GetDouble());
            var o = e.GetProperty("out");
            if (o.ValueKind == JsonValueKind.Null) { Assert.Null(r); continue; }
            Assert.NotNull(r);
            Assert.Equal(o.GetProperty("seconds").GetInt64(), r.Seconds);
            Assert.Equal(o.GetProperty("low").GetInt64(), r.Low);
            Assert.Equal(o.GetProperty("high").GetInt64(), r.High);
        }
        foreach (var e in Section("eta_text"))
            Assert.Equal(e.GetProperty("out").GetString(), MoveCore.EtaText(e.GetProperty("low").GetInt64(), e.GetProperty("high").GetInt64()));
    }

    [Fact]
    public void Diagnosis_and_battery()
    {
        foreach (var e in Section("diagnose"))
        {
            var i = e.GetProperty("in");
            var input = new DiagnoseInput
            {
                Rssi = Num(i, "rssi"), LinkMbps = Num(i, "linkMbps"), ThroughputBps = Num(i, "throughputBps"), StalledSeconds = Num(i, "stalledSeconds"),
                Battery = Num(i, "battery"), Charging = Bool(i, "charging"), Hot = Bool(i, "hot"),
                Band = i.TryGetProperty("band", out var b) ? b.GetString() : null,
            };
            Assert.Equal(e.GetProperty("out").EnumerateArray().Select(x => x.GetString()!), MoveCore.Diagnose(input));
        }
        foreach (var e in Section("should_pause"))
            Assert.Equal(e.GetProperty("out").GetBoolean(), MoveCore.ShouldPause(Num(e, "battery"), Bool(e, "charging")));
    }

    [Fact]
    public void Choosing_an_FTP_folder()
    {
        foreach (var e in Section("folder_name_ok"))
        {
            string input = e.GetProperty("in").GetString()!;
            Assert.True(e.GetProperty("out").GetBoolean() == MoveCore.FolderNameOk(input), "folder_name_ok(" + e.GetProperty("in").GetRawText() + ")");
        }
        foreach (var e in Section("ftp_folder"))
        {
            string? got = MoveCore.FtpFolder(e.GetProperty("cwd").GetString(), e.GetProperty("name").GetString());
            string? want = e.GetProperty("out").ValueKind == JsonValueKind.Null ? null : e.GetProperty("out").GetString();
            Assert.True(want == got, "ftp_folder(" + e.GetProperty("cwd").GetRawText() + ", " + e.GetProperty("name").GetRawText() + ") = " + (got ?? "null"));
        }
        foreach (var e in Section("clean_target"))
            Assert.True(e.GetProperty("out").GetString() == MoveCore.CleanTarget(e.GetProperty("in").GetString()), "clean_target(" + e.GetProperty("in").GetRawText() + ")");
        foreach (var e in Section("target_problem"))
            Assert.True(e.GetProperty("out").GetString() == MoveCore.TargetProblem(e.GetProperty("in").GetString()), "target_problem(" + e.GetProperty("in").GetRawText() + ")");
    }

    // ------------------------------------------------------------------------------------------ second round
    // Two sections of the vectors are left out on purpose: dropbox_content_hash and quick_xor_hash. Only the phone
    // signs in to a cloud and asks it for a hash; on Windows a cloud folder is a folder its sync app keeps.

    private static string? Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static IEnumerable<string> Ids(JsonElement o) => o.GetProperty("out").EnumerateArray().Select(x => x.GetString()!);

    [Fact]
    public void The_vectors_are_the_second_round()
    {
        Assert.True(V.GetProperty("version").GetInt32() >= 2, "move-vectors.json is older than the second round");
        foreach (string left in new[] { "dropbox_content_hash", "quick_xor_hash" })
            Assert.True(V.TryGetProperty(left, out _), left + " left the vectors: take it out of the comment above too");
    }

    [Fact]
    public void Second_round_constants_match_the_reference()
    {
        var c = V.GetProperty("constants2");
        Assert.Equal(MoveCore.AutoEvery, c.GetProperty("autoEvery").GetInt64());
        Assert.Equal(MoveCore.AutoRetryFirst, c.GetProperty("autoRetryFirst").GetInt64());
        Assert.Equal(MoveCore.AutoRetryMax, c.GetProperty("autoRetryMax").GetInt64());
        Assert.Equal(MoveCore.AutoBattery, c.GetProperty("autoBattery").GetInt64());
        Assert.Equal(MoveCore.SettleMs, c.GetProperty("settleMs").GetInt64());
        Assert.Equal(MoveCore.RoomDays, c.GetProperty("roomDays").GetInt64());
        Assert.Equal(MoveCore.RoomFloorBytes, c.GetProperty("roomFloor").GetInt64());
        Assert.Equal(MoveCore.RoomGoalBytes, c.GetProperty("roomGoal").GetInt64());
        Assert.Equal(MoveCore.Restored, c.GetProperty("restored").GetString());
    }

    [Fact]
    public void Server_trust()
    {
        foreach (var e in Section("server_trust"))
        {
            string got = MoveCore.ServerTrust(e.GetProperty("home").GetBoolean(), e.GetProperty("tls").GetBoolean(), e.GetProperty("certOk").GetBoolean(),
                Str(e, "fingerprint"), Str(e, "pinned"), e.GetProperty("plainOk").GetBoolean());
            Assert.True(e.GetProperty("out").GetString() == got, "server_trust(" + e.GetRawText() + ") = " + got);
        }
    }

    [Fact]
    public void Memories()
    {
        foreach (var e in Section("is_memory"))
            Assert.True(e.GetProperty("out").GetBoolean() == MoveCore.IsMemory(Str(e, "in")), "is_memory(" + Str(e, "in") + ")");
    }

    [Fact]
    public void When_a_backup_may_run()
    {
        foreach (var e in Section("auto_may_run"))
        {
            var i = e.GetProperty("in");
            var input = new AutoInput
            {
                Charging = Bool(i, "charging"), Battery = Num(i, "battery"), Saver = Bool(i, "saver"), Hot = Bool(i, "hot"), Online = Bool(i, "online"),
                Metered = Bool(i, "metered"), Local = Bool(i, "local"), OnBattery = Bool(i, "onBattery"), OnMetered = Bool(i, "onMetered"),
            };
            string got = MoveCore.AutoMayRun(input);
            Assert.True(e.GetProperty("out").GetString() == got, "auto_may_run(" + i.GetRawText() + ") = " + got);
        }
        foreach (var e in Section("auto_retry_seconds"))
            Assert.Equal(e.GetProperty("out").GetInt64(), MoveCore.AutoRetrySeconds(e.GetProperty("failures").GetInt64()));
        foreach (var e in Section("auto_due"))
        {
            long? last = e.GetProperty("lastTry").ValueKind == JsonValueKind.Number ? e.GetProperty("lastTry").GetInt64() : null;
            Assert.True(e.GetProperty("out").GetBoolean() == MoveCore.AutoDue(e.GetProperty("now").GetInt64(), last, e.GetProperty("failures").GetInt64()), "auto_due(" + e.GetRawText() + ")");
        }
    }

    [Fact]
    public void What_a_backup_picks()
    {
        foreach (var e in Section("backup_pick"))
        {
            var files = e.GetProperty("files").EnumerateArray().Select(f => new BackupFile(f.GetProperty("id").GetString()!, f.GetProperty("source").GetString()!,
                f.GetProperty("name").GetString()!, f.GetProperty("size").GetInt64(), f.GetProperty("mtime").GetInt64())).ToList();
            var index = e.GetProperty("index").EnumerateArray()
                .Select(x => (Str(x, "source"), x.GetProperty("size").GetInt64(), x.GetProperty("mtime").GetInt64(), MoveCore.IsDamaged(x))).ToList();
            Assert.Equal(Ids(e), MoveCore.BackupPick(files, index, e.GetProperty("now").GetInt64(), e.GetProperty("kinds").GetString()!));
        }
    }

    [Fact]
    public void Making_room()
    {
        foreach (var e in Section("room"))
        {
            long total = e.GetProperty("total").GetInt64();
            Assert.Equal(e.GetProperty("floor").GetInt64(), MoveCore.RoomFloor(total));
            Assert.Equal(e.GetProperty("goal").GetInt64(), MoveCore.RoomGoal(total));
        }
        foreach (var e in Section("free_up_pick"))
        {
            var entries = e.GetProperty("entries").EnumerateArray().Select(x => new RoomEntry(x.GetProperty("id").GetString()!, x.GetProperty("size").GetInt64(), x.GetProperty("safe").GetInt64())).ToList();
            Assert.Equal(Ids(e), MoveCore.FreeUpPick(entries, e.GetProperty("rule").GetString()!, e.GetProperty("now").GetInt64(), e.GetProperty("free").GetInt64(), e.GetProperty("total").GetInt64()));
        }
    }

    [Fact]
    public void Bringing_everything_back()
    {
        foreach (var e in Section("restore_relative"))
        {
            string input = e.GetProperty("in").GetString()!;
            Assert.True(e.GetProperty("out").GetString() == MoveCore.RestoreRelative(input), "restore_relative(" + input + ") = " + MoveCore.RestoreRelative(input));
        }
        foreach (var e in Section("restore_pick"))
        {
            var entries = e.GetProperty("entries").EnumerateArray().Select(x => new RestoreEntry(Str(x, "remote") ?? "", Str(x, "source"), x.GetProperty("mtime").GetInt64(), Str(x, "moved"))).ToList();
            Assert.Equal(Ids(e), MoveCore.RestorePick(entries));
        }
    }

    // ------------------------------------------------------------------------------------------ the third round

    private static long? Whole(JsonElement o, string name) => o.TryGetProperty(name, out var v) ? MoveCore.WholeNumber(v) : null;

    private static long? Seconds(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : null;

    [Fact]
    public void Third_round_constants_match_the_reference()
    {
        Assert.True(V.GetProperty("version").GetInt32() >= 3, "move-vectors.json is older than the third round");
        var c = V.GetProperty("constants3");
        Assert.Equal(MoveCore.Status, c.GetProperty("status").GetString());
        Assert.Equal(MoveCore.Readme, c.GetProperty("readme").GetString());
        Assert.Equal(MoveCore.ReadmeFirst, c.GetProperty("readmeFirst").GetString());
        Assert.Equal(MoveCore.StaleDays, c.GetProperty("staleDays").GetInt64());
        Assert.Equal(MoveCore.CheckRestDays, c.GetProperty("checkRestDays").GetInt64());
        Assert.Equal(MoveCore.CheckFiles, c.GetProperty("checkFiles").GetInt64());
        Assert.Equal(MoveCore.CheckBytes, c.GetProperty("checkBytes").GetInt64());
        Assert.Equal(MoveCore.CheckNowFiles, c.GetProperty("checkNowFiles").GetInt64());
        Assert.Equal(MoveCore.CheckNowBytes, c.GetProperty("checkNowBytes").GetInt64());
        Assert.Equal(MoveCore.CheckEvery, c.GetProperty("checkEvery").GetInt64());
        Assert.Equal(MoveCore.RecentDays, c.GetProperty("recentDays").GetInt64());
        Assert.Equal(MoveCore.NudgeDays, c.GetProperty("nudgeDays").GetInt64());
        Assert.Equal(MoveCore.MaxCount, c.GetProperty("maxCount").GetInt64());
        Assert.Equal(MoveCore.StatusMaxBytes, c.GetProperty("statusMaxBytes").GetInt64());
        Assert.Equal(MoveCore.FamilyMax, c.GetProperty("familyMax").GetInt64());
        Assert.Equal(c.GetProperty("systems").EnumerateArray().Select(x => x.GetString()!), MoveCore.Systems);
        Assert.Equal(c.GetProperty("readmeOld").EnumerateArray().Select(x => x.GetString()!), MoveCore.ReadmeOld);
        Assert.Equal(MoveCore.Fat32Reason, c.GetProperty("fat32Reason").GetString());
        Assert.Equal(MoveCore.DeniedReason, c.GetProperty("deniedReason").GetString());
        Assert.Equal(MoveCore.Fat32Reason, MoveWords.ReasonFat);           // the run gives these reasons, and cannot_why reads them
        Assert.Equal(MoveCore.DeniedReason, MoveWords.ReasonUnreadable);
    }

    [Fact]
    public void Times_on_the_drive()
    {
        foreach (var e in Section("iso_seconds"))
            Assert.True(e.GetProperty("out").GetInt64() == MoveCore.IsoSeconds(Str(e, "in")), "iso_seconds(" + e.GetProperty("in").GetRawText() + ") = " + MoveCore.IsoSeconds(Str(e, "in")));
    }

    /// <summary>The arithmetic in IsoSeconds against the library, across leap years and centuries.</summary>
    [Fact]
    public void Times_on_the_drive_agree_with_the_calendar()
    {
        foreach (int year in new[] { 1970, 1999, 2000, 2024, 2026, 2100, 2400 })
            for (int month = 1; month <= 12; month++)
                foreach (int day in new[] { 1, 15, DateTime.DaysInMonth(year, month) })
                {
                    string text = FormattableString.Invariant($"{year:D4}-{month:D2}-{day:D2}T13:14:15Z");
                    Assert.Equal(new DateTimeOffset(year, month, day, 13, 14, 15, TimeSpan.Zero).ToUnixTimeSeconds(), MoveCore.IsoSeconds(text));
                    Assert.Equal(text, DriveFiles.Iso(DateTimeOffset.FromUnixTimeSeconds(MoveCore.IsoSeconds(text))));
                }
    }

    [Fact]
    public void What_an_index_holds()
    {
        foreach (var e in Section("index_totals"))
        {
            var entries = e.GetProperty("entries").EnumerateArray().Select(x => (Whole(x, "size"), Whole(x, "mtime"), MoveCore.IsDamaged(x))).ToList();
            var r = MoveCore.IndexTotals(entries, e.GetProperty("now").GetInt64());
            var o = e.GetProperty("out");
            Assert.True((o.GetProperty("files").GetInt64(), o.GetProperty("bytes").GetInt64(), o.GetProperty("recent").GetInt64()) == (r.Files, r.Bytes, r.Recent),
                "index_totals(" + e.GetProperty("entries").GetRawText() + ") = " + r);
        }
    }

    [Fact]
    public void Everyone_on_the_drive()
    {
        foreach (var e in Section("family_rows"))
        {
            var folders = e.GetProperty("folders").EnumerateArray().Select(f => new FamilyFolder(Str(f, "folder"), f.GetProperty("status"))).ToList();
            var rows = MoveCore.FamilyRows(folders, Str(e, "own"), e.GetProperty("now").GetInt64());
            var want = e.GetProperty("out").EnumerateArray().ToList();
            Assert.Equal(want.Count, rows.Count);
            for (int i = 0; i < want.Count; i++)
            {
                var w = want[i];
                var expected = new FamilyRow
                {
                    Folder = Str(w, "folder")!, Device = Str(w, "device")!, SystemName = Str(w, "system")!, Files = w.GetProperty("files").GetInt64(),
                    Bytes = w.GetProperty("bytes").GetInt64(), Recent = w.GetProperty("recent").GetInt64(), LastOk = w.GetProperty("lastOk").GetInt64(),
                    Days = w.GetProperty("days").GetInt64(), Late = w.GetProperty("late").GetBoolean(), Own = w.GetProperty("own").GetBoolean(),
                };
                Assert.True(expected == rows[i], "family_rows row " + i + " of " + e.GetProperty("folders").GetRawText() + "\nwant " + expected + "\ngot  " + rows[i]);
            }
        }
    }

    [Fact]
    public void Is_everything_safe()
    {
        foreach (var e in Section("health_days"))
            Assert.True(e.GetProperty("out").GetInt64() == MoveCore.HealthDays(e.GetProperty("now").GetInt64(), Seconds(e, "lastOk"), Seconds(e, "since")), "health_days(" + e.GetRawText() + ")");
        foreach (var e in Section("backup_health"))
        {
            var i = e.GetProperty("in");
            var s = new HealthInput
            {
                On = Bool(i, "on"), Drive = Bool(i, "drive"), Running = Bool(i, "running"), Now = Seconds(i, "now"), LastOk = Seconds(i, "lastOk"),
                Since = Seconds(i, "since"), Waiting = Seconds(i, "waiting"), Wait = Str(i, "wait"), Damaged = Seconds(i, "damaged"), Lost = Seconds(i, "lost"),
                Cannot = Seconds(i, "cannot"),
            };
            Assert.True(e.GetProperty("out").GetString() == MoveCore.BackupHealth(s), "backup_health(" + i.GetRawText() + ") = " + MoveCore.BackupHealth(s));
        }
    }

    [Fact]
    public void The_answer_in_words()
    {
        foreach (var e in Section("health_words"))
        {
            var f = e.GetProperty("facts");
            var facts = new HealthFacts
            {
                Device = Str(f, "device"), Drive = Str(f, "drive"), Days = Seconds(f, "days"), Waiting = Seconds(f, "waiting"), Safe = Seconds(f, "safe"),
                When = Str(f, "when"), Auto = Str(f, "auto"), Wait = Str(f, "wait"), Job = Str(f, "job"), Progress = Str(f, "progress"),
                Damaged = Seconds(f, "damaged"), Lost = Seconds(f, "lost"),
                Names = f.TryGetProperty("names", out var names) ? names.EnumerateArray().Select(x => x.GetString()!).ToList() : null,
                Cannot = Seconds(f, "cannot"), Why = Str(f, "why"),
                CannotNames = f.TryGetProperty("cannotNames", out var cannot) ? cannot.EnumerateArray().Select(x => x.GetString()!).ToList() : null,
            };
            var got = MoveCore.HealthWords(Str(e, "code"), facts);
            var o = e.GetProperty("out");
            var want = new HealthWording(Str(o, "headline")!, Str(o, "sentence")!, Str(o, "button")!);
            Assert.True(want == got, "health_words(" + Str(e, "code") + ", " + f.GetRawText() + ")\nwant " + want + "\ngot  " + got);
        }
    }

    [Fact]
    public void A_row_of_everyone_on_the_drive()
    {
        foreach (var e in Section("family_line"))
        {
            var r = e.GetProperty("row");
            var row = new FamilyRow { Folder = Str(r, "folder") ?? "", Device = Str(r, "device") ?? "" };
            if (Seconds(r, "files") is long files) row = row with { Files = files };
            if (Seconds(r, "lastOk") is long lastOk) row = row with { LastOk = lastOk };
            if (Seconds(r, "days") is long days) row = row with { Days = days };
            row = row with { Late = Bool(r, "late") == true, Own = Bool(r, "own") == true };
            string got = MoveCore.FamilyLine(row, Str(e, "deviceWord")!, Str(e, "size"), Str(e, "when"));
            Assert.True(Str(e, "out") == got, "family_line(" + r.GetRawText() + ") = " + got);
        }
    }

    [Fact]
    public void Checking_the_backup()
    {
        foreach (var e in Section("check_pick"))
        {
            var entries = e.GetProperty("entries").EnumerateArray().Select(x => new CheckEntry(Str(x, "id")!, x.GetProperty("size").GetInt64(), x.GetProperty("checked").GetInt64())).ToList();
            Assert.Equal(Ids(e), MoveCore.CheckPick(entries, e.GetProperty("now").GetInt64(), e.GetProperty("maxFiles").GetInt32(), e.GetProperty("maxBytes").GetInt64()));
        }
        foreach (var e in Section("check_text"))
            Assert.Equal(Str(e, "out"), MoveCore.CheckText(e.GetProperty("checked").GetInt64(), e.GetProperty("bad").GetInt64(), Str(e, "drive"),
                e.GetProperty("skipped").GetInt64(), e.GetProperty("copies").GetInt64()));
        foreach (var e in Section("damaged_name"))
            Assert.Equal(Str(e, "out"), MoveCore.DamagedName(Str(e, "name")!, e.GetProperty("n").GetInt32()));
    }

    [Fact]
    public void A_copy_marked_damaged()
    {
        foreach (var e in Section("is_damaged"))
            Assert.True(e.GetProperty("out").GetBoolean() == MoveCore.IsDamaged(e.GetProperty("entry")), "is_damaged(" + e.GetProperty("entry").GetRawText() + ")");
    }

    /// <summary>
    /// check_candidates takes the index's entries as JSON; MoveCore takes each as a CheckIndexEntry, read here the way
    /// the rule reads JSON: an entry that is not an object is null, and each value only when it is of the right kind.
    /// </summary>
    [Fact]
    public void What_a_check_may_read()
    {
        foreach (var e in Section("check_candidates"))
        {
            var entries = e.GetProperty("entries").EnumerateArray().Select(x => x.ValueKind != JsonValueKind.Object ? null
                : new CheckIndexEntry(Str(x, "remote"), Whole(x, "size"), Str(x, "sha256"), Str(x, "checked"), Str(x, "moved"), MoveCore.IsDamaged(x))).ToList();
            var got = MoveCore.CheckCandidates(entries);
            var want = e.GetProperty("out").EnumerateArray().Select(x => new CheckEntry(Str(x, "id")!, x.GetProperty("size").GetInt64(), x.GetProperty("checked").GetInt64())).ToList();
            Assert.True(want.SequenceEqual(got), "check_candidates(" + e.GetProperty("entries").GetRawText() + ")\nwant " + string.Join(", ", want) + "\ngot  " + string.Join(", ", got));
        }
        foreach (var e in Section("sound_remote"))
            Assert.True(e.GetProperty("out").GetBoolean() == MoveCore.SoundRemote(Str(e, "in")), "sound_remote(" + e.GetProperty("in").GetRawText() + ")");
    }

    [Fact]
    public void Words_for_files_that_cannot_be_backed_up_and_for_a_date()
    {
        foreach (var e in Section("cannot_why"))
            Assert.True(Str(e, "out") == MoveCore.CannotWhy(Str(e, "in")), "cannot_why(" + e.GetProperty("in").GetRawText() + ") = " + MoveCore.CannotWhy(Str(e, "in")));
        foreach (var e in Section("as_of"))
            Assert.True(Str(e, "out") == MoveCore.AsOf(Str(e, "in")), "as_of(" + e.GetProperty("in").GetRawText() + ") = " + MoveCore.AsOf(Str(e, "in")));
    }

    [Fact]
    public void When_the_read_me_is_written()
    {
        foreach (var e in Section("readme_due"))
            Assert.True(e.GetProperty("out").GetBoolean() == MoveCore.ReadmeDue(Str(e, "sha256")), "readme_due(" + e.GetProperty("sha256").GetRawText() + ")");
        // The current text is never due: only a text an earlier version wrote is replaced.
        string current = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(MoveCore.ReadmeText())));
        Assert.False(MoveCore.ReadmeDue(current));
    }

    [Fact]
    public void Names_are_sorted_as_the_reference_sorts_them()
    {
        // Python compares text by code point; UTF-16 puts an emoji (a surrogate pair) before U+FF50. CheckPick follows the reference.
        var pick = MoveCore.CheckPick([new CheckEntry("ｐhone.jpg", 1, 0), new CheckEntry("😀.jpg", 1, 0), new CheckEntry("a.jpg", 1, 0)], 1_800_000_000_000);
        Assert.Equal(["a.jpg", "ｐhone.jpg", "😀.jpg"], pick);
        Assert.True(MoveCore.CompareCodePoints("a", "ab") < 0 && MoveCore.CompareCodePoints("b", "ab") > 0 && MoveCore.CompareCodePoints("x", "x") == 0);
    }

    [Fact]
    public void Room_on_the_drive_and_reminders()
    {
        foreach (var e in Section("runway"))
        {
            var got = MoveCore.Runway(e.GetProperty("free").GetInt64(), e.GetProperty("recent").GetInt64(), Str(e, "drive"));
            var o = e.GetProperty("out");
            var want = new RunwayResult(o.GetProperty("days").GetInt64(), o.GetProperty("tight").GetBoolean(), Str(o, "text")!);
            Assert.True(want == got, "runway(" + e.GetRawText() + ") = " + got);
        }
        Assert.Equal(36500, MoveCore.Runway(long.MaxValue, 1, "Big").Days);      // no overflow on the way
        foreach (var e in Section("nudge_due"))
            Assert.True(e.GetProperty("out").GetBoolean() == MoveCore.NudgeDue(e.GetProperty("now").GetInt64(), Seconds(e, "last"), Str(e, "health")), "nudge_due(" + e.GetRawText() + ")");
    }

    [Fact]
    public void The_read_me_is_the_same_bytes_from_every_app()
    {
        var r = V.GetProperty("readme");
        string text = MoveCore.ReadmeText();
        Assert.Equal(MoveCore.Readme, Str(r, "name"));
        Assert.Equal(Str(r, "text"), text);
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(text);
        Assert.Equal(r.GetProperty("bytes").GetInt32(), bytes.Length);
        Assert.Equal(Str(r, "sha256"), Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)));
        Assert.StartsWith(MoveCore.ReadmeFirst + "\r\n", text, StringComparison.Ordinal);
        Assert.All(text, ch => Assert.True(ch < 128, "plain ASCII, so any editor shows it right"));
        Assert.DoesNotContain('\n', text.Replace("\r\n", "", StringComparison.Ordinal));     // CR LF line ends only
    }
}
