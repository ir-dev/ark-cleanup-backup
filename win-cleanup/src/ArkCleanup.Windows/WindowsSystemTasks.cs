using System.Globalization;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using ArkCleanup.Actions;
using ArkCleanup.Elevation;
using ArkCleanup.Inspection;
using ArkCleanup.Platform;
using ArkCleanup.Policy;
using ArkCleanup.Scanning;

namespace ArkCleanup.Windows;

/// <summary>
/// The Windows-level clean-ups, run in the elevated helper (or by `ark-cleanup-cli system run` as an administrator).
/// Rules every task follows:
///  * it finds its targets itself; nothing but a task id (and a validated number) comes from the caller;
///  * it uses Windows' own mechanism where one exists (DISM, Disk Cleanup handlers, powercfg, pnputil, vssadmin);
///  * deletions go through SafeDelete (never through a link, files in use skipped);
///  * tools are started by absolute path in System32, never through PATH;
///  * "freed" is the change in free space Windows reports, so it is never overstated.
/// </summary>
public sealed partial class WindowsSystemTasks(KnownFolders folders, IFileFacts facts, ArkCleanupPolicy policy) : ISystemTaskRunner
{
    private const int SageSet = 7419;

    public async Task<TaskResult> RunAsync(string task, IReadOnlyDictionary<string, string> args, IProgress<string> progress, CancellationToken cancel)
    {
        if (!WindowsEdition.IsAdministrator()) return TaskResult.Fail("This needs administrator rights.");
        long before = Free();
        TaskResult result = task switch
        {
            SystemTaskIds.Analyze => await AnalyzeAsync(progress, cancel).ConfigureAwait(false),
            SystemTaskIds.SystemTemp => DeleteAged(Path.Combine(folders.Windows, "Temp"), Days(args, "minAgeDays", policy.TempMinAgeDays ?? 2), progress, cancel),
            SystemTaskIds.WindowsUpdate => await WindowsUpdateAsync(progress, cancel).ConfigureAwait(false),
            SystemTaskIds.DeliveryOptimization => await PowerShellTaskAsync("Delete-DeliveryOptimizationCache -Force", "Update sharing cache cleared.", progress, cancel).ConfigureAwait(false),
            SystemTaskIds.ComponentCleanup => await DismAsync(false, progress, cancel).ConfigureAwait(false),
            SystemTaskIds.ComponentResetBase => await DismAsync(true, progress, cancel).ConfigureAwait(false),
            SystemTaskIds.PreviousWindows => await DiskCleanupAsync(["Previous Installations"], progress, cancel).ConfigureAwait(false),
            SystemTaskIds.UpgradeLeftovers => await DiskCleanupAsync(["Temporary Setup Files", "Windows ESD installation files", "Windows Upgrade Log Files", "Setup Log Files"], progress, cancel).ConfigureAwait(false),
            SystemTaskIds.MemoryDumps => DeletePaths([Path.Combine(folders.Windows, "MEMORY.DMP")], [Path.Combine(folders.Windows, "Minidump"), Path.Combine(folders.Windows, "LiveKernelReports")], progress, cancel),
            SystemTaskIds.ErrorReports => DeletePaths([], WerFolders(), progress, cancel),
            SystemTaskIds.SystemLogs => DeleteOldLogs(progress, cancel),
            SystemTaskIds.RestorePoints => await RestorePointsAsync(progress, cancel).ConfigureAwait(false),
            SystemTaskIds.HibernationReduce => await ToolAsync(ProcessRunner.System32("powercfg.exe"), ["/hibernate", "/type", "reduced"], "Hibernation file reduced; Fast Startup keeps working.", progress, cancel).ConfigureAwait(false),
            SystemTaskIds.HibernationOff => await ToolAsync(ProcessRunner.System32("powercfg.exe"), ["/hibernate", "off"], "Hibernation turned off.", progress, cancel).ConfigureAwait(false),
            SystemTaskIds.DriverPackages => await DriversAsync(progress, cancel).ConfigureAwait(false),
            SystemTaskIds.UserProfiles => await ProfilesAsync(progress, cancel).ConfigureAwait(false),
            SystemTaskIds.CompactOs => await ToolAsync(ProcessRunner.System32("compact.exe"), ["/compactos:always"], "Windows files are now stored compressed.", progress, cancel, TimeSpan.FromHours(2)).ConfigureAwait(false),
            _ => TaskResult.Fail("Unknown task."),
        };
        if (task == SystemTaskIds.Analyze || !result.Ok) return result;
        long freed = Math.Max(0, Free() - before);
        return result with { BytesFreed = freed };
    }

    private long Free()
    {
        try { return new DriveInfo(folders.SystemDrive).AvailableFreeSpace; } catch (Exception) { return 0; }
    }

    private static int Days(IReadOnlyDictionary<string, string> args, string key, int fallback) =>
        args.TryGetValue(key, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) ? Math.Clamp(d, 1, 365) : fallback;

    private string[] WerFolders() =>
    [
        KnownFolders.Join(folders.ProgramData, @"Microsoft\Windows\WER\ReportArchive"),
        KnownFolders.Join(folders.ProgramData, @"Microsoft\Windows\WER\ReportQueue"),
        KnownFolders.Join(folders.ProgramData, @"Microsoft\Windows\WER\Temp"),
    ];

    // ------------------------------------------------------------------ measuring (Analyze)

    private async Task<TaskResult> AnalyzeAsync(IProgress<string> progress, CancellationToken cancel)
    {
        var m = new Dictionary<string, long>();
        var walker = new Walker(facts, cancel);
        var now = DateTimeOffset.UtcNow;
        progress.Report("Windows temporary files…");
        m[SystemTaskIds.SystemTemp] = walker.List(Path.Combine(folders.Windows, "Temp"))
            .Select(e => (e, walker.MeasurePath(e.Path))).Where(x => (now - Newest(x.e, x.Item2)).TotalDays >= (policy.TempMinAgeDays ?? 2)).Sum(x => x.Item2.Bytes);
        progress.Report("Update sharing cache…");
        m[SystemTaskIds.DeliveryOptimization] = walker.MeasurePath(KnownFolders.Join(folders.Windows, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache")).Bytes;
        progress.Report("Logs…");
        m[SystemTaskIds.SystemLogs] = OldLogs().Sum(f => facts.AllocatedSize(f.FullName, f.Length, f.Attributes));
        progress.Report("Restore points…");
        m[SystemTaskIds.RestorePoints] = await RestorePointBytesAsync(cancel).ConfigureAwait(false);
        progress.Report("Driver packages…");
        var drivers = await SupersededDriversAsync(cancel).ConfigureAwait(false);
        m[SystemTaskIds.DriverPackages] = drivers.Sum(d => walker.MeasurePath(d.Old.StoreFolder).Bytes);
        if (policy.AllowProfileCleanup)
        {
            progress.Report("User profiles…");
            m[SystemTaskIds.UserProfiles] = ProfileCandidates().Sum(p => walker.MeasurePath(p.Path).Bytes);
        }
        progress.Report("Windows component store (this takes a minute)…");
        var dism = await ProcessRunner.RunAsync(ProcessRunner.System32("dism.exe"), ["/English", "/Online", "/Cleanup-Image", "/AnalyzeComponentStore"], TimeSpan.FromMinutes(10), cancel).ConfigureAwait(false);
        var cs = Parsers.DismAnalyze(dism.Output);
        m[SystemTaskIds.ComponentCleanup] = cs is null ? -1 : cs.CleanupRecommended ? cs.ReclaimableBytes : 0;
        return new TaskResult { Ok = true, Summary = "Analysed.", Measurements = m, Details = cs is null ? [] : [$"Component store: {cs.ReclaimablePackages} reclaimable packages, clean-up recommended: {(cs.CleanupRecommended ? "yes" : "no")}."] };
    }

    private static DateTimeOffset Newest(Entry e, Measure m) => m.Newest > e.Touched ? m.Newest : e.Touched;

    // ------------------------------------------------------------------ deleting files

    private TaskResult DeleteAged(string dir, int minAgeDays, IProgress<string> progress, CancellationToken cancel)
    {
        progress.Report($"Removing items older than {minAgeDays} days from {dir}…");
        var walker = new Walker(facts, cancel);
        var del = new SafeDelete(facts, cancel);
        var total = DeleteOutcome.None;
        var now = DateTimeOffset.UtcNow;
        foreach (var e in walker.List(dir))
        {
            if (walker.IsLink(e)) continue;
            var m = walker.MeasurePath(e.Path);
            if ((now - Newest(e, m)).TotalDays < minAgeDays) continue;
            total = total.Plus(del.Whole(e.Path));
        }
        return Summary(total, $"Windows temporary files removed");
    }

    private TaskResult DeletePaths(string[] files, string[] contentsOf, IProgress<string> progress, CancellationToken cancel)
    {
        var del = new SafeDelete(facts, cancel);
        var total = DeleteOutcome.None;
        foreach (var f in files.Where(File.Exists)) { progress.Report(f); total = total.Plus(del.Whole(f)); }
        foreach (var d in contentsOf.Where(Directory.Exists)) { progress.Report(d); total = total.Plus(del.Contents(d)); }
        return Summary(total, "Removed");
    }

    private IEnumerable<FileInfo> OldLogs()
    {
        var cutoff = DateTime.UtcNow.AddDays(-30);
        var dirs = new (string Dir, string[] Patterns)[]
        {
            (Path.Combine(folders.Windows, @"Logs\CBS"), ["*.log", "*.cab"]),
            (Path.Combine(folders.Windows, @"Logs\DISM"), ["*.log"]),
            (Path.Combine(folders.Windows, @"Logs\WindowsUpdate"), ["*.etl"]),
            (Path.Combine(folders.Windows, @"Logs\MoSetup"), ["*.log"]),
        };
        foreach (var (dir, patterns) in dirs)
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var p in patterns)
                foreach (var f in new DirectoryInfo(dir).EnumerateFiles(p))
                    if (f.LastWriteTimeUtc < cutoff && !f.Name.Equals("CBS.log", StringComparison.OrdinalIgnoreCase) && (f.Attributes & FileAttributes.ReparsePoint) == 0) yield return f;
        }
    }

    private TaskResult DeleteOldLogs(IProgress<string> progress, CancellationToken cancel)
    {
        progress.Report("Removing Windows logs older than 30 days…");
        var del = new SafeDelete(facts, cancel);
        var total = DeleteOutcome.None;
        foreach (var f in OldLogs().ToList()) total = total.Plus(del.Whole(f.FullName));
        return Summary(total, "Old logs removed");
    }

    private static TaskResult Summary(DeleteOutcome o, string what) => new()
    {
        Ok = true,
        Summary = o.FilesSkipped > 0 ? $"{what}; {o.FilesSkipped:N0} files were in use and stay." : $"{what}.",
        Details = o.FirstSkipped is null ? [] : [$"In use: {o.FirstSkipped}"],
    };

    // ------------------------------------------------------------------ Windows Update cache

    private async Task<TaskResult> WindowsUpdateAsync(IProgress<string> progress, CancellationToken cancel)
    {
        using var reboot = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
        if (reboot is not null) return TaskResult.Fail("Windows is waiting to restart to finish installing updates. Restart first, then try again.");
        using var installer = new ServiceController("TrustedInstaller");
        if (installer.Status == ServiceControllerStatus.Running) return TaskResult.Fail("Windows is installing updates right now. Try again when it has finished.");
        using var wu = new ServiceController("wuauserv");
        bool wasRunning = wu.Status != ServiceControllerStatus.Stopped;
        try
        {
            if (wasRunning)
            {
                progress.Report("Pausing Windows Update…");
                wu.Stop();
                await Task.Run(() => wu.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(60)), cancel).ConfigureAwait(false);
            }
            progress.Report("Removing downloaded update files…");
            var o = new SafeDelete(facts, cancel).Contents(Path.Combine(folders.Windows, @"SoftwareDistribution\Download"));
            return Summary(o, "Windows Update leftovers removed");
        }
        finally
        {
            if (wasRunning)
            {
                progress.Report("Starting Windows Update again…");
                try { wu.Refresh(); if (wu.Status == ServiceControllerStatus.Stopped) wu.Start(); } catch (Exception) { }
            }
        }
    }

    // ------------------------------------------------------------------ tools

    [GeneratedRegex(@"(\d+(?:\.\d+)?)%")]
    private static partial Regex Percent();

    private static async Task<TaskResult> DismAsync(bool resetBase, IProgress<string> progress, CancellationToken cancel)
    {
        var args = new List<string> { "/English", "/Online", "/Cleanup-Image", "/StartComponentCleanup" };
        if (resetBase) args.Add("/ResetBase");
        progress.Report("Windows is cleaning up its component store. This can take a while…");
        string last = "";
        var r = await ProcessRunner.RunAsync(ProcessRunner.System32("dism.exe"), args, TimeSpan.FromHours(2), cancel, line =>
        {
            var m = Percent().Match(line);
            if (m.Success && m.Value != last) { last = m.Value; progress.Report($"Component clean-up {m.Value}"); }
        }).ConfigureAwait(false);
        return r.ExitCode == 0 ? new TaskResult { Ok = true, Summary = "Superseded Windows components removed." }
            : TaskResult.Fail($"DISM ended with code {r.ExitCode}. {LastLine(r.Output)}");
    }

    private static async Task<TaskResult> ToolAsync(string exe, string[] args, string done, IProgress<string> progress, CancellationToken cancel, TimeSpan? timeout = null)
    {
        progress.Report($"Running {Path.GetFileName(exe)}…");
        var r = await ProcessRunner.RunAsync(exe, args, timeout ?? TimeSpan.FromMinutes(5), cancel).ConfigureAwait(false);
        return r.ExitCode == 0 ? new TaskResult { Ok = true, Summary = done } : TaskResult.Fail($"{Path.GetFileName(exe)} ended with code {r.ExitCode}. {LastLine(r.Error + r.Output)}");
    }

    private static async Task<TaskResult> PowerShellTaskAsync(string command, string done, IProgress<string> progress, CancellationToken cancel)
    {
        progress.Report("Working…");
        var r = await ProcessRunner.RunAsync(ProcessRunner.PowerShell, ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", command], TimeSpan.FromMinutes(10), cancel).ConfigureAwait(false);
        return r.ExitCode == 0 ? new TaskResult { Ok = true, Summary = done } : TaskResult.Fail(LastLine(r.Error + r.Output));
    }

    private static string LastLine(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";

    /// <summary>
    /// Runs Windows' own Disk Cleanup handlers (they know how to take ownership of Windows.old and friends):
    /// mark the chosen handlers with StateFlags7419, run `cleanmgr /sagerun:7419`, then remove every mark again.
    /// </summary>
    private static async Task<TaskResult> DiskCleanupAsync(string[] handlers, IProgress<string> progress, CancellationToken cancel)
    {
        const string root = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches";
        string flag = $"StateFlags{SageSet:0000}";
        using var caches = Registry.LocalMachine.OpenSubKey(root, writable: true);
        if (caches is null) return TaskResult.Fail("Disk Cleanup is not available on this PC.");
        var available = caches.GetSubKeyNames();
        var chosen = handlers.Where(h => available.Contains(h, StringComparer.OrdinalIgnoreCase)).ToList();
        if (chosen.Count == 0) return new TaskResult { Ok = true, Summary = "Nothing to clean: Windows has no such files." };
        try
        {
            foreach (var h in available)
            {
                using var k = caches.OpenSubKey(h, writable: true);
                if (k is null) continue;
                if (chosen.Contains(h, StringComparer.OrdinalIgnoreCase)) k.SetValue(flag, 2, RegistryValueKind.DWord);
                else if (k.GetValue(flag) is not null) k.DeleteValue(flag, false);
            }
            progress.Report("Windows Disk Cleanup is removing the files…");
            var r = await ProcessRunner.RunAsync(ProcessRunner.System32("cleanmgr.exe"), [$"/sagerun:{SageSet}"], TimeSpan.FromHours(1), cancel).ConfigureAwait(false);
            return r.TimedOut ? TaskResult.Fail("Disk Cleanup did not finish within an hour.") : new TaskResult { Ok = true, Summary = "Disk Cleanup finished." };
        }
        finally
        {
            foreach (var h in available)
            {
                try { using var k = caches.OpenSubKey(h, writable: true); k?.DeleteValue(flag, false); } catch (Exception) { }
            }
        }
    }

    // ------------------------------------------------------------------ restore points

    private async Task<List<Parsers.ShadowCopy>> SystemShadowsAsync(CancellationToken cancel)
    {
        string json = await ProcessRunner.PowerShellAsync("ConvertTo-Json -Compress -InputObject @(Get-CimInstance Win32_ShadowCopy | Select-Object ID, InstallDate, VolumeName)", TimeSpan.FromMinutes(2), cancel).ConfigureAwait(false);
        string? vol = Native.VolumeGuidPath(folders.SystemDrive);
        return Parsers.ShadowCopies(json).Where(s => vol is null || string.Equals(s.Volume.TrimEnd('\\'), vol.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private async Task<long> RestorePointBytesAsync(CancellationToken cancel)
    {
        var shadows = await SystemShadowsAsync(cancel).ConfigureAwait(false);
        if (shadows.Count < 2) return 0;
        string json = await ProcessRunner.PowerShellAsync("ConvertTo-Json -Compress -InputObject @(Get-CimInstance Win32_ShadowStorage | Select-Object UsedSpace)", TimeSpan.FromMinutes(1), cancel).ConfigureAwait(false);
        long used = Parsers.PsArray(json).Sum(e => e.TryGetProperty("UsedSpace", out var u) && u.TryGetInt64(out var v) ? v : 0);
        return used * (shadows.Count - 1) / shadows.Count;                     // the newest one stays
    }

    [GeneratedRegex(@"^\{[0-9A-Fa-f\-]{36}\}$")]
    private static partial Regex GuidId();

    private async Task<TaskResult> RestorePointsAsync(IProgress<string> progress, CancellationToken cancel)
    {
        var shadows = await SystemShadowsAsync(cancel).ConfigureAwait(false);
        if (shadows.Count < 2) return new TaskResult { Ok = true, Summary = "Only the newest restore point exists; nothing removed." };
        int removed = 0;
        foreach (var s in shadows.Take(shadows.Count - 1))
        {
            if (!GuidId().IsMatch(s.Id)) continue;
            progress.Report($"Removing the restore point from {s.Created?.ToLocalTime():d MMMM yyyy}…");
            var r = await ProcessRunner.RunAsync(ProcessRunner.System32("vssadmin.exe"), ["delete", "shadows", $"/shadow={s.Id}", "/quiet"], TimeSpan.FromMinutes(5), cancel).ConfigureAwait(false);
            if (r.ExitCode == 0) removed++;
        }
        return new TaskResult { Ok = true, Summary = $"{removed} older restore point{(removed == 1 ? "" : "s")} removed; the newest stays." };
    }

    // ------------------------------------------------------------------ drivers

    private async Task<List<(Parsers.DriverPackage Old, Parsers.DriverPackage Newest)>> SupersededDriversAsync(CancellationToken cancel)
    {
        string drivers = await ProcessRunner.PowerShellAsync("ConvertTo-Json -Compress -InputObject @(Get-WindowsDriver -Online | Select-Object Driver, OriginalFileName, ProviderName, ClassName, @{n='Version';e={$_.Version.ToString()}})", TimeSpan.FromMinutes(5), cancel).ConfigureAwait(false);
        string inUse = await ProcessRunner.PowerShellAsync("ConvertTo-Json -Compress -InputObject @(Get-CimInstance Win32_PnPSignedDriver | Where-Object InfName | Select-Object InfName)", TimeSpan.FromMinutes(2), cancel).ConfigureAwait(false);
        if (drivers.Length == 0 || inUse.Length == 0) return [];          // without both lists, nothing is ever removed
        var used = Parsers.PsArray(inUse).Select(e => Parsers.PsString(e, "InfName") ?? "").Where(s => s.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Parsers.SupersededDrivers(Parsers.Drivers(drivers), used);
    }

    [GeneratedRegex(@"^oem\d{1,4}\.inf$", RegexOptions.IgnoreCase)]
    private static partial Regex OemInf();

    private async Task<TaskResult> DriversAsync(IProgress<string> progress, CancellationToken cancel)
    {
        var olds = await SupersededDriversAsync(cancel).ConfigureAwait(false);
        int removed = 0, kept = 0;
        foreach (var (old, newest) in olds)
        {
            if (!OemInf().IsMatch(old.Inf)) continue;
            progress.Report($"{old.Provider} {old.Class} {old.Version} (newer {newest.Version} stays)…");
            // No /force and no /uninstall: Windows refuses to remove a package a device still uses.
            var r = await ProcessRunner.RunAsync(ProcessRunner.System32("pnputil.exe"), ["/delete-driver", old.Inf], TimeSpan.FromMinutes(2), cancel).ConfigureAwait(false);
            if (r.ExitCode == 0) removed++; else kept++;
        }
        return new TaskResult { Ok = true, Summary = $"{removed} older driver package{(removed == 1 ? "" : "s")} removed{(kept > 0 ? $"; {kept} kept because Windows still needs them" : "")}." };
    }

    // ------------------------------------------------------------------ user profiles

    [GeneratedRegex(@"^S-1-5-21-\d+-\d+-\d+-\d+$")]
    private static partial Regex UserSid();

    internal sealed record ProfileCandidate(string Sid, string Path, DateTimeOffset LastUsed);

    /// <summary>Profiles of real accounts (S-1-5-21-…), under C:\Users, not loaded, not the person running ARK Cleanup, unused for the policy's days.</summary>
    internal IEnumerable<ProfileCandidate> ProfileCandidates()
    {
        string me = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? "";
        string users = Path.GetDirectoryName(folders.UserProfile) ?? @"C:\Users";
        var cutoff = DateTimeOffset.UtcNow.AddDays(-policy.ProfileMaxAgeDays);
        using var list = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        if (list is null) yield break;
        foreach (var sid in list.GetSubKeyNames())
        {
            if (!UserSid().IsMatch(sid) || sid.Equals(me, StringComparison.OrdinalIgnoreCase)) continue;
            using var k = list.OpenSubKey(sid);
            if (k?.GetValue("ProfileImagePath") is not string path) continue;
            path = Environment.ExpandEnvironmentVariables(path);
            if (!path.StartsWith(users + "\\", StringComparison.OrdinalIgnoreCase) || !Directory.Exists(path)) continue;
            using var loaded = Registry.Users.OpenSubKey(sid);
            if (loaded is not null) continue;                                   // signed in right now
            DateTimeOffset last;
            if (k.GetValue("LocalProfileUnloadTimeHigh") is int hi && k.GetValue("LocalProfileUnloadTimeLow") is int lo)
                last = DateTimeOffset.FromFileTime(((long)(uint)hi << 32) | (uint)lo);
            else
            {
                string ntuser = Path.Combine(path, "NTUSER.DAT");
                if (!File.Exists(ntuser)) continue;
                last = File.GetLastWriteTimeUtc(ntuser);
            }
            if (last < cutoff) yield return new ProfileCandidate(sid, path, last);
        }
    }

    private async Task<TaskResult> ProfilesAsync(IProgress<string> progress, CancellationToken cancel)
    {
        if (!policy.AllowProfileCleanup) return TaskResult.Fail("Removing user profiles is turned off by your organisation's policy.");
        int removed = 0;
        var failed = new List<string>();
        foreach (var p in ProfileCandidates().ToList())
        {
            if (!UserSid().IsMatch(p.Sid)) continue;
            progress.Report($"Removing the profile {Path.GetFileName(p.Path)} (last used {p.LastUsed.ToLocalTime():d MMMM yyyy})…");
            // Win32_UserProfile.Delete removes the folder AND the registry entries, as Windows' own dialog does.
            string ok = await ProcessRunner.PowerShellAsync($"Get-CimInstance Win32_UserProfile -Filter 'SID=''{p.Sid}''' | Where-Object {{ -not $_.Loaded -and -not $_.Special }} | Remove-CimInstance; 'ok'", TimeSpan.FromMinutes(15), cancel).ConfigureAwait(false);
            if (ok.Contains("ok", StringComparison.Ordinal)) removed++; else failed.Add(Path.GetFileName(p.Path));
        }
        return new TaskResult { Ok = true, Summary = $"{removed} unused profile{(removed == 1 ? "" : "s")} removed.", Details = failed.Count == 0 ? [] : [$"Not removed: {string.Join(", ", failed)}"] };
    }
}
