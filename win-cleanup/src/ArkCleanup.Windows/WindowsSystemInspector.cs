using System.Globalization;
using System.Text.Json;
using Microsoft.Win32;
using ArkCleanup.Catalogue;
using ArkCleanup.Elevation;
using ArkCleanup.Inspection;
using ArkCleanup.Model;
using ArkCleanup.Platform;
using ArkCleanup.Policy;
using ArkCleanup.Scanning;

namespace ArkCleanup.Windows;

/// <summary>
/// Everything machine-level ARK Cleanup can learn without administrator rights: the Recycle Bin, Windows' own
/// leftovers (sized where a standard user may look, otherwise "measured after Analyze"), hibernation, apps
/// not opened in months, games not played, WSL and Docker disks, old .NET SDKs, Outlook's offline copy,
/// Storage Sense and pending restarts. Every probe is independent and fails quietly: a locked-down PC gets
/// fewer suggestions, never an error.
/// </summary>
public sealed class WindowsSystemInspector(KnownFolders folders, IFileFacts facts, EditionInfo edition, ArkCleanupPolicy policy) : ISystemInspector
{
    private List<InstalledApp>? _apps;
    private List<InstalledApp> Apps => _apps ??= Safe(InstalledApps.Read) ?? [];

    private bool CanElevate => edition.CanElevate && policy.AllowSystemCleanup && !policy.ReportOnly;

    public IReadOnlyList<VolumeInfo> Volumes()
    {
        var list = new List<VolumeInfo>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                string label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Local Disk" : d.VolumeLabel;
                list.Add(new VolumeInfo($"{label} ({d.Name.TrimEnd('\\')})", d.Name, d.TotalSize, d.AvailableFreeSpace,
                    string.Equals(d.Name, folders.SystemDrive, StringComparison.OrdinalIgnoreCase)));
            }
            catch (Exception) { }
        }
        return list.OrderByDescending(v => v.IsSystem).ThenBy(v => v.Root, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public IReadOnlyList<string> InstalledAppNames() => Apps.Select(a => a.Name).ToList();

    public IEnumerable<Finding> Inspect(ScanContext ctx)
    {
        var all = new List<Finding>();
        void Try(Func<ScanContext, IEnumerable<Finding>> probe)
        {
            try { all.AddRange(probe(ctx)); }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { /* a probe that fails gives no suggestion; it never stops the scan */ }
        }
        Try(RecycleBin);
        Try(SystemItems);
        Try(Hibernation);
        Try(PendingRestart);
        Try(StorageSense);
        Try(UnusedApps);
        Try(DotnetSdks);
        Try(Games);
        Try(Wsl);
        Try(Docker);
        Try(Outlook);
        Try(SearchIndex);
        return all;
    }

    private static T? Safe<T>(Func<T?> f) where T : class
    {
        try { return f(); } catch (Exception) { return null; }
    }

    private IEnumerable<Finding> RecycleBin(ScanContext ctx)
    {
        var (bytes, items) = WindowsShell.QueryRecycleBin();
        if (bytes <= 0) yield break;
        var cat = Categories.Get("recycle-bin");
        yield return new Finding
        {
            Id = "system:recycle-bin", RuleId = "win.recycle-bin", Category = "recycle-bin", Tier = Tier.Safe, Kind = FindingKind.Files,
            Title = cat.Label, Owner = "Recycle Bin", Detail = "All drives", Bytes = bytes, Files = items, What = cat.What, After = cat.After,
            Evidence = [$"{items:N0} items you deleted earlier."], Action = new ActionSpec(ActionKind.EmptyRecycleBin, "Empty"),
            Score = ctx.ScoreOf(bytes, Tier.Safe, DateTimeOffset.MinValue),
        };
    }

    /// <summary>Windows' own leftovers. A standard user may read some of these folders; the rest are sized by Analyze.</summary>
    private IEnumerable<Finding> SystemItems(ScanContext ctx)
    {
        string win = folders.Windows, sys = folders.SystemDrive, pd = folders.ProgramData;
        var walker = ctx.Walker;
        (long Bytes, bool Partial) Size(params string[] paths)
        {
            long b = 0;
            bool partial = false, any = false;
            foreach (var p in paths)
            {
                if (!Directory.Exists(p) && !File.Exists(p)) continue;
                any = true;
                var m = walker.MeasurePath(p);
                b += m.Bytes;
                partial |= m.Partial;
            }
            return any ? (b, partial) : (0, false);
        }

        var wu = Size(Path.Combine(win, @"SoftwareDistribution\Download"));
        if (wu.Bytes > 64L << 20) yield return SystemCatalogue.Create(ctx, SystemTaskIds.WindowsUpdate, wu.Bytes, wu.Partial, ["Update files Windows downloaded and already installed."], CanElevate);

        string old = Path.Combine(sys, "Windows.old");
        if (Directory.Exists(old))
        {
            var m = Size(old);
            var created = Directory.GetCreationTime(old);
            int days = (int)(DateTime.Now - created).TotalDays;
            var ev = new List<string> { $"Windows was upgraded on {created:d MMMM yyyy}." };
            ev.Add(days > 10 ? "Windows lets you go back for 10 days after an upgrade by default; that time has passed." : $"Going back is still possible for about {10 - days} more days.");
            yield return SystemCatalogue.Create(ctx, SystemTaskIds.PreviousWindows, m.Bytes > 0 ? m.Bytes : -1, true, ev, CanElevate);
        }

        var up = Size(Path.Combine(sys, "$Windows.~BT"), Path.Combine(sys, "$Windows.~WS"), Path.Combine(sys, "$WINDOWS.~Q"), Path.Combine(sys, "$GetCurrent"),
            Path.Combine(sys, "ESD"), Path.Combine(sys, "Windows10Upgrade"), Path.Combine(sys, "$SysReset"));
        if (up.Bytes > 64L << 20) yield return SystemCatalogue.Create(ctx, SystemTaskIds.UpgradeLeftovers, up.Bytes, true, ["Setup folders from a finished Windows upgrade."], CanElevate);

        var dumps = Size(Path.Combine(win, "MEMORY.DMP"), Path.Combine(win, "Minidump"), Path.Combine(win, "LiveKernelReports"));
        if (dumps.Bytes > 16L << 20) yield return SystemCatalogue.Create(ctx, SystemTaskIds.MemoryDumps, dumps.Bytes, dumps.Partial, ["Saved after a blue screen or a hang."], CanElevate);

        var wer = Size(KnownFolders.Join(pd, @"Microsoft\Windows\WER\ReportArchive"), KnownFolders.Join(pd, @"Microsoft\Windows\WER\ReportQueue"), KnownFolders.Join(pd, @"Microsoft\Windows\WER\Temp"));
        if (wer.Bytes > 16L << 20) yield return SystemCatalogue.Create(ctx, SystemTaskIds.ErrorReports, wer.Bytes, wer.Partial, ["Reports collected after crashes."], CanElevate);

        // Folders a standard user may not read: sized by Analyze (System tab) on editions that can elevate.
        if (CanElevate)
        {
            const string later = "Measured when you press Analyze (needs administrator).";
            yield return SystemCatalogue.Create(ctx, SystemTaskIds.SystemTemp, -1, true, [later], true);
            yield return SystemCatalogue.Create(ctx, SystemTaskIds.DeliveryOptimization, -1, true, [later], true);
            yield return SystemCatalogue.Create(ctx, SystemTaskIds.ComponentCleanup, -1, true, [later], true);
            yield return SystemCatalogue.Create(ctx, SystemTaskIds.SystemLogs, -1, true, [later], true);
            yield return SystemCatalogue.Create(ctx, SystemTaskIds.RestorePoints, -1, true, [later], true);
            yield return SystemCatalogue.Create(ctx, SystemTaskIds.DriverPackages, -1, true, [later], true);
            if (policy.AllowProfileCleanup) yield return SystemCatalogue.Create(ctx, SystemTaskIds.UserProfiles, -1, true, [later, $"Profiles nobody signed in to for {policy.ProfileMaxAgeDays} days; never yours, never one in use."], true);
            var sysVol = Volumes().FirstOrDefault(v => v.IsSystem);
            if (sysVol is not null && sysVol.UsedFraction > 0.9)
                yield return SystemCatalogue.Create(ctx, SystemTaskIds.CompactOs, 0, true, ["Less than 10% of the drive is free.", "How much it frees is only known after it runs; Windows decides what can be compressed."], true);
        }
        else
        {
            // The Store edition cannot elevate: one entry that opens Windows' own Temporary files page covers the rest.
            yield return SystemCatalogue.Advice(ctx, "windows-temp-files", "More Windows files to clean", "Windows",
                "Windows' own Temporary files page can remove update leftovers, the update sharing cache, error reports and more. They need administrator rights, which a Microsoft Store app does not ask for.",
                "Windows shows what each item is before you remove it.", 0, ["Settings › System › Storage › Temporary files."],
                new ActionSpec(ActionKind.OpenUri, "Open Temporary files") { Uri = "ms-settings:storagesense" }, category: "tool-cleanup");
        }
    }

    private IEnumerable<Finding> Hibernation(ScanContext ctx)
    {
        string hiber = Path.Combine(folders.SystemDrive, "hiberfil.sys");
        long size;
        try { size = new FileInfo(hiber).Length; } catch (Exception) { yield break; }
        if (size < 1L << 30) yield break;
        using var power = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power");
        bool reduced = power?.GetValue("HiberFileType") is int t && t == 1;
        bool desktop = WindowsEdition.HasNoBattery();
        var ev = new List<string> { $"The hibernation file is {Reporting.Format.Bytes(size)}." };
        ev.Add(desktop ? "This PC has no battery, so Hibernate is rarely useful." : "On a laptop, Hibernate saves your work when the battery runs out.");
        if (reduced)
        {
            ev.Add("It is already the reduced size (Fast Startup only). Turning hibernation off frees all of it and turns off Fast Startup.");
            var f = SystemCatalogue.Create(ctx, SystemTaskIds.HibernationReduce, size, true, ev, CanElevate,
                after: "Hibernate and Fast Startup are no longer available. `powercfg /hibernate on` brings them back.");
            yield return f with { Action = CanElevate ? new ActionSpec(ActionKind.SystemTask, "Turn hibernation off") { Task = SystemTaskIds.HibernationOff } : new ActionSpec(ActionKind.CopyCommand, "Copy the command") { Command = "powercfg /hibernate off" } };
        }
        else
        {
            ev.Add("The reduced size keeps Fast Startup and frees about half.");
            yield return SystemCatalogue.Create(ctx, SystemTaskIds.HibernationReduce, size / 2, true, ev, CanElevate,
                after: "Hibernate is no longer available; Fast Startup keeps working. `powercfg /hibernate /type full` reverses it.");
        }
    }

    private IEnumerable<Finding> PendingRestart(ScanContext ctx)
    {
        bool pending = false;
        using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending")) pending |= k is not null;
        using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired")) pending |= k is not null;
        if (!pending) yield break;
        yield return SystemCatalogue.Advice(ctx, "pending-restart", "Restart to finish installing updates", "Windows Update",
            "Windows has updates waiting for a restart. Some space (old update files) is only freed after it.",
            "Your PC restarts; save your work first.", 0, ["Windows reports that a restart is required."],
            new ActionSpec(ActionKind.OpenUri, "Open Windows Update") { Uri = "ms-settings:windowsupdate" });
    }

    private IEnumerable<Finding> StorageSense(ScanContext ctx)
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\StorageSense\Parameters\StoragePolicy");
        bool on = k?.GetValue("01") is int v && v == 1;
        if (on) yield break;
        yield return SystemCatalogue.Advice(ctx, "storage-sense", "Storage Sense is off", "Windows",
            "Windows can empty the Recycle Bin and remove temporary files on its own, every week or when space runs low.",
            "Nothing is removed until Storage Sense runs; you choose what it may do.", 0, ["Storage Sense is switched off for your account."],
            new ActionSpec(ActionKind.OpenUri, "Turn it on") { Uri = "ms-settings:storagepolicies" });
    }

    private IEnumerable<Finding> UnusedApps(ScanContext ctx)
    {
        var launches = InstalledApps.Launches(folders);
        if (launches is null)
        {
            yield return SystemCatalogue.Advice(ctx, "app-tracking-off", "Unused apps cannot be found", "Windows",
                "Windows' privacy setting \u201cLet Windows track app launches\u201d is off, so there is no record of which apps you open.",
                "ARK Cleanup does not guess: no app is called unused without that record.", 0, ["Settings › Privacy & security › General."]);
            yield break;
        }
        int days = ctx.Options.UnusedAppDays;
        var cutoff = ctx.Now.AddDays(-days);
        var budget = System.Diagnostics.Stopwatch.StartNew();          // measuring apps without a recorded size: 15 s in all
        foreach (var app in Apps)
        {
            ctx.Cancel.ThrowIfCancellationRequested();
            if (InstalledApps.IsInfrastructure(app) || app.InstallLocation is null || !Directory.Exists(app.InstallLocation)) continue;
            if (app.InstallDate is DateTimeOffset installed && installed > cutoff) continue;
            var mine = launches.Where(l => l.Path.StartsWith(app.InstallLocation + "\\", StringComparison.OrdinalIgnoreCase)).ToList();
            var last = mine.Where(l => l.LastRun is not null).Select(l => l.LastRun!.Value).DefaultIfEmpty(DateTimeOffset.MinValue).Max();
            if (last > cutoff) continue;
            long bytes = app.EstimatedBytes > 0 ? app.EstimatedBytes
                : budget.Elapsed < TimeSpan.FromSeconds(15) ? InstalledApps.MeasureBounded(app.InstallLocation, facts, TimeSpan.FromSeconds(2)) : 0;
            if (bytes < 200L << 20) continue;
            var ev = new List<string>
            {
                last == DateTimeOffset.MinValue
                    ? $"Windows has no record of you opening it from Start, the taskbar or the desktop in the last {days / 30} months."
                    : $"Last opened from Start, the taskbar or the desktop {Reporting.Format.Age(last, ctx.Now)} ({last.ToLocalTime():d MMMM yyyy}).",
            };
            if (app.InstallDate is DateTimeOffset when) ev.Add($"Installed {Reporting.Format.Age(when, ctx.Now)}.");
            ev.Add("Apps started some other way (by another app, at sign-in, from a terminal) are not recorded.");
            yield return SystemCatalogue.Advice(ctx, "app." + Slugs.Of(app.Name), app.Name, app.Publisher ?? app.Name,
                "An app Windows has no recent record of you opening.", "Uninstall it with its own uninstaller. You can install it again later.", bytes, ev,
                UninstallAction(app), detail: app.InstallLocation, category: "unused-app");
        }
    }

    private ActionSpec UninstallAction(InstalledApp app)
    {
        if (!policy.AllowUninstall || policy.ReportOnly) return ActionSpec.Nothing;
        // A Store app starting an uninstaller would run it inside the app's package context: send people to Settings instead.
        if (edition.Kind == EditionKind.Store || app.UninstallString is null) return new ActionSpec(ActionKind.OpenUri, "Open Installed apps") { Uri = "ms-settings:appsfeatures" };
        return new ActionSpec(ActionKind.Uninstall, "Uninstall") { Command = app.UninstallString, FallbackUri = "ms-settings:appsfeatures" };
    }

    private IEnumerable<Finding> DotnetSdks(ScanContext ctx)
    {
        string sdkDir = Path.Combine(folders.ProgramFiles, "dotnet", "sdk");
        if (!Directory.Exists(sdkDir)) yield break;
        var folderNames = Directory.GetDirectories(sdkDir).Select(Path.GetFileName).Where(n => n is not null).Select(n => n!).ToList();
        foreach (var (oldSdk, newer) in Parsers.SupersededSdks(folderNames))
        {
            var app = Apps.FirstOrDefault(a => a.Name.StartsWith($"Microsoft .NET SDK {oldSdk.Folder} ", StringComparison.OrdinalIgnoreCase));
            if (app is null) continue;                          // installed by Visual Studio: Visual Studio owns it
            long bytes = InstalledApps.MeasureBounded(Path.Combine(sdkDir, oldSdk.Folder), facts, TimeSpan.FromSeconds(2));
            yield return SystemCatalogue.Advice(ctx, "dotnet-sdk." + oldSdk.Folder, "An older .NET SDK is installed", app.Name,
                $"A newer SDK, {newer.Folder}, is installed and replaces it{(oldSdk.Preview ? " (this one is a preview)" : " in the same feature band")}.",
                $"Projects keep building with {newer.Folder}. A project whose global.json pins exactly {oldSdk.Folder} would need it back.", bytes,
                [$"{newer.Folder} is installed."], UninstallAction(app), detail: Path.Combine(sdkDir, oldSdk.Folder), category: "unused-app");
        }
    }

    private IEnumerable<Finding> Games(ScanContext ctx)
    {
        if (folders.AppRoots.TryGetValue("Steam", out var steam))
        {
            string vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            var libraries = File.Exists(vdf) ? Parsers.SteamLibraries(File.ReadAllText(vdf)) : [steam];
            foreach (var lib in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string apps = Path.Combine(lib, "steamapps");
                if (!Directory.Exists(apps)) continue;
                foreach (var acf in Directory.GetFiles(apps, "appmanifest_*.acf"))
                {
                    var g = Safe(() => Parsers.SteamManifest(File.ReadAllText(acf)));
                    if (g is null || g.SizeOnDisk < 1L << 30) continue;
                    var last = g.LastPlayed ?? DateTimeOffset.MinValue;
                    if (last > ctx.Now.AddDays(-ctx.Options.UnusedAppDays)) continue;
                    if (last == DateTimeOffset.MinValue && g.LastUpdated is DateTimeOffset u && u > ctx.Now.AddDays(-ctx.Options.UnusedAppDays)) continue;
                    var ev = new List<string> { last == DateTimeOffset.MinValue ? "Steam has no record of you playing it." : $"Last played {Reporting.Format.Age(last, ctx.Now)}." };
                    ev.Add($"Installed in {lib}.");
                    yield return SystemCatalogue.Advice(ctx, "steam." + g.AppId, g.Name, "Steam", "A game you have not played in a long time.",
                        "Uninstall from Steam. Your saves usually stay in Steam Cloud; reinstalling downloads the game again.", g.SizeOnDisk, ev,
                        new ActionSpec(ActionKind.OpenUri, "Uninstall in Steam") { Uri = "steam://uninstall/" + g.AppId }, detail: Path.Combine(apps, "common", g.InstallDir), category: "game");
                }
            }
        }
        string epic = Path.Combine(folders.ProgramData, @"Epic\EpicGamesLauncher\Data\Manifests");
        if (Directory.Exists(epic))
            foreach (var item in Directory.GetFiles(epic, "*.item"))
            {
                JsonDocument? doc = null;
                try { doc = JsonDocument.Parse(File.ReadAllBytes(item)); } catch (Exception) { }
                if (doc is null) continue;
                using (doc)
                {
                    var r = doc.RootElement;
                    string name = r.TryGetProperty("DisplayName", out var n) ? n.GetString() ?? "" : "";
                    long size = r.TryGetProperty("InstallSize", out var s) && s.TryGetInt64(out var sz) ? sz : 0;
                    string loc = r.TryGetProperty("InstallLocation", out var l) ? l.GetString() ?? "" : "";
                    if (name.Length == 0 || size < 10L << 30) continue;
                    yield return SystemCatalogue.Advice(ctx, "epic." + Slugs.Of(name), name, "Epic Games Launcher", "An installed game.",
                        "Uninstall from the Epic Games Launcher if you no longer play it.", size, ["Epic does not record when a game was last played; listed by size."],
                        new ActionSpec(ActionKind.OpenUri, "Open Epic Games") { Uri = "com.epicgames.launcher://store/library" }, detail: loc, category: "game");
                }
            }
    }

    private IEnumerable<Finding> Wsl(ScanContext ctx)
    {
        using var lxss = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
        if (lxss is null) yield break;
        foreach (var id in lxss.GetSubKeyNames())
        {
            using var d = lxss.OpenSubKey(id);
            if (d?.GetValue("DistributionName") is not string name || d.GetValue("BasePath") is not string basePath) continue;
            string vhdx = Path.Combine(basePath.StartsWith(@"\\?\", StringComparison.Ordinal) ? basePath[4..] : basePath, "ext4.vhdx");
            if (!File.Exists(vhdx)) continue;
            var fi = new FileInfo(vhdx);
            long onDisk = facts.AllocatedSize(vhdx, fi.Length, fi.Attributes);
            if (onDisk < 5L << 30) continue;
            yield return SystemCatalogue.Advice(ctx, "wsl." + Slugs.Of(name), "Linux (WSL) disk can be compacted", $"{name} (WSL)",
                "A WSL disk grows as Linux uses space but does not shrink by itself when files are deleted inside it.",
                "Linux files stay. WSL is shut down while it runs.", 0,
                [$"The disk file takes {Reporting.Format.Bytes(onDisk)} on this PC.", "Compacting returns what Linux no longer uses; how much is only known afterwards."],
                new ActionSpec(ActionKind.CopyCommand, "Copy the commands") { Command = $"wsl --shutdown\nwsl --manage \"{name}\" --set-sparse true" },
                detail: vhdx, category: "tool-cleanup", tool: $"wsl --manage \"{name}\" --set-sparse true");
        }
    }

    private IEnumerable<Finding> Docker(ScanContext ctx)
    {
        string wsl = Path.Combine(folders.LocalAppData, "Docker", "wsl");
        long disk = 0;
        if (Directory.Exists(wsl))
            foreach (var v in Directory.EnumerateFiles(wsl, "*.vhdx", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true }))
            {
                var fi = new FileInfo(v);
                disk += facts.AllocatedSize(v, fi.Length, fi.Attributes);
            }
        if (disk < 2L << 30) yield break;
        long reclaimable = 0;
        string docker = Path.Combine(folders.ProgramFiles, @"Docker\Docker\resources\bin\docker.exe");
        if (File.Exists(docker))
        {
            var r = ProcessRunner.RunAsync(docker, ["system", "df", "--format", "{{json .}}"], TimeSpan.FromSeconds(10), ctx.Cancel).GetAwaiter().GetResult();
            if (r.ExitCode == 0) reclaimable = Parsers.DockerDf(r.Output).Sum(u => u.ReclaimableBytes);
        }
        var ev = new List<string> { $"Docker's disk takes {Reporting.Format.Bytes(disk)} on this PC." };
        if (reclaimable > 0) ev.Add($"Docker reports {Reporting.Format.Bytes(reclaimable)} of unused images, containers and build cache.");
        else ev.Add("Start Docker Desktop to see how much of it is unused.");
        yield return SystemCatalogue.Advice(ctx, "docker", "Unused Docker images and build cache", "Docker Desktop",
            "Images, stopped containers and build cache Docker keeps until told otherwise.",
            "Running containers and named volumes stay. Images download again when needed.", reclaimable, ev,
            new ActionSpec(ActionKind.CopyCommand, "Copy the command") { Command = "docker system prune\ndocker builder prune" }, category: "tool-cleanup", tool: "docker system prune");
    }

    private IEnumerable<Finding> Outlook(ScanContext ctx)
    {
        string dir = Path.Combine(folders.LocalAppData, "Microsoft", "Outlook");
        if (!Directory.Exists(dir)) yield break;
        foreach (var ost in Directory.GetFiles(dir, "*.ost"))
        {
            var fi = new FileInfo(ost);
            if (fi.Length < 5L << 30) continue;
            yield return SystemCatalogue.Advice(ctx, "outlook." + Slugs.Of(fi.Name), "Outlook keeps a big offline copy of your mail", "Microsoft Outlook",
                $"Outlook keeps a copy of your mailbox on this PC so it works offline. It is {Reporting.Format.Bytes(fi.Length)}.",
                "In Outlook: File › Account Settings › your account › Change › \u201cDownload email for the past\u201d: choose 6 or 12 months. Older mail stays on the server.",
                0, [$"{fi.Name} is {Reporting.Format.Bytes(fi.Length)}."], detail: ost);
        }
    }

    private IEnumerable<Finding> SearchIndex(ScanContext ctx)
    {
        string dir = Path.Combine(folders.ProgramData, @"Microsoft\Search\Data\Applications\Windows");
        long size = 0;
        foreach (var name in new[] { "Windows.edb", "Windows.db" })
        {
            try { var fi = new FileInfo(Path.Combine(dir, name)); if (fi.Exists) size += fi.Length; }
            catch (Exception) { }
        }
        if (size < 4L << 30) yield break;
        yield return SystemCatalogue.Advice(ctx, "search-index", "The Windows search index is unusually large", "Windows Search",
            "The index Windows keeps to find files quickly can grow far beyond what it needs.",
            "Rebuilding it frees the space; search results are incomplete for a while until Windows has indexed again.", 0,
            [$"The index is {Reporting.Format.Bytes(size)}."], new ActionSpec(ActionKind.OpenUri, "Open Indexing Options") { Uri = "run:control.exe srchadmin.dll" });
    }

    internal static string Invariant(long v) => v.ToString(CultureInfo.InvariantCulture);
}
