using System.IO.Pipes;
using System.Text.Json;
using ArkCleanup.Audit;
using ArkCleanup.Elevation;
using ArkCleanup.Model;
using ArkCleanup.Policy;
using ArkCleanup.Reporting;

namespace ArkCleanup.Tests;

public class PolicyTests
{
    [Fact]
    public void Machine_policy_wins_over_user_policy_value_by_value()
    {
        var machine = new DictionaryPolicySource(new Dictionary<string, object> { ["ReportOnly"] = 1, ["DisabledRules"] = new[] { "dev.*", "duplicate" } });
        var user = new DictionaryPolicySource(new Dictionary<string, object> { ["ReportOnly"] = 0, ["MaxTier"] = 2, ["LargeFileMB"] = 5 });
        var p = ArkCleanupPolicy.Load(machine, user);
        Assert.True(p.ReportOnly);
        Assert.Equal(Tier.Restorable, p.MaxTier);
        Assert.Equal(50, p.LargeFileMB);                   // clamped to the minimum
        Assert.True(p.Managed);
        Assert.True(p.IsDisabled("dev.npm", "pkg-cache"));
        Assert.True(p.IsDisabled("home.duplicate", "duplicate"));
        Assert.False(p.IsDisabled("win.temp", "temp"));
    }

    [Fact]
    public void No_policy_means_unmanaged_defaults()
    {
        var p = ArkCleanupPolicy.Load(EmptyPolicySource.Instance, EmptyPolicySource.Instance);
        Assert.False(p.Managed);
        Assert.False(p.ReportOnly);
        Assert.True(p.AllowSystemCleanup);
        Assert.False(p.AllowProfileCleanup);
        Assert.Equal(Tier.Review, p.MaxTier);
    }
}

public class ElevationTests
{
    private sealed class FakeRunner : ISystemTaskRunner
    {
        public List<string> Ran { get; } = [];
        public async Task<TaskResult> RunAsync(string task, IReadOnlyDictionary<string, string> args, IProgress<string> progress, CancellationToken cancel)
        {
            Ran.Add(task);
            progress.Report("step 1");
            progress.Report("step 2");
            await Task.Yield();
            return new TaskResult { Ok = true, BytesFreed = 42, Summary = "ok " + task };
        }
    }

    private static async Task<(ElevationSession Session, Task Server, FakeRunner Runner)> Connect(ArkCleanupPolicy policy, AuditLog audit)
    {
        string name = "ark-cleanup-test-" + Guid.NewGuid().ToString("N")[..8];
        var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        var runner = new FakeRunner();
        var accept = server.WaitForConnectionAsync();
        await client.ConnectAsync(5000);
        await accept;
        // Production: the GUI is the pipe server, the elevated helper the client that serves tasks.
        var worker = new ElevatedWorker(runner, policy, audit);
        var serving = Task.Run(() => worker.ServeAsync(client));
        var session = new ElevationSession(server);
        Assert.True(await session.HandshakeAsync(CancellationToken.None));
        return (session, serving, runner);
    }

    [Fact]
    public async Task Tasks_run_with_progress_and_several_share_one_session()
    {
        using var t = new TestTree();
        var audit = t.Audit();
        var (session, serving, runner) = await Connect(ArkCleanupPolicy.None, audit);
        var lines = new List<string>();
        var r1 = await session.RunAsync(SystemTaskIds.SystemTemp, null, new SyncProgress(lines.Add));
        var r2 = await session.RunAsync(SystemTaskIds.MemoryDumps);
        await session.DisposeAsync();
        await serving.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(r1.Ok);
        Assert.Equal(42, r2.BytesFreed);
        Assert.Equal(["step 1", "step 2"], lines);
        Assert.Equal([SystemTaskIds.SystemTemp, SystemTaskIds.MemoryDumps], runner.Ran);
        Assert.Contains(audit.Recent(), a => a.Action == "system-task" && a.Rule == SystemTaskIds.MemoryDumps && a.Outcome == "done");
    }

    [Fact]
    public async Task Unknown_tasks_and_tasks_policy_forbids_are_refused_without_running()
    {
        using var t = new TestTree();
        var (session, serving, runner) = await Connect(new ArkCleanupPolicy { AllowSystemCleanup = false }, t.Audit());
        var bad = await session.RunAsync("format-c");
        var forbidden = await session.RunAsync(SystemTaskIds.WindowsUpdate);
        var analyze = await session.RunAsync(SystemTaskIds.Analyze);
        var profiles = await session.RunAsync(SystemTaskIds.UserProfiles);
        await session.DisposeAsync();
        await serving.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(bad.Ok);
        Assert.Contains("Unknown task", bad.Summary, StringComparison.Ordinal);
        Assert.False(forbidden.Ok);
        Assert.True(analyze.Ok);                           // measuring is always allowed
        Assert.False(profiles.Ok);
        Assert.Equal([SystemTaskIds.Analyze], runner.Ran);
    }

    private sealed class SyncProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }
}

public class AuditAndReportTests
{
    [Fact]
    public void Audit_lines_are_json_and_a_central_copy_is_written_per_computer()
    {
        using var t = new TestTree();
        string central = Path.Combine(t.Base, "share");
        var audit = new AuditLog(Path.Combine(t.Base, "audit"), central, edition: "Installer", time: t.Time);
        audit.Write(new AuditRecord { Action = "remove", Path = @"C:\x", Bytes = 10, Outcome = "deleted" });
        string line = File.ReadAllLines(audit.CurrentFile!).Single();
        using var doc = JsonDocument.Parse(line);
        Assert.Equal("remove", doc.RootElement.GetProperty("action").GetString());
        Assert.Equal("Installer", doc.RootElement.GetProperty("edition").GetString());
        Assert.Single(Directory.GetFiles(central, "*.jsonl"));
    }

    [Fact]
    public void Report_has_a_versioned_schema_and_csv_cells_cannot_become_formulas()
    {
        using var t = new TestTree();
        t.Dir(t.L("npm-cache"), 3, 600_000);
        // A folder named like a spreadsheet formula. It must be a legal name on Windows too: no | / \ : * ? " < >.
        t.Dir(t.R(@"=cmd+'calc'!A1\Cache"), 3, 600_000);
        var r = t.Scan();
        using var doc = JsonDocument.Parse(Report.Json(r));
        Assert.Equal("ark-cleanup.report/1", doc.RootElement.GetProperty("schema").GetString());
        Assert.True(doc.RootElement.GetProperty("findings").GetArrayLength() > 0);
        string csv = Report.Csv(r);
        Assert.DoesNotContain(",\"=cmd", csv, StringComparison.Ordinal);
        Assert.Contains("\"'=cmd", csv, StringComparison.Ordinal);
    }
}
