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
            var index = e.GetProperty("index").EnumerateArray().Select(x => (Str(x, "source"), x.GetProperty("size").GetInt64(), x.GetProperty("mtime").GetInt64())).ToList();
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
}
