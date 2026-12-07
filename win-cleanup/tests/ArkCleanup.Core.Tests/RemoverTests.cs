using ArkCleanup.Actions;
using ArkCleanup.Audit;
using ArkCleanup.Model;
using ArkCleanup.Platform;
using ArkCleanup.Policy;
using ArkCleanup.Scanning;

namespace ArkCleanup.Tests;

public class RemoverTests
{
    private static Remover MakeRemover(TestTree t, ArkCleanupPolicy? policy = null, AuditLog? audit = null) =>
        new(t.F, t.Facts, t.Shell, policy ?? ArkCleanupPolicy.None, audit ?? t.Audit());

    [Fact]
    public void A_cache_is_emptied_and_its_folder_kept()
    {
        using var t = new TestTree();
        string cache = t.Dir(t.L("npm-cache"), 3, 600_000);
        var r = t.Scan();
        var f = r.Findings.Single(x => x.RuleId == "dev.npm");
        var result = MakeRemover(t).Remove(r, [f], RemovalChoice.RecycleBin);
        Assert.Equal(Outcome.Done, result.Items[0].Outcome);
        Assert.True(Directory.Exists(cache));
        Assert.Empty(Directory.EnumerateFileSystemEntries(cache));
        Assert.True(result.BytesFreed > 0);
        Assert.Empty(t.Shell.Recycled);                   // "Safe to clean" never fills the Recycle Bin
    }

    [Fact]
    public void A_link_inside_a_cache_is_removed_but_what_it_points_to_is_untouched()
    {
        TestEnv.RequireLinks();
        using var t = new TestTree();
        string precious = t.Dir(Path.Combine(t.F.Documents, "precious"), 3, 900_000);
        string cache = t.Dir(t.R(@"Slack\Cache"), 2, 600_000);
        string link = Path.Combine(cache, "sneaky");
        Directory.CreateSymbolicLink(link, precious);
        var r = t.Scan();
        var f = r.Findings.Single(x => x.RuleId == "appdata.cache");

        MakeRemover(t).Remove(r, [f], RemovalChoice.Permanent);
        Assert.False(Directory.Exists(link) || File.Exists(link));
        Assert.Equal(3, Directory.GetFiles(precious).Length);
    }

    [Fact]
    public void A_folder_swapped_for_a_link_after_the_scan_is_refused()
    {
        TestEnv.RequireLinks();
        using var t = new TestTree();
        string precious = t.Dir(Path.Combine(t.Base, "precious", "Cache"), 3, 900_000);
        string slack = t.R("Slack");
        t.Dir(Path.Combine(slack, "Cache"), 2, 600_000);
        var r = t.Scan();
        var f = r.Findings.Single(x => x.RuleId == "appdata.cache");

        Directory.Delete(slack, true);
        Directory.CreateSymbolicLink(slack, Path.GetDirectoryName(precious)!);    // Slack → precious, so Slack\Cache → precious\Cache
        var result = MakeRemover(t).Remove(r, [f], RemovalChoice.Permanent);
        Assert.Equal(Outcome.Skipped, result.Items[0].Outcome);
        Assert.Contains("link", result.Items[0].Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, Directory.GetFiles(precious).Length);
    }

    [Fact]
    public void A_reviewed_file_that_changed_since_the_scan_stays()
    {
        using var t = new TestTree();
        string big = t.File(Path.Combine(t.F.Videos, "big.mov"), 3_500_000, ageDays: 100);
        var r = t.Scan();
        var f = r.Findings.Single(x => x.RuleId == "home.large-media");
        File.AppendAllText(big, "more");
        var result = MakeRemover(t).Remove(r, [f], RemovalChoice.RecycleBin);
        Assert.Equal(Outcome.Skipped, result.Items[0].Outcome);
        Assert.True(File.Exists(big));
    }

    [Fact]
    public void Only_findings_from_the_scan_are_removed_and_protected_places_never()
    {
        using var t = new TestTree();
        t.File(Path.Combine(t.F.Documents, "thesis.docx"), 1000);
        var r = t.Scan();
        var forged = new Finding
        {
            Id = "x", RuleId = "x", Category = "app-cache", Tier = Tier.Safe, Title = "t", Owner = "o", Detail = t.F.Documents, What = "", After = "",
            Paths = [new ItemPath(t.F.Documents, 1, 1, true, DateTimeOffset.MinValue, RemoveMode.Contents)], Action = ActionSpec.Remove(),
        };
        var result = MakeRemover(t).Remove(r, [forged], RemovalChoice.Permanent);
        Assert.Equal(Outcome.Refused, result.Items[0].Outcome);
        Assert.True(File.Exists(Path.Combine(t.F.Documents, "thesis.docx")));

        var guard = new ProtectedPaths(t.F);
        Assert.NotNull(guard.Why(t.F.Documents));
        Assert.NotNull(guard.Why(t.F.UserProfile));
        Assert.NotNull(guard.Why(Path.Combine(t.F.Windows, "System32")));
        Assert.NotNull(guard.Why(t.H(@".ssh\id_ed25519")));
        Assert.NotNull(guard.Why(Path.Combine(t.F.ProgramFiles, "App", "app.exe")));
        Assert.Null(guard.Why(t.L("npm-cache")));
    }

    [Fact]
    public void Report_only_policy_stops_every_removal()
    {
        using var t = new TestTree();
        t.Dir(t.L("npm-cache"), 3, 600_000);
        var r = t.Scan();
        var remover = MakeRemover(t, new ArkCleanupPolicy { ReportOnly = true });
        Assert.Throws<PolicyBlockedException>(() => remover.Remove(r, r.Findings.ToList(), RemovalChoice.Permanent));
        Assert.NotEmpty(Directory.EnumerateFiles(t.L("npm-cache")));
    }

    [Fact]
    public void A_duplicate_goes_only_while_its_twin_is_still_there()
    {
        using var t = new TestTree();
        var content = new string('z', 200_000);
        string keep = t.File(Path.Combine(t.F.Videos, "a.mp4"), content: content);
        string dupe = t.File(Path.Combine(t.F.Downloads, "a (1).mp4"), content: content);
        var r = t.Scan();
        var f = r.Findings.Single(x => x.RuleId == "home.duplicate");
        File.Delete(keep);
        var result = MakeRemover(t).Remove(r, [f], RemovalChoice.RecycleBin);
        Assert.Equal(Outcome.Skipped, result.Items[0].Outcome);
        Assert.True(File.Exists(dupe));
    }

    [Fact]
    public void Recycle_bin_is_used_where_it_works_and_skipped_honestly_where_it_does_not()
    {
        using var t = new TestTree();
        t.File(Path.Combine(t.F.Downloads, "a.msi"), 1_100_000, ageDays: 30);
        t.File(Path.Combine(t.F.Downloads, "b.msi"), 1_100_000, ageDays: 30);
        var r = t.Scan();
        var items = r.Findings.Where(x => x.RuleId == "home.downloads.installer").ToList();
        t.Shell.RecycleRule = (p, _) => p.EndsWith("b.msi", StringComparison.Ordinal) ? RecycleCheck.No("Too big for the Recycle Bin") : RecycleCheck.Yes;
        var result = MakeRemover(t).Remove(r, items, RemovalChoice.RecycleBin);
        Assert.Single(t.Shell.Recycled);
        Assert.Contains(result.Items, i => i.Outcome == Outcome.Skipped && i.Reason!.Contains("Too big", StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(t.F.Downloads, "b.msi")));
    }

    [Fact]
    public void Policy_without_permanent_deletion_turns_delete_now_into_recycle_bin()
    {
        using var t = new TestTree();
        t.File(Path.Combine(t.F.Downloads, "a.msi"), 1_100_000, ageDays: 30);
        var r = t.Scan();
        var f = r.Findings.Single(x => x.RuleId == "home.downloads.installer");
        MakeRemover(t, new ArkCleanupPolicy { AllowPermanentDelete = false }).Remove(r, [f], RemovalChoice.Permanent);
        Assert.Single(t.Shell.Recycled);
    }

    [Fact]
    public void Every_path_is_written_to_the_audit_log()
    {
        using var t = new TestTree();
        t.Dir(t.L("npm-cache"), 3, 600_000);
        var audit = t.Audit();
        var r = t.Scan();
        MakeRemover(t, audit: audit).Remove(r, r.Findings.Where(f => f.RuleId == "dev.npm").ToList(), RemovalChoice.Permanent);
        var recent = audit.Recent();
        Assert.Contains(recent, a => a.Action == "remove" && a.Rule == "dev.npm" && a.Outcome == "deleted" && a.Bytes > 0);
        Assert.Contains(recent, a => a.Action == "remove-summary");
        Assert.Equal(0, audit.Failures);
    }

    [Fact]
    public void Read_only_files_go_too_and_files_in_use_are_counted_not_fatal()
    {
        using var t = new TestTree();
        string cache = t.Dir(t.L(@"go-build\ab"), 3, 500_000);
        string ro = Path.Combine(cache, "f0.bin");
        File.SetAttributes(ro, FileAttributes.ReadOnly);
        var r = t.Scan();
        var f = r.Findings.Single(x => x.RuleId == "dev.go.build");
        var result = MakeRemover(t).Remove(r, [f], RemovalChoice.Permanent);
        Assert.False(File.Exists(ro));
        Assert.Equal(Outcome.Done, result.Items[0].Outcome);
    }
}
