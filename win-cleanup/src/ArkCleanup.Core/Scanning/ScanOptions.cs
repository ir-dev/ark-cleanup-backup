using ArkCleanup.Model;
using ArkCleanup.Policy;

namespace ArkCleanup.Scanning;

/// <summary>Thresholds and scope of one scan. Defaults match the macOS and Android apps where they overlap.</summary>
public sealed record ScanOptions
{
    public int TempMinAgeDays { get; init; } = 2;
    public long LargeFileBytes { get; init; } = 500L << 20;
    public int StaleDays { get; init; } = 180;
    public int InstallerMinAgeDays { get; init; } = 14;
    public int ArchiveMinAgeDays { get; init; } = 30;
    public int DiskImageMinAgeDays { get; init; } = 14;
    public int ScreenshotDays { get; init; } = 90;
    public long DuplicateMinBytes { get; init; } = 5L << 20;
    public long DuplicateMaxBytes { get; init; } = 4L << 30;
    public int AppDataIdleDays { get; init; } = 365;
    public long AppDataLargeBytes { get; init; } = 1L << 30;
    public long OnlineOnlyMinBytes { get; init; } = 50L << 20;
    public int OnlineOnlyIdleDays { get; init; } = 60;
    public int UnusedAppDays { get; init; } = 180;
    public int ActiveProjectDays { get; init; } = 7;
    public int HomeMaxDepth { get; init; } = 14;
    /// <summary>More folders to walk like the user folder (other drives, a projects folder).</summary>
    public IReadOnlyList<string> ExtraRoots { get; init; } = [];
    /// <summary>Folders never looked in (settings + policy).</summary>
    public IReadOnlyList<string> Excluded { get; init; } = [];
    /// <summary>Finding ids the person hid with "Hide this".</summary>
    public IReadOnlySet<string> Hidden { get; init; } = new HashSet<string>();
    public Tier MaxTier { get; init; } = Tier.Review;
    public bool IncludeSystem { get; init; } = true;
    public bool IncludeDuplicates { get; init; } = true;
    public int Workers { get; init; } = Math.Clamp(Environment.ProcessorCount, 2, 12);
    public ArkCleanupPolicy Policy { get; init; } = ArkCleanupPolicy.None;

    /// <summary>Policy over settings over defaults.</summary>
    public ScanOptions WithPolicy(ArkCleanupPolicy policy) => this with
    {
        Policy = policy,
        TempMinAgeDays = policy.TempMinAgeDays ?? TempMinAgeDays,
        LargeFileBytes = policy.LargeFileMB is int mb ? (long)mb << 20 : LargeFileBytes,
        StaleDays = policy.StaleDays ?? StaleDays,
        MaxTier = (Tier)Math.Min((int)MaxTier, (int)policy.MaxTier),
        Excluded = [.. Excluded, .. policy.ExcludedPaths],
    };
}

public sealed record ScanProgress(string Phase, string? Path, int Findings, long Bytes);
