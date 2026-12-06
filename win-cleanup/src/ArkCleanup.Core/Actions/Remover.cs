using ArkCleanup.Audit;
using ArkCleanup.Model;
using ArkCleanup.Platform;
using ArkCleanup.Policy;
using ArkCleanup.Scanning;

namespace ArkCleanup.Actions;

/// <summary>How the person chose to remove things outside "Safe to clean".</summary>
public enum RemovalChoice
{
    /// <summary>Recycle Bin: recoverable (the safest; the default).</summary>
    RecycleBin,
    /// <summary>Delete now: the space comes back at once.</summary>
    Permanent,
}

public enum Outcome { Done, Partial, Skipped, Refused }

public sealed record FindingOutcome(string FindingId, string Title, string Owner, Outcome Outcome, long BytesFreed, long BytesRecycled, string? Reason);

public sealed record RemovalResult(IReadOnlyList<FindingOutcome> Items, long BytesFreed, long BytesRecycled, long FreeBefore, long FreeAfter)
{
    public long FilesInUse { get; init; }
    public int Done => Items.Count(i => i.Outcome == Outcome.Done);
    public int NotDone => Items.Count(i => i.Outcome is Outcome.Skipped or Outcome.Refused);
}

/// <summary>Thrown when policy forbids a removal at all (report-only PCs).</summary>
public sealed class PolicyBlockedException(string message) : InvalidOperationException(message);

/// <summary>
/// Removes findings, with every guard checked at the moment of removal:
///  * only findings this scan issued, with exactly the paths it issued;
///  * never a protected place, an excluded folder, or anything reached through a link;
///  * a file that changed since the scan is left alone (for the cards a person reviews);
///  * a duplicate only while its twin is still there with the same size;
///  * the Recycle Bin is used only where Windows would really keep the item (otherwise skipped, not silently deleted);
///  * policy (report-only, no permanent deletion) wins over the person's choice.
/// Every path's outcome is written to the audit log.
/// </summary>
public sealed class Remover(KnownFolders folders, IFileFacts facts, IShell shell, ArkCleanupPolicy policy, AuditLog audit, Func<string, string?>? whoHolds = null)
{
    private readonly ProtectedPaths _protected = new(folders);

    public RemovalResult Remove(ScanResult issuedBy, IReadOnlyList<Finding> findings, RemovalChoice choice, IReadOnlyList<string>? excluded = null,
        IProgress<(int Done, int Total, string Path)>? progress = null, CancellationToken cancel = default)
    {
        if (policy.ReportOnly)
        {
            audit.Write(new AuditRecord { Action = "remove", Outcome = "refused", Reason = "Report-only policy" });
            throw new PolicyBlockedException("Your organisation has set ARK Cleanup to report only. Nothing can be removed on this PC.");
        }
        string anchorPath = folders.SystemDrive;
        long freeBefore = SafeFree(anchorPath);
        var outcomes = new List<FindingOutcome>();
        long freed = 0, recycled = 0, inUse = 0;
        int index = 0;
        var del = new SafeDelete(facts, cancel);
        var walker = new Walker(facts, cancel);
        var excl = (excluded ?? []).Concat(policy.ExcludedPaths).Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();

        foreach (var f in findings)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Report((index++, findings.Count, f.Detail));
            if (f.Kind != FindingKind.Files || f.Action.Kind != ActionKind.Remove)
            {
                outcomes.Add(Refuse(f, "Not something ARK Cleanup removes itself"));
                continue;
            }
            if (!issuedBy.Issued(f))
            {
                outcomes.Add(Refuse(f, "Not from the latest scan"));
                continue;
            }
            bool permanent = f.Tier == Tier.Safe || (choice == RemovalChoice.Permanent && policy.AllowPermanentDelete);
            long fFreed = 0, fRecycled = 0;
            int skipped = 0;
            string? reason = null;

            foreach (var item in f.Paths)
            {
                cancel.ThrowIfCancellationRequested();
                string? why = Guard(f, item, walker, excl);
                if (why is not null)
                {
                    skipped++;
                    reason ??= why;
                    Log(f, item, permanent, "skipped", why, 0);
                    continue;
                }
                if (!File.Exists(item.Path) && !Directory.Exists(item.Path))
                {
                    Log(f, item, permanent, "gone", "Already gone", 0);
                    continue;
                }
                if (!permanent)
                {
                    var check = shell.CanRecycle(item.Path, item.Bytes);
                    if (!check.Ok)
                    {
                        skipped++;
                        reason ??= check.Reason;
                        Log(f, item, false, "skipped", check.Reason, 0);
                        continue;
                    }
                    try
                    {
                        shell.Recycle(item.Path);
                        fRecycled += item.Bytes;
                        Log(f, item, false, "recycled", null, item.Bytes);
                    }
                    catch (Exception ex)
                    {
                        skipped++;
                        reason ??= "Could not move it to the Recycle Bin: " + ex.Message;
                        Log(f, item, false, "failed", ex.Message, 0);
                    }
                    continue;
                }
                var outcome = item.Mode == RemoveMode.Contents ? del.Contents(item.Path) : del.Whole(item.Path);
                fFreed += outcome.BytesFreed;
                inUse += outcome.FilesSkipped;
                if (outcome.FilesSkipped > 0)
                {
                    skipped++;
                    string holder = outcome.FirstSkipped is not null ? whoHolds?.Invoke(outcome.FirstSkipped) ?? "" : "";
                    reason ??= outcome.FilesSkipped == 1
                        ? $"1 file was in use{(holder.Length > 0 ? " by " + holder : "")}"
                        : $"{outcome.FilesSkipped:N0} files were in use{(holder.Length > 0 ? " (for example by " + holder + ")" : "")}";
                }
                Log(f, item, true, outcome.FilesSkipped > 0 ? "partial" : "deleted", outcome.Reason, outcome.BytesFreed);
            }

            freed += fFreed;
            recycled += fRecycled;
            var result = (fFreed + fRecycled, skipped) switch
            {
                (_, 0) => Outcome.Done,
                (0, _) => Outcome.Skipped,
                _ => Outcome.Partial,
            };
            outcomes.Add(new FindingOutcome(f.Id, f.Title, f.Owner, result, fFreed, fRecycled, reason));
        }

        progress?.Report((findings.Count, findings.Count, ""));
        var r = new RemovalResult(outcomes, freed, recycled, freeBefore, SafeFree(anchorPath)) { FilesInUse = inUse };
        audit.Write(new AuditRecord
        {
            Action = "remove-summary",
            Bytes = freed + recycled,
            Outcome = $"{r.Done} done, {r.NotDone} not done",
            Mode = choice == RemovalChoice.Permanent ? "permanent" : "recycle-bin",
        });
        return r;
    }

    /// <summary>The reason this path must be left alone right now, or null when it may go.</summary>
    internal string? Guard(Finding f, ItemPath item, Walker walker, string[] excluded)
    {
        if (_protected.Why(item.Path) is string p && !(item.Mode == RemoveMode.Contents && IsContentsAllowed(item.Path))) return p;
        foreach (var x in excluded)
            if (PathUtil.IsUnder(item.Path, x)) return "In a folder you or your organisation excluded";
        if (ThroughLink(item.Path)) return "Reached through a link (junction or shortcut folder); left alone";
        if (f.Twin is not null)
        {
            try
            {
                var twin = new FileInfo(f.Twin);
                if (!twin.Exists || twin.Length != item.Length) return "The copy that was to stay has changed or gone, so this one stays too";
            }
            catch (Exception) { return "Could not check the copy that was to stay"; }
        }
        if (f.Tier != Tier.Safe && !item.IsDirectory && item.Length > 0)
        {
            try
            {
                var fi = new FileInfo(item.Path);
                if (fi.Exists && (fi.Length != item.Length || Math.Abs((fi.LastWriteTimeUtc - item.LastWrite.UtcDateTime).TotalSeconds) > 2))
                    return "Changed since the scan";
            }
            catch (Exception) { }
        }
        if (f.Tier == Tier.Review && item.IsDirectory && item.Bytes > 0)
        {
            var now = walker.MeasurePath(item.Path);
            long diff = Math.Abs(now.Bytes - item.Bytes);
            if (diff > Math.Max(item.Bytes / 10, 50L << 20)) return "Changed since the scan";
        }
        return null;
    }

    /// <summary>The contents (not the folder itself) of Temp may go even though Temp itself is protected.</summary>
    private bool IsContentsAllowed(string path) => PathUtil.Same(path, folders.Temp);

    /// <summary>
    /// True when some folder between the nearest known root and the path is a link. A rule's folder could
    /// have been swapped for a junction to somewhere else after the scan; deleting "through" it would hit the target.
    /// </summary>
    internal bool ThroughLink(string path)
    {
        string full = PathUtil.Normalize(path);
        string? anchor = Anchors().Where(a => PathUtil.IsUnder(full, a)).OrderByDescending(a => a.Length).FirstOrDefault();
        if (anchor is null) return false;
        string? dir = Path.GetDirectoryName(full);
        while (dir is not null && dir.Length > anchor.Length && PathUtil.IsUnder(dir, anchor, allowSame: false))
        {
            try
            {
                var attrs = File.GetAttributes(dir);
                if ((attrs & FileAttributes.ReparsePoint) != 0 && facts.GetLinkKind(dir, attrs) is LinkKind.Link or LinkKind.Unknown) return true;
            }
            catch (Exception) { return false; }
            dir = Path.GetDirectoryName(dir);
        }
        return false;
    }

    private IEnumerable<string> Anchors()
    {
        var f = folders;
        foreach (var p in new[] { f.UserProfile, f.LocalAppData, f.RoamingAppData, f.LocalLow, f.Temp, f.Downloads, f.Documents, f.Desktop, f.Pictures, f.Videos, f.Music, f.ProgramData })
            if (!string.IsNullOrEmpty(p)) yield return PathUtil.Normalize(p);
        foreach (var p in f.CloudRoots.Concat(f.AppRoots.Values)) yield return PathUtil.Normalize(p);
    }

    private long SafeFree(string path)
    {
        try { return shell.FreeBytes(path); } catch (Exception) { return 0; }
    }

    private FindingOutcome Refuse(Finding f, string why)
    {
        audit.Write(new AuditRecord { Action = "remove", FindingId = f.Id, Rule = f.RuleId, Category = f.Category, Tier = (int)f.Tier, Outcome = "refused", Reason = why });
        return new FindingOutcome(f.Id, f.Title, f.Owner, Outcome.Refused, 0, 0, why);
    }

    private void Log(Finding f, ItemPath item, bool permanent, string outcome, string? reason, long bytes) =>
        audit.Write(new AuditRecord
        {
            Action = "remove",
            FindingId = f.Id,
            Rule = f.RuleId,
            Category = f.Category,
            Tier = (int)f.Tier,
            Path = item.Path,
            Bytes = bytes,
            Mode = permanent ? (item.Mode == RemoveMode.Contents ? "delete-contents" : "delete") : "recycle-bin",
            Outcome = outcome,
            Reason = reason,
        });
}
