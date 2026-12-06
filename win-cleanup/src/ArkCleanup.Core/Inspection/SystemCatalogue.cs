using ArkCleanup.Catalogue;
using ArkCleanup.Elevation;
using ArkCleanup.Model;
using ArkCleanup.Scanning;

namespace ArkCleanup.Inspection;

/// <summary>A Windows-level clean-up: which task runs it, and where the Store edition sends people instead.</summary>
public sealed record SystemTaskInfo(string Task, string Category, string Button, string FallbackUri, string FallbackLabel, string Technical)
{
    public string? Command { get; init; }
}

/// <summary>
/// The Windows-level clean-ups, one line each. The real inspector (ArkCleanup.Windows) and the sample both
/// build their System-tab findings from here, so wording and actions never differ between them.
/// </summary>
public static class SystemCatalogue
{
    private const string Storage = "ms-settings:storagesense";
    private const string StorageLabel = "Open Windows' Storage settings";

    public static readonly IReadOnlyList<SystemTaskInfo> Tasks =
    [
        new(SystemTaskIds.SystemTemp, "system-temp", "Clean", Storage, StorageLabel, @"C:\Windows\Temp, items older than the temp-file age"),
        new(SystemTaskIds.WindowsUpdate, "windows-update", "Clean", Storage, StorageLabel, @"C:\Windows\SoftwareDistribution\Download (Windows Update paused while it runs)"),
        new(SystemTaskIds.DeliveryOptimization, "delivery-optimization", "Clean", Storage, StorageLabel, "Delete-DeliveryOptimizationCache"),
        new(SystemTaskIds.ComponentCleanup, "component-store", "Clean up", Storage, StorageLabel, "DISM /Online /Cleanup-Image /StartComponentCleanup"),
        new(SystemTaskIds.PreviousWindows, "previous-windows", "Remove", Storage, StorageLabel, @"C:\Windows.old, through Windows' own Disk Cleanup handler"),
        new(SystemTaskIds.UpgradeLeftovers, "upgrade-leftovers", "Remove", Storage, StorageLabel, @"$Windows.~BT, $Windows.~WS, ESD files and setup logs, through Disk Cleanup handlers"),
        new(SystemTaskIds.MemoryDumps, "memory-dumps", "Remove", Storage, StorageLabel, @"C:\Windows\MEMORY.DMP, Minidump, LiveKernelReports"),
        new(SystemTaskIds.ErrorReports, "error-reports", "Clean", Storage, StorageLabel, @"C:\ProgramData\Microsoft\Windows\WER"),
        new(SystemTaskIds.SystemLogs, "system-logs", "Clean", "run:cleanmgr.exe", "Open Disk Cleanup", @"C:\Windows\Logs (CBS, DISM, WindowsUpdate), files older than 30 days"),
        new(SystemTaskIds.RestorePoints, "restore-points", "Keep only the newest", "run:SystemPropertiesProtection.exe", "Open System Protection", "Win32_ShadowCopy on the system drive, all but the newest"),
        new(SystemTaskIds.HibernationReduce, "hibernation", "Shrink it", "", "", "powercfg /hibernate /type reduced") { Command = "powercfg /hibernate /type reduced" },
        new(SystemTaskIds.DriverPackages, "driver-packages", "Remove older copies", "run:cleanmgr.exe", "Open Disk Cleanup", "pnputil /delete-driver (never forced, never a driver in use)"),
        new(SystemTaskIds.UserProfiles, "user-profiles", "Remove profiles", "run:SystemPropertiesAdvanced.exe", "Open Advanced system settings", "Win32_UserProfile, not loaded, not special, unused for the policy's number of days"),
        new(SystemTaskIds.CompactOs, "os-compression", "Compress Windows", "", "", "compact /compactos:always") { Command = "compact /compactos:always" },
    ];

    public static SystemTaskInfo Get(string task) => Tasks.First(t => t.Task == task);

    /// <summary>A System-tab finding. Size −1 means "measured after analysis (needs administrator)".</summary>
    public static Finding Create(ScanContext ctx, string task, long bytes, bool estimate, IEnumerable<string> evidence, bool canElevate,
        string? what = null, string? after = null, string? detail = null)
    {
        var info = Get(task);
        var cat = Categories.Get(info.Category);
        var action = canElevate
            ? new ActionSpec(ActionKind.SystemTask, info.Button) { Task = task, FallbackUri = info.FallbackUri.Length > 0 ? info.FallbackUri : null, FallbackLabel = info.FallbackLabel.Length > 0 ? info.FallbackLabel : null }
            : info.FallbackUri.Length > 0
                ? new ActionSpec(ActionKind.OpenUri, info.FallbackLabel) { Uri = info.FallbackUri }
                : new ActionSpec(ActionKind.CopyCommand, "Copy the command") { Command = info.Command };
        return new Finding
        {
            Id = "system:" + task,
            RuleId = "system." + task,
            Category = info.Category,
            Tier = cat.Tier,
            Kind = FindingKind.System,
            Title = cat.Label,
            Owner = "Windows",
            Detail = detail ?? info.Technical,
            Bytes = Math.Max(0, bytes),
            SizeIsEstimate = estimate || bytes < 0,
            What = what ?? cat.What,
            After = after ?? cat.After,
            Evidence = evidence.Where(e => !string.IsNullOrWhiteSpace(e)).ToList(),
            NeedsAdmin = true,
            Action = action,
            ToolCommand = info.Command,
            Score = ctx.ScoreOf(Math.Max(1, bytes), cat.Tier, DateTimeOffset.MinValue),
        };
    }

    /// <summary>An Insights (advice) finding.</summary>
    public static Finding Advice(ScanContext ctx, string id, string title, string owner, string what, string after, long bytes, IEnumerable<string> evidence,
        ActionSpec? action = null, string? detail = null, string category = "insight", string? tool = null, IReadOnlyList<ItemPath>? paths = null) => new()
    {
        Id = "advice:" + id,
        RuleId = "advice." + id,
        Category = category,
        Tier = Categories.Get(category).Tier,
        Kind = FindingKind.Advice,
        Title = title,
        Owner = owner,
        Detail = detail ?? "",
        Bytes = Math.Max(0, bytes),
        What = what,
        After = after,
        Evidence = evidence.Where(e => !string.IsNullOrWhiteSpace(e)).ToList(),
        Action = action ?? ActionSpec.Nothing,
        ToolCommand = tool,
        Paths = paths ?? [],
        Score = ctx.ScoreOf(Math.Max(1, bytes), Tier.Review, DateTimeOffset.MinValue),
    };

    /// <summary>The things ARK Cleanup deliberately leaves alone, and why. Shown on Insights so nobody wonders.</summary>
    public static readonly IReadOnlyList<(string Title, string Why)> LeftAlone =
    [
        ("The registry", "\u201cRegistry cleaners\u201d free no meaningful space and can break apps. Microsoft does not support them, and neither does ARK Cleanup."),
        (@"C:\Windows\WinSxS by hand", "Deleting from the component store by hand breaks Windows Update. ARK Cleanup uses Windows' own clean-up (DISM) instead."),
        (@"C:\Windows\Installer", "Windows needs these files to repair, update and uninstall apps. Removing them by hand leaves apps you cannot uninstall."),
        ("Package Cache folders", "Installers keep these to repair and uninstall what they installed."),
        ("Prefetch", "Windows uses it to start apps faster. Emptying it makes the next starts slower and frees almost nothing."),
        ("The page file and swap file", "Windows manages their size. Turning them off can make apps crash when memory runs short."),
        ("Office's upload cache", "It can hold changes not yet uploaded to OneDrive or SharePoint."),
        ("Mailboxes (.ost, .pst)", "Your email. Shrink Outlook's offline copy in Outlook instead (see Insights)."),
        ("Passwords, keys and certificates", "Credential stores, SSH and cloud keys are never looked at for removal."),
        ("Browser history, cookies and passwords", "Only the browsers' cache folders are cleaned. You stay signed in everywhere."),
    ];
}
