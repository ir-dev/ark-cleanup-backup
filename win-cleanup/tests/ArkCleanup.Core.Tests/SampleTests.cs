using ArkCleanup.Actions;
using ArkCleanup.Audit;
using ArkCleanup.Model;
using ArkCleanup.Platform;
using ArkCleanup.Policy;
using ArkCleanup.Sample;
using ArkCleanup.Scanning;

namespace ArkCleanup.Tests;

public class SampleTests
{
    [Fact]
    public void The_sample_pc_fills_all_three_cards_and_cleaning_frees_its_space()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ark-cleanup-tests", "sample-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var s = SampleMachine.Build(dir);
            var scanner = new Scanner(s.Folders, s.Facts, NoProcesses.Instance, s.Inspector);
            var r = scanner.Scan(new ScanOptions());
            foreach (var tier in new[] { Tier.Safe, Tier.Restorable, Tier.Review })
                Assert.True(r.TotalBytes(tier) > 5L << 30, $"{tier}: {r.TotalBytes(tier)}");
            Assert.Contains(r.Findings, f => f.RuleId == "home.duplicate");
            Assert.Contains(r.Findings, f => f.RuleId == "home.online-only");
            Assert.Contains(r.Findings, f => f.RuleId == "leftover.teams-classic");
            Assert.Contains(r.Findings, f => f.Kind == FindingKind.System);
            Assert.Contains(r.Findings, f => f.Kind == FindingKind.Advice);
            Assert.DoesNotContain(r.Findings, f => f.Paths.Any(p => p.Path.EndsWith("fresh-download.part", StringComparison.Ordinal)));

            long freeBefore = s.Shell.FreeBytes(s.Folders.SystemDrive);
            var remover = new Remover(s.Folders, s.Facts, s.Shell, ArkCleanupPolicy.None, AuditLog.None);
            var safe = r.Findings.Where(f => f.Tier == Tier.Safe && f.Kind == FindingKind.Files && f.Action.Kind == ActionKind.Remove).ToList();
            var result = remover.Remove(r, safe, RemovalChoice.Permanent);
            Assert.All(result.Items, i => Assert.Equal(Outcome.Done, i.Outcome));
            long freeAfter = s.Shell.FreeBytes(s.Folders.SystemDrive);
            Assert.True(freeAfter - freeBefore > 10L << 30, $"freed {freeAfter - freeBefore}");

            var again = scanner.Scan(new ScanOptions());
            Assert.True(again.TotalBytes(Tier.Safe) < r.TotalBytes(Tier.Safe) / 4);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (Exception) { }
        }
    }
}
