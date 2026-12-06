using ArkCleanup.Model;
using ArkCleanup.Platform;

namespace ArkCleanup.Scanning;

/// <summary>Everything one scan produced. Removal only ever acts on findings issued by a result like this.</summary>
public sealed record ScanResult
{
    public required IReadOnlyList<Finding> Findings { get; init; }
    public required IReadOnlyList<VolumeInfo> Volumes { get; init; }
    public required IReadOnlyDictionary<string, long> SpaceByKind { get; init; }
    public required IReadOnlyDictionary<string, long> TopFolders { get; init; }
    public required DateTimeOffset Started { get; init; }
    public required DateTimeOffset Finished { get; init; }
    public long FilesSeen { get; init; }
    public int FoldersDenied { get; init; }
    public bool Managed { get; init; }
    public string Machine { get; init; } = Environment.MachineName;
    public string User { get; init; } = Environment.UserName;
    public string Version { get; init; } = AppInfo.Version;

    private Dictionary<string, Finding>? _byId;

    /// <summary>True when this exact finding (same id, same paths) came from this scan.</summary>
    public bool Issued(Finding f)
    {
        _byId ??= Findings.GroupBy(x => x.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        if (!_byId.TryGetValue(f.Id, out var mine)) return false;
        if (mine.Paths.Count != f.Paths.Count) return false;
        for (int i = 0; i < mine.Paths.Count; i++)
            if (!string.Equals(mine.Paths[i].Path, f.Paths[i].Path, StringComparison.Ordinal) || mine.Paths[i].Mode != f.Paths[i].Mode) return false;
        return true;
    }

    public VolumeInfo? SystemVolume => Volumes.FirstOrDefault(v => v.IsSystem) ?? (Volumes.Count > 0 ? Volumes[0] : null);

    public long TotalBytes(Tier tier, FindingKind? kind = FindingKind.Files) =>
        Findings.Where(f => f.Tier == tier && (kind is null || f.Kind == kind)).Sum(f => f.Bytes);
}

/// <summary>
/// Runs the phases in a fixed order and finalises the list. The same disk state always gives the same
/// list in the same order: fixed rules, sorted listings, no sampling, deterministic tie-breaks.
/// </summary>
public sealed class Scanner(KnownFolders folders, IFileFacts facts, IProcessProbe processes, ISystemInspector? system, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public ScanResult Scan(ScanOptions options, IProgress<ScanProgress>? progress = null, CancellationToken cancel = default)
    {
        var started = _time.GetUtcNow();
        var ctx = new ScanContext(folders, facts, processes, options, _time, progress, cancel);
        if (system is not null)
        {
            try { ctx.InstalledApps = system.InstalledAppNames(); } catch (Exception) { ctx.InstalledApps = []; }
        }

        KnownLocationsPhase.Run(ctx);
        BrowsersPhase.Run(ctx);
        EditorsPhase.Run(ctx);
        LeftoversPhase.Run(ctx);
        AppDataPhase.Run(ctx);
        HomeWalkPhase.Run(ctx);
        DuplicatesPhase.Run(ctx);

        IReadOnlyList<VolumeInfo> volumes = [];
        if (system is not null)
        {
            ctx.Report("Windows");
            try { volumes = system.Volumes(); } catch (Exception) { }
            if (options.IncludeSystem)
            {
                foreach (var f in SafeInspect(system, ctx)) ctx.Add(f);
            }
        }

        ctx.Report("Sorting");
        var findings = Finalize(ctx.Findings);
        return new ScanResult
        {
            Findings = findings,
            Volumes = volumes,
            SpaceByKind = ctx.SpaceByKind.OrderByDescending(k => k.Value).ToDictionary(k => k.Key, k => k.Value),
            TopFolders = ctx.TopFolders.OrderByDescending(k => k.Value).Take(25).ToDictionary(k => k.Key, k => k.Value, StringComparer.OrdinalIgnoreCase),
            Started = started,
            Finished = _time.GetUtcNow(),
            FilesSeen = ctx.FilesSeen,
            FoldersDenied = ctx.FoldersDenied,
            Managed = options.Policy.Managed,
            User = folders.UserName,
        };
    }

    private static IEnumerable<Finding> SafeInspect(ISystemInspector system, ScanContext ctx)
    {
        List<Finding> list;
        try { list = system.Inspect(ctx).ToList(); }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { list = []; }
        return list;
    }

    /// <summary>
    /// Drops exact repeats and items inside another item (the outer one wins), then sorts: tier, size
    /// (largest first), detail, id. A path listed twice keeps the finding in the lower tier.
    /// </summary>
    internal static List<Finding> Finalize(IEnumerable<Finding> all)
    {
        var list = all.OrderBy(f => f.Tier).ThenByDescending(f => f.Bytes).ThenBy(f => f.Detail, StringComparer.Ordinal).ThenBy(f => f.Id, StringComparer.Ordinal).ToList();
        var files = list.Where(f => f.Kind == FindingKind.Files && f.Paths.Count > 0).ToList();

        // Outermost first: shorter paths before longer ones, so a parent is kept before its children are seen.
        var byDepth = files.SelectMany(f => f.Paths.Select(p => (Finding: f, Path: PathUtil.Normalize(p.Path))))
            .OrderBy(x => x.Path.Length).ThenBy(x => x.Finding.Tier).ThenBy(x => x.Finding.Category == "duplicate" ? 1 : 0).ToList();
        var kept = new Dictionary<string, Finding>(PathUtil.Comparer);
        var dropPath = new HashSet<(string FindingId, string Path)>();
        foreach (var (finding, path) in byDepth)
        {
            if (kept.TryGetValue(path, out var owner) && !ReferenceEquals(owner, finding)) { dropPath.Add((finding.Id, path)); continue; }
            if (HasKeptAncestor(kept, path, finding)) { dropPath.Add((finding.Id, path)); continue; }
            kept[path] = finding;
        }

        var result = new List<Finding>(list.Count);
        foreach (var f in list)
        {
            if (f.Kind != FindingKind.Files || f.Paths.Count == 0) { result.Add(f); continue; }
            var paths = f.Paths.Where(p => !dropPath.Contains((f.Id, PathUtil.Normalize(p.Path)))).ToList();
            if (paths.Count == 0) continue;
            result.Add(paths.Count == f.Paths.Count ? f : f with { Paths = paths, Bytes = paths.Sum(p => p.Bytes), Files = paths.Sum(p => p.Files) });
        }
        return result.OrderBy(f => f.Tier).ThenByDescending(f => f.Bytes).ThenBy(f => f.Detail, StringComparer.Ordinal).ThenBy(f => f.Id, StringComparer.Ordinal).ToList();
    }

    private static bool HasKeptAncestor(Dictionary<string, Finding> kept, string path, Finding self)
    {
        string? parent = Path.GetDirectoryName(path);
        while (!string.IsNullOrEmpty(parent))
        {
            if (kept.TryGetValue(parent, out var owner) && !ReferenceEquals(owner, self)) return true;
            string? next = Path.GetDirectoryName(parent);
            if (next == parent) break;
            parent = next;
        }
        return false;
    }
}

public static class AppInfo
{
    public static string Version { get; } =
        typeof(AppInfo).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion.Split('+')[0] ?? "0.0.0";
}
