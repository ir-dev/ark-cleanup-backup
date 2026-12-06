namespace ArkCleanup.Model;

/// <summary>The three cards. The numbers are part of the contract (policy MaxTier, CLI --tier, reports).</summary>
public enum Tier
{
    /// <summary>Rebuilds on its own. One button cleans the whole card.</summary>
    Safe = 1,
    /// <summary>One command, one download or one click brings it back, or it is redundant.</summary>
    Restorable = 2,
    /// <summary>Large or personal; only the owner can judge. Never pre-selected.</summary>
    Review = 3,
}

/// <summary>What kind of thing a finding is, which decides the action the screen offers.</summary>
public enum FindingKind
{
    /// <summary>Files and folders ARK Cleanup can remove itself (guarded, see Actions/Remover).</summary>
    Files,
    /// <summary>A Windows-level clean-up that runs elevated (or is handed to Windows Settings).</summary>
    System,
    /// <summary>Something worth knowing or doing that ARK Cleanup does not do by itself.</summary>
    Advice,
}

/// <summary>How an item path is removed.</summary>
public enum RemoveMode
{
    /// <summary>The path itself goes (file or whole folder).</summary>
    Whole,
    /// <summary>Everything inside goes; the folder stays, because its app expects it to exist.</summary>
    Contents,
}

/// <summary>One path a finding covers, with what it looked like when it was measured.</summary>
public sealed record ItemPath(string Path, long Bytes, long Files, bool IsDirectory, DateTimeOffset LastWrite, RemoveMode Mode = RemoveMode.Whole)
{
    /// <summary>Length in bytes when the scan saw it (files only), used to notice a change before removal.</summary>
    public long Length { get; init; }
}

public enum ActionKind
{
    None,
    /// <summary>Guarded removal of <see cref="Finding.Paths"/>.</summary>
    Remove,
    EmptyRecycleBin,
    /// <summary>OneDrive: keep the file in the cloud only (Windows dehydrates it; reversible, nothing deleted).</summary>
    OnlineOnly,
    /// <summary>A task the elevated helper runs (<see cref="ActionSpec.Task"/>).</summary>
    SystemTask,
    /// <summary>Open a URI: an ms-settings: page, a store or launcher link.</summary>
    OpenUri,
    /// <summary>Start an app's own uninstaller.</summary>
    Uninstall,
    /// <summary>Copy a command for the person to run (tools with their own clean-up).</summary>
    CopyCommand,
}

/// <summary>What pressing the finding's button does.</summary>
public sealed record ActionSpec(ActionKind Kind, string Label)
{
    public string? Task { get; init; }
    public string? Uri { get; init; }
    public string? Command { get; init; }
    /// <summary>Where the Store edition (which cannot elevate) sends the person instead.</summary>
    public string? FallbackUri { get; init; }
    public string? FallbackLabel { get; init; }

    public static readonly ActionSpec Nothing = new(ActionKind.None, "");
    public static ActionSpec Remove(string label = "Remove") => new(ActionKind.Remove, label);
}

/// <summary>
/// One recommendation: what it is, whose it is, how big, why it can go (as facts), what happens
/// after, and what the button does. Every field the screen shows comes from here, so the CLI,
/// the report and the screen can never disagree.
/// </summary>
public sealed record Finding
{
    public required string Id { get; init; }
    public required string RuleId { get; init; }
    public required string Category { get; init; }
    public required Tier Tier { get; init; }
    public FindingKind Kind { get; init; } = FindingKind.Files;
    /// <summary>Plain label, e.g. "Saved website files".</summary>
    public required string Title { get; init; }
    /// <summary>Who it belongs to, e.g. "Google Chrome" or "Project: billing-api".</summary>
    public required string Owner { get; init; }
    /// <summary>Usually the path; for system items a short technical description.</summary>
    public required string Detail { get; init; }
    public long Bytes { get; init; }
    public long Files { get; init; }
    /// <summary>True when the size is a lower bound (folders ARK Cleanup could not fully read).</summary>
    public bool SizeIsEstimate { get; init; }
    public DateTimeOffset? LastWrite { get; init; }
    public DateTimeOffset? LastUsed { get; init; }
    /// <summary>What it is, in plain words.</summary>
    public required string What { get; init; }
    /// <summary>What happens after it goes.</summary>
    public required string After { get; init; }
    /// <summary>Facts behind the recommendation ("Not changed since 3 March 2025", "Same bytes as …").</summary>
    public IReadOnlyList<string> Evidence { get; init; } = [];
    /// <summary>Apps that hold these files while running ("Google Chrome is open").</summary>
    public IReadOnlyList<string> CloseFirst { get; init; } = [];
    public bool NeedsAdmin { get; init; }
    public IReadOnlyList<ItemPath> Paths { get; init; } = [];
    public ActionSpec Action { get; init; } = ActionSpec.Nothing;
    /// <summary>A tool's own clean-up command, shown as an alternative ("npm cache clean --force").</summary>
    public string? ToolCommand { get; init; }
    /// <summary>Deterministic priority: log2(size) x tier weight x staleness.</summary>
    public double Score { get; init; }
    /// <summary>True when removal deletes from a cloud-synced folder (OneDrive), i.e. from every device.</summary>
    public bool InCloudFolder { get; init; }
    /// <summary>For a duplicate: the copy that stays. Removal re-checks it is still there first.</summary>
    public string? Twin { get; init; }
}
