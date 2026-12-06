using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using ArkCleanup.Catalogue;
using ArkCleanup.Model;
using ArkCleanup.Platform;

namespace ArkCleanup.Scanning;

/// <summary>A machine-level source of findings (System and Insights tabs). Windows has the real one; the sample has a pretend one.</summary>
public interface ISystemInspector
{
    /// <summary>Volumes to show in the ring and on Insights.</summary>
    IReadOnlyList<VolumeInfo> Volumes();
    /// <summary>Names of installed apps, used as evidence that an installer in Downloads was already used.</summary>
    IReadOnlyList<string> InstalledAppNames();
    /// <summary>System, Apps and Advice findings. Called once per scan, after the file phases.</summary>
    IEnumerable<Finding> Inspect(ScanContext ctx);
}

public sealed record VolumeInfo(string Name, string Root, long TotalBytes, long FreeBytes, bool IsSystem)
{
    public long UsedBytes => TotalBytes - FreeBytes;
    public double UsedFraction => TotalBytes <= 0 ? 0 : (double)UsedBytes / TotalBytes;
}

/// <summary>Everything a scan phase needs, and the one place findings are created.</summary>
public sealed class ScanContext
{
    private readonly ConcurrentBag<Finding> _findings = [];
    private readonly ConcurrentDictionary<string, byte> _claimed = new(PathUtil.Comparer);
    private readonly ConcurrentDictionary<string, long> _byKind = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _topFolders = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _owners = new(PathUtil.Comparer);
    private readonly IProgress<ScanProgress>? _progress;
    private long _bytes;
    private int _count;

    public ScanContext(KnownFolders folders, IFileFacts facts, IProcessProbe processes, ScanOptions options, TimeProvider time,
        IProgress<ScanProgress>? progress, CancellationToken cancel)
    {
        Folders = folders;
        Facts = facts;
        Processes = processes;
        Options = options;
        Time = time;
        Now = time.GetUtcNow();
        Cancel = cancel;
        _progress = progress;
        Walker = new Walker(facts, cancel);
        Excluded = options.Excluded.Where(p => !string.IsNullOrWhiteSpace(p)).Select(PathUtil.Normalize).ToArray();
    }

    public KnownFolders Folders { get; }
    public IFileFacts Facts { get; }
    public IProcessProbe Processes { get; }
    public ScanOptions Options { get; }
    public TimeProvider Time { get; }
    public DateTimeOffset Now { get; }
    public CancellationToken Cancel { get; }
    public Walker Walker { get; }
    public IReadOnlyList<string> Excluded { get; }
    public IReadOnlyList<string> InstalledApps { get; set; } = [];
    /// <summary>Files the home walk saw that are big enough to be duplicates (filled by HomeWalk, read by Duplicates).</summary>
    public ConcurrentBag<Entry> DuplicateCandidates { get; } = [];
    public IReadOnlyDictionary<string, long> SpaceByKind => _byKind;
    public IReadOnlyDictionary<string, long> TopFolders => _topFolders;
    internal long FilesSeenCount;
    internal int FoldersDeniedCount;
    public long FilesSeen => Interlocked.Read(ref FilesSeenCount);
    public int FoldersDenied => Volatile.Read(ref FoldersDeniedCount);

    public IReadOnlyCollection<Finding> Findings => _findings;

    public void Report(string phase, string? path = null) =>
        _progress?.Report(new ScanProgress(phase, path, Volatile.Read(ref _count), Interlocked.Read(ref _bytes)));

    public void CountKind(string kind, long bytes) => _byKind.AddOrUpdate(kind, bytes, (_, v) => v + bytes);
    public void CountTop(string top, long bytes) => _topFolders.AddOrUpdate(top, bytes, (_, v) => v + bytes);

    /// <summary>Marks a folder as handled, so the generic searches do not report it again.</summary>
    public void Claim(string path) => _claimed.TryAdd(PathUtil.Normalize(path), 0);
    public bool IsClaimed(string path) => _claimed.ContainsKey(PathUtil.Normalize(path));

    public bool IsExcluded(string path)
    {
        foreach (var x in Excluded)
            if (PathUtil.IsUnder(path, x)) return true;
        return false;
    }

    public int AgeDays(DateTimeOffset t) => t == DateTimeOffset.MinValue ? int.MaxValue : Math.Max(0, (int)(Now - t).TotalDays);

    /// <summary>The processes in <paramref name="names"/> that are running now, as owner-friendly names.</summary>
    public IReadOnlyList<string> Running(string owner, IEnumerable<string> names)
    {
        var list = new List<string>();
        foreach (var n in names.Concat(Owners.ProcessesFor(owner)).Distinct(StringComparer.OrdinalIgnoreCase))
            if (Processes.IsRunning(n)) { list.Add(owner); break; }
        return list;
    }

    public string OwnerOf(string path) => _owners.GetOrAdd(path, p => Owners.Of(p, Folders));

    public static string MakeId(string ruleId, string path) =>
        ruleId + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(PathUtil.Normalize(path).ToUpperInvariant())))[..12].ToLowerInvariant();

    /// <summary>
    /// Adds a Files finding for one or more paths. Applies policy (disabled rules, max tier), exclusions and the
    /// hidden list here, so no phase can forget them.
    /// </summary>
    public Finding? AddFiles(string ruleId, string category, IReadOnlyList<ItemPath> paths, string? owner = null, string? what = null,
        string? after = null, IEnumerable<string>? evidence = null, IEnumerable<string>? processes = null, string? tool = null,
        string? detail = null, long minBytes = 0, bool sizeIsEstimate = false, string? twin = null, ActionSpec? action = null, string? id = null)
    {
        if (paths.Count == 0) return null;
        var cat = Categories.Get(category);
        if (cat.Tier > Options.MaxTier || Options.Policy.IsDisabled(ruleId, category)) return null;
        if (paths.Any(p => IsExcluded(p.Path))) return null;
        long bytes = paths.Sum(p => p.Bytes);
        if (bytes < Math.Max(minBytes, 1)) return null;
        string first = paths[0].Path;
        string fid = id ?? MakeId(ruleId, first);
        if (Options.Hidden.Contains(fid)) return null;
        string own = owner ?? OwnerOf(first);
        var newest = paths.Max(p => p.LastWrite);
        var ev = new List<string>();
        if (evidence is not null) ev.AddRange(evidence.Where(s => !string.IsNullOrWhiteSpace(s)));
        bool inCloud = Folders.CloudRoots.Any(c => PathUtil.IsUnder(first, c, allowSame: false));
        var finding = new Finding
        {
            Id = fid,
            RuleId = ruleId,
            Category = category,
            Tier = cat.Tier,
            Kind = FindingKind.Files,
            Title = cat.Label,
            Owner = own,
            Detail = detail ?? (paths.Count == 1 ? first : $"{paths.Count:N0} items in {Path.GetDirectoryName(first)}"),
            Bytes = bytes,
            Files = paths.Sum(p => p.Files),
            SizeIsEstimate = sizeIsEstimate,
            LastWrite = newest == DateTimeOffset.MinValue ? null : newest,
            What = what ?? cat.What,
            After = after ?? cat.After,
            Evidence = ev,
            CloseFirst = Running(own, processes ?? []),
            Paths = paths,
            Action = action ?? ActionSpec.Remove(cat.Tier == Tier.Safe ? "Clean" : "Remove"),
            ToolCommand = tool,
            Score = ScoreOf(bytes, cat.Tier, newest),
            InCloudFolder = inCloud,
            Twin = twin,
        };
        _findings.Add(finding);
        Interlocked.Increment(ref _count);
        Interlocked.Add(ref _bytes, bytes);
        return finding;
    }

    /// <summary>Adds a System or Advice finding (or a Files finding built by an inspector).</summary>
    public void Add(Finding finding)
    {
        var cat = Categories.Get(finding.Category);
        if (cat.Tier > Options.MaxTier && finding.Kind != FindingKind.Advice) return;
        if (Options.Policy.IsDisabled(finding.RuleId, finding.Category) || Options.Hidden.Contains(finding.Id)) return;
        _findings.Add(finding);
        Interlocked.Increment(ref _count);
        Interlocked.Add(ref _bytes, finding.Bytes);
    }

    public double ScoreOf(long bytes, Tier tier, DateTimeOffset newest)
    {
        double weight = tier switch { Tier.Safe => 3, Tier.Restorable => 2, _ => 1 };
        double days = newest == DateTimeOffset.MinValue ? 365 : Math.Min(365, Math.Max(0, (Now - newest).TotalDays));
        return Math.Round(Math.Log2(Math.Max(bytes, 1)) * weight * (1 + days / 365), 3);
    }

    /// <summary>An ItemPath for a measured path.</summary>
    public static ItemPath Item(string path, Measure m, bool isDir, RemoveMode mode = RemoveMode.Whole, long length = 0) =>
        new(path, m.Bytes, m.Files, isDir, m.Newest, mode) { Length = length };

    /// <summary>Measures several paths in parallel, keeping the input order.</summary>
    public Measure[] MeasureAll(IReadOnlyList<string> paths)
    {
        var results = new Measure[paths.Count];
        Parallel.For(0, paths.Count, new ParallelOptions { MaxDegreeOfParallelism = Options.Workers, CancellationToken = Cancel },
            i => results[i] = Walker.MeasurePath(paths[i]));
        return results;
    }
}
