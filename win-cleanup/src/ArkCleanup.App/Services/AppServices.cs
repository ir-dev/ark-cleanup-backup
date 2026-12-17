using ArkCleanup.Audit;
using ArkCleanup.Elevation;
using ArkCleanup.Inspection;
using ArkCleanup.Moving;
using ArkCleanup.Platform;
using ArkCleanup.Policy;
using ArkCleanup.Sample;
using ArkCleanup.Scanning;
using ArkCleanup.Settings;
using ArkCleanup.Windows;

namespace ArkCleanup.App.Services;

/// <summary>
/// Everything the screens use, chosen once: this Windows PC, or the sample PC (Store reviewers, first look,
/// tests, and any non-Windows machine). The screens never ask which one they have.
/// </summary>
public sealed class AppServices
{
    public required KnownFolders Folders { get; init; }
    public required IFileFacts Facts { get; init; }
    public required IShell Shell { get; init; }
    public required ArkCleanupPolicy Policy { get; init; }
    public required EditionInfo Edition { get; init; }
    public required AuditLog Audit { get; init; }
    public required ISystemInspector Inspector { get; init; }
    public required IStartupApps Startup { get; init; }
    public required SettingsStore Settings { get; init; }
    public required Func<IProcessProbe> Processes { get; init; }
    /// <summary>Opens (once per session) the elevated helper; null when the person declines the prompt.</summary>
    public required Func<CancellationToken, Task<IElevated?>> Elevate { get; init; }
    public Func<string, string?>? WhoHolds { get; init; }
    public TimeProvider Time { get; init; } = TimeProvider.System;
    public bool IsSample => Edition.Kind == EditionKind.Sample;
    /// <summary>How a path is shown. The sample shows its pretend C: drive as C:\ rather than the temp folder it lives in.</summary>
    public Func<string, string> Display { get; init; } = p => p;
    public string? DataDir { get; init; }
    /// <summary>"Move to a drive": finding and connecting drives (this PC's, or the sample's pretend ones).</summary>
    public required DriveService Drives { get; init; }
    /// <summary>Remembered drives, move journals and the Moved list, in the data folder.</summary>
    public required MoveStore Moves { get; init; }
    /// <summary>
    /// The per-user scheduled task that wakes Back up by itself (Windows' installed and portable editions,
    /// <see cref="BackupScheduler.KeepsTask"/>); none on the sample PC and in tests.
    /// </summary>
    public IBackupSchedule BackupSchedule { get; init; } = NoBackupSchedule.Instance;
    /// <summary>The app's own executable, which the scheduled task starts with <see cref="BackupTask.Switch"/>.</summary>
    public string Exe { get; init; } = "";

    /// <summary>"Move to a drive" is offered: policy allows it and the PC is not report-only.</summary>
    public bool CanMove => Policy.AllowMoveToDrive && !Policy.ReportOnly;

    public bool CanElevate => Edition.CanElevate && Policy.AllowSystemCleanup && !Policy.ReportOnly;

    public static AppServices Create(bool sample)
    {
        if (!sample && OperatingSystem.IsWindows()) return ForWindows();
        return Sample(Path.Combine(Path.GetTempPath(), "ARK-Cleanup-sample"));
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static AppServices ForWindows()
    {
        var w = WindowsPlatform.Create();
        ElevationSession? session = null;
        var gate = new SemaphoreSlim(1, 1);
        return new AppServices
        {
            Folders = w.Folders, Facts = w.Facts, Shell = w.Shell, Policy = w.Policy, Edition = w.Edition, Audit = w.Audit,
            Inspector = w.Inspector, Startup = w.Startup, Settings = new SettingsStore(Path.Combine(w.DataDir, "settings.json")),
            Processes = () => new SystemProcessProbe(), WhoHolds = LockInspector.WhoHolds, DataDir = w.DataDir,
            Drives = new WindowsDriveService(w.Policy, w.Shell), Moves = new MoveStore(w.DataDir),
            BackupSchedule = new WindowsBackupSchedule(w.Edition, Environment.ProcessPath), Exe = Environment.ProcessPath ?? "",
            Elevate = async cancel =>
            {
                await gate.WaitAsync(cancel).ConfigureAwait(false);
                try
                {
                    session ??= await ElevationLauncher.StartAsync(Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "ArkCleanup.exe"), cancel).ConfigureAwait(false);
                    return session is null ? null : new SessionElevated(session, () => session = null);
                }
                finally { gate.Release(); }
            },
        };
    }

    /// <summary>The pretend PC. <paramref name="policy"/> and <paramref name="canElevate"/> let tests show managed and Store behaviour.</summary>
    private static Func<string, string> SampleDisplay(string drive) => text =>
        text.Contains(drive, StringComparison.Ordinal)
            ? text.Replace(drive, "C:", StringComparison.Ordinal).Replace('/', '\\')
            : text;

    /// <remarks>
    /// <paramref name="drives"/>: a screen test's own drives (an FTP server to choose a folder on) in place of the sample's.
    /// <paramref name="edition"/> and <paramref name="schedule"/>: a screen test of another edition's backup (the Store
    /// edition, which keeps no task) and a pretend Task Scheduler, never the real one.
    /// </remarks>
    public static AppServices Sample(string baseDir, ArkCleanupPolicy? policy = null, bool canElevate = true, TimeProvider? time = null, DriveService? drives = null,
        EditionKind edition = EditionKind.Sample, IBackupSchedule? schedule = null)
    {
        var s = SampleMachine.Build(baseDir, time, canElevate);
        string data = Path.Combine(baseDir, "ARK-Cleanup-data");
        return new AppServices
        {
            Folders = s.Folders, Facts = s.Facts, Shell = s.Shell, Policy = policy ?? ArkCleanupPolicy.None,
            Edition = new EditionInfo(edition, canElevate, false), Audit = new AuditLog(Path.Combine(data, "audit"), edition: "Sample PC", time: time),
            BackupSchedule = schedule ?? NoBackupSchedule.Instance, Exe = Path.Combine(baseDir, "ArkCleanup.exe"),
            Inspector = s.Inspector, Startup = new SampleStartupApps(), Settings = new SettingsStore(Path.Combine(data, "settings.json")),
            Processes = () => NoProcesses.Instance, DataDir = data, Time = time ?? TimeProvider.System,
            Drives = drives ?? new SampleDriveService(baseDir, policy ?? ArkCleanupPolicy.None), Moves = new MoveStore(data),
            Display = SampleDisplay(Path.Combine(baseDir, "C")),
            Elevate = _ => Task.FromResult<IElevated?>(new RunnerElevated(s.Tasks)),
        };
    }
}

/// <summary>A way to run Windows-level tasks: the elevated helper on Windows, the pretend runner in the sample.</summary>
public interface IElevated
{
    Task<TaskResult> RunAsync(string task, IProgress<string> progress, CancellationToken cancel);
}

internal sealed class SessionElevated(ElevationSession session, Action onBroken) : IElevated
{
    public async Task<TaskResult> RunAsync(string task, IProgress<string> progress, CancellationToken cancel)
    {
        try { return await session.RunAsync(task, null, progress, cancel).ConfigureAwait(false); }
        catch (IOException) { onBroken(); throw; }
    }
}

internal sealed class RunnerElevated(ISystemTaskRunner runner) : IElevated
{
    public Task<TaskResult> RunAsync(string task, IProgress<string> progress, CancellationToken cancel) =>
        runner.RunAsync(task, new Dictionary<string, string>(), progress, cancel);
}
