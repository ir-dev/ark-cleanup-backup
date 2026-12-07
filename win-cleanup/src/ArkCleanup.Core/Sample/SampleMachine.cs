using System.Text;
using ArkCleanup.Elevation;
using ArkCleanup.Inspection;
using ArkCleanup.Model;
using ArkCleanup.Platform;
using ArkCleanup.Scanning;

namespace ArkCleanup.Sample;

/// <summary>
/// A pretend Windows PC in a folder: the same layout as a real profile, filled with small files that
/// report realistic sizes. Store reviewers and first-time users can see what ARK Cleanup finds and what
/// removing feels like without touching anything of theirs; the UI tests and the macOS dev loop use it too.
/// Every removal in the sample really deletes the small sample files.
/// </summary>
public sealed class SampleMachine
{
    private const long GB = 1L << 30, MB = 1L << 20;

    public required KnownFolders Folders { get; init; }
    public required SampleFileFacts Facts { get; init; }
    public required SampleShell Shell { get; init; }
    public required SampleSystemInspector Inspector { get; init; }
    public required SampleTaskRunner Tasks { get; init; }
    public required string BaseDir { get; init; }

    public static SampleMachine Build(string baseDir, TimeProvider? time = null, bool canElevate = true)
    {
        var clock = time ?? TimeProvider.System;
        var now = clock.GetUtcNow();
        if (Directory.Exists(baseDir)) Directory.Delete(baseDir, recursive: true);
        Directory.CreateDirectory(baseDir);
        var f = KnownFolders.Rooted(baseDir) with { };
        string steam = Path.Combine(f.ProgramFilesX86, "Steam");
        f = f with { AppRoots = new Dictionary<string, string> { ["Steam"] = steam } };
        var sizes = new Dictionary<string, long>(PathUtil.Comparer);
        int unique = 0;

        void Put(string path, long pretend, int ageDays, string? content = null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content ?? $"sample {unique++} {path}");
            sizes[PathUtil.Normalize(path)] = pretend;
            var t = now.AddDays(-ageDays).UtcDateTime;
            File.SetCreationTimeUtc(path, t);
            File.SetLastWriteTimeUtc(path, t);
        }
        // Several files making up a folder of a given size.
        void Fill(string dir, long total, int ageDays, int files = 6)
        {
            for (int i = 0; i < files; i++) Put(Path.Combine(dir, i % 2 == 0 ? $"data_{i}" : $"f_{i:000}.bin"), total / files, ageDays + i);
        }
        string L(string rel) => KnownFolders.Join(f.LocalAppData, rel);
        string R(string rel) => KnownFolders.Join(f.RoamingAppData, rel);
        string H(string rel) => KnownFolders.Join(f.UserProfile, rel);

        // ---- Safe to clean
        for (int i = 0; i < 18; i++) Put(Path.Combine(f.Temp, $"tmp{i:X4}.tmp"), 180 * MB, 5 + i);
        Fill(Path.Combine(f.Temp, "VSFeedbackIntelliCodeLogs"), 420 * MB, 40);
        Put(Path.Combine(f.Temp, "fresh-download.part"), 300 * MB, 0);          // too new: stays
        Fill(L(@"Google\Chrome\User Data\Default\Cache\Cache_Data"), 1900 * MB, 0, 8);
        Fill(L(@"Google\Chrome\User Data\Default\Code Cache\js"), 420 * MB, 1);
        Fill(L(@"Google\Chrome\User Data\Default\GPUCache"), 64 * MB, 3, 2);
        Put(L(@"Google\Chrome\User Data\Default\Preferences"), 40 << 10, 0, "{}");
        Fill(L(@"Google\Chrome\User Data\Profile 1\Cache\Cache_Data"), 820 * MB, 2);
        Put(L(@"Google\Chrome\User Data\Profile 1\Preferences"), 30 << 10, 0, "{}");
        Fill(L(@"Google\Chrome\User Data\GrShaderCache"), 96 * MB, 2, 2);
        Put(L(@"Google\Chrome\User Data\Local State"), 60 << 10, 0,
            "{\"profile\":{\"info_cache\":{\"Default\":{\"name\":\"Alex\"},\"Profile 1\":{\"name\":\"Work\"}}}}");
        Fill(L(@"Microsoft\Edge\User Data\Default\Cache\Cache_Data"), 1100 * MB, 1);
        Put(L(@"Microsoft\Edge\User Data\Default\Preferences"), 30 << 10, 0, "{}");
        Fill(R(@"Slack\Cache\Cache_Data"), 610 * MB, 3);
        Fill(R(@"Slack\Service Worker\CacheStorage"), 380 * MB, 3);
        Fill(R(@"discord\Cache\Cache_Data"), 350 * MB, 1);
        Fill(R(@"discord\Code Cache"), 120 * MB, 1, 2);
        Fill(L(@"Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\Logs"), 310 * MB, 2);
        Fill(L("npm-cache"), 2400 * MB, 12);
        Fill(L(@"pip\Cache"), 900 * MB, 30);
        Fill(L(@"NuGet\v3-cache"), 1200 * MB, 8);
        Fill(L(@"NVIDIA\DXCache"), 1300 * MB, 4);
        Fill(L("D3DSCache"), 210 * MB, 9, 3);
        Fill(L("CrashDumps"), 700 * MB, 33, 3);
        Fill(L(@"Microsoft\Windows\WER\ReportArchive"), 150 * MB, 61, 3);
        Fill(KnownFolders.Join(steam, @"appcache\httpcache"), 500 * MB, 6);
        Fill(KnownFolders.Join(steam, @"steamapps\shadercache"), 1200 * MB, 9);
        Fill(H(@".vscode\extensions\ms-python.python-2025.2.0-win32-x64"), 310 * MB, 200, 4);
        Fill(H(@".vscode\extensions\ms-python.python-2026.10.0-win32-x64"), 330 * MB, 10, 4);
        Put(R(@"Code\User\workspaceStorage\5c1e0aa1\workspace.json"), 4 << 10, 300,
            "{\"folder\":\"file://" + ToUriPath(Path.Combine(f.Documents, "Projects", "deleted-prototype")) + "\"}");
        Fill(R(@"Code\User\workspaceStorage\5c1e0aa1\state"), 250 * MB, 300, 3);
        Fill(R(@"Code\CachedData\0f0d87fa9e96c856c5212fc86db137ac0d783365"), 180 * MB, 90, 3);
        Fill(R(@"Code\CachedData\1a5daa3a0231a0fbba4f14db7ec463cf99d7768e"), 175 * MB, 2, 3);
        Fill(L(@"JetBrains\Rider2025.1\caches"), 2200 * MB, 240);
        Fill(L(@"JetBrains\Rider2026.1\caches"), 3500 * MB, 1);

        // ---- Easy to get back
        Fill(H(@".nuget\packages"), 6800 * MB, 3, 10);
        Fill(H(@".gradle\caches"), 4100 * MB, 45, 8);
        Fill(R(@"Microsoft\Teams\Service Worker\CacheStorage"), 900 * MB, 420);
        Fill(R(@"Microsoft\Teams\IndexedDB"), 500 * MB, 420);
        string projects = Path.Combine(f.Documents, "Projects");
        Put(KnownFolders.Join(projects, @"billing-api\billing-api.csproj"), 4 << 10, 60, "<Project/>");
        Fill(KnownFolders.Join(projects, @"billing-api\bin\Debug"), 900 * MB, 60);
        Fill(KnownFolders.Join(projects, @"billing-api\obj"), 400 * MB, 60);
        Put(KnownFolders.Join(projects, @"web-shop\package.json"), 2 << 10, 3, "{}");
        Fill(KnownFolders.Join(projects, @"web-shop\node_modules\react"), 1600 * MB, 3);
        Put(KnownFolders.Join(projects, @"ml-lab\.venv\pyvenv.cfg"), 1 << 10, 150, "home = C:\\Python313");
        Fill(KnownFolders.Join(projects, @"ml-lab\.venv\Lib\site-packages"), 2300 * MB, 150);
        Put(Path.Combine(f.Downloads, "ZoomInstallerFull.exe"), 90 * MB, 60);
        Put(Path.Combine(f.Downloads, "VSCodeUserSetup-x64-1.95.3.exe"), 100 * MB, 75);
        Put(Path.Combine(f.Downloads, "ubuntu-24.04-desktop-amd64.iso"), 6100 * MB, 120);
        Put(Path.Combine(f.Downloads, "photos-2024.zip"), 2200 * MB, 200);
        Put(KnownFolders.Join(f.Downloads, @"photos-2024\IMG_0001.jpg"), 4 * MB, 200);
        const string video = "holiday video bytes, identical in both copies";
        Put(Path.Combine(f.Videos, "holiday.mp4"), 1800 * MB, 400, video);
        Put(Path.Combine(f.Downloads, "holiday (1).mp4"), 1800 * MB, 380, video);
        Put(KnownFolders.Join(f.UserProfile, @"OneDrive\Videos\trip-to-lisbon.mp4"), 2400 * MB, 120);

        // ---- Worth a look
        Put(Path.Combine(f.Downloads, "old-tax-forms.pdf"), 12 * MB, 400);
        Put(Path.Combine(f.Videos, "wedding-raw.mov"), 14 * GB, 500);
        Put(KnownFolders.Join(f.Documents, @"VMs\win11-dev.vhdx"), 38 * GB, 210);
        Fill(H(@".ollama\models\blobs"), 9400 * MB, 90, 3);
        for (int i = 0; i < 6; i++) Put(Path.Combine(f.Videos, "Captures", $"Game clip {i + 1}.mp4"), 430 * MB, 100 + i * 7);
        for (int i = 0; i < 12; i++) Put(Path.Combine(f.Pictures, "Screenshots", $"Screenshot 2025-0{i % 9 + 1}-1{i % 9}.png"), 25 * MB, 200 + i);
        Fill(R("OldGameStudio"), 3100 * MB, 800);
        Fill(R(@"Apple Computer\MobileSync\Backup\00008110-001A2C3E0E12801E"), 18 * GB, 520, 5);

        // Steam library for the Apps tab
        Directory.CreateDirectory(Path.Combine(steam, "steamapps"));
        File.WriteAllText(KnownFolders.Join(steam, @"steamapps\libraryfolders.vdf"),
            "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"" + steam.Replace("\\", "\\\\", StringComparison.Ordinal) + "\"\n\t}\n}\n");

        var facts = new SampleFileFacts(sizes);
        var shell = new SampleShell(baseDir, facts, 476 * GB, 431 * GB);
        var tasks = new SampleTaskRunner(shell);
        var inspector = new SampleSystemInspector(f, shell, tasks, canElevate);
        return new SampleMachine { Folders = f, Facts = facts, Shell = shell, Inspector = inspector, Tasks = tasks, BaseDir = baseDir };
    }

    /// <summary>The path part of a file URI as VS Code writes it: C:\x → /C:/x (so file:///C:/x), /home/x stays.</summary>
    internal static string ToUriPath(string path)
    {
        string p = path.Replace('\\', '/');
        return p.StartsWith('/') ? p : "/" + p;
    }
}

/// <summary>Real file facts, except that sample files report the size they pretend to have.</summary>
public sealed class SampleFileFacts(IReadOnlyDictionary<string, long> sizes) : IFileFacts
{
    private readonly PortableFileFacts _real = new();
    public IReadOnlyDictionary<string, long> Sizes => sizes;

    public long AllocatedSize(string path, long length, FileAttributes attributes) =>
        sizes.TryGetValue(path, out var s) || sizes.TryGetValue(PathUtil.Normalize(path), out s) ? s : _real.AllocatedSize(path, length, attributes);

    public LinkKind GetLinkKind(string path, FileAttributes attributes) => _real.GetLinkKind(path, attributes);
    public bool IsCloudPlaceholder(FileAttributes attributes) => _real.IsCloudPlaceholder(attributes);
    public bool IsPinned(FileAttributes attributes) => _real.IsPinned(attributes);
    public string? HardLinkIdentity(string path) => null;
    public string? RealFolder(string path, bool followLink) => _real.RealFolder(path, followLink);
    public bool DeleteInside(string path, string realRoot, bool folder) => _real.DeleteInside(path, realRoot, folder);
}

/// <summary>A pretend shell: a Recycle Bin folder inside the sample, and a disk whose free space grows as sample files go.</summary>
public sealed class SampleShell(string baseDir, SampleFileFacts facts, long totalBytes, long usedBytes) : IShell
{
    private readonly string _bin = Path.Combine(baseDir, "C", "$Recycle.Bin");
    private long _binBaseline = 1300L << 20;           // the sample starts with things already in the bin
    private long _systemFreed;
    private int _n;
    public List<string> Opened { get; } = [];
    public List<string> Revealed { get; } = [];

    public long TotalBytes => totalBytes;

    public long RecycleBinBytes()
    {
        long b = _binBaseline;
        if (Directory.Exists(_bin))
            foreach (var file in Directory.EnumerateFiles(_bin, "*", SearchOption.AllDirectories))
                b += facts.AllocatedSize(file, new FileInfo(file).Length, FileAttributes.Normal);
        return b;
    }

    public RecycleCheck CanRecycle(string path, long bytes) => bytes > 20L << 30 ? RecycleCheck.No("Too big for the Recycle Bin (it would be deleted for good)") : RecycleCheck.Yes;

    public void Recycle(string path)
    {
        string target = Path.Combine(_bin, (++_n).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(target);
        string dest = Path.Combine(target, Path.GetFileName(path));
        var map = (Dictionary<string, long>)facts.Sizes;
        if (Directory.Exists(path))
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                Remap(map, file, Path.Combine(dest, Path.GetRelativePath(path, file)));
            Directory.Move(path, dest);
        }
        else
        {
            Remap(map, path, dest);
            File.Move(path, dest);
        }
    }

    private static void Remap(Dictionary<string, long> map, string from, string to)
    {
        if (map.Remove(PathUtil.Normalize(from), out var size)) map[PathUtil.Normalize(to)] = size;
    }

    public void EmptyRecycleBin()
    {
        _binBaseline = 0;
        if (Directory.Exists(_bin)) Directory.Delete(_bin, recursive: true);
    }

    public void Reveal(string path) => Revealed.Add(path);
    public void Open(string uri) => Opened.Add(uri);
    public void RunCommandLine(string commandLine) => Opened.Add(commandLine);
    public void MakeOnlineOnly(string path)
    {
        var map = (Dictionary<string, long>)facts.Sizes;
        map[PathUtil.Normalize(path)] = 0;                // the cloud keeps it; the local copy is gone
    }

    public void SystemFreed(long bytes) => Interlocked.Add(ref _systemFreed, bytes);

    /// <summary>Free space = the pretend disk minus everything sample files still occupy.</summary>
    public long FreeBytes(string path)
    {
        long sample = 0;
        foreach (var (p, size) in facts.Sizes)
            if (File.Exists(p)) sample += size;
        long used = usedBytes - (InitialSample ??= sample) + sample + RecycleBinBytes() - InitialBin - _systemFreed;
        return Math.Max(0, totalBytes - used);
    }

    private long? InitialSample;
    private const long InitialBin = 1300L << 20;
}

/// <summary>Pretend Windows-level findings and apps for the sample; numbers shrink as tasks "run".</summary>
public sealed class SampleSystemInspector(KnownFolders folders, SampleShell shell, SampleTaskRunner tasks, bool canElevate) : ISystemInspector
{
    private const long GB = 1L << 30, MB = 1L << 20;

    public IReadOnlyList<VolumeInfo> Volumes() =>
    [
        new VolumeInfo("Windows (C:)", folders.SystemDrive, shell.TotalBytes, shell.FreeBytes(folders.SystemDrive), true),
        new VolumeInfo("Data (D:)", "D:\\", 931 * GB, 402 * GB, false),
    ];

    public IReadOnlyList<string> InstalledAppNames() =>
        ["Zoom Workplace", "Microsoft Visual Studio Code (User)", "Google Chrome", "Microsoft Edge", "Slack", "Discord", "Steam", "Microsoft .NET SDK 8.0.416 (x64)"];

    public IEnumerable<Finding> Inspect(ScanContext ctx)
    {
        long bin = shell.RecycleBinBytes();
        if (bin > 0)
            yield return new Finding
            {
                Id = "system:recycle-bin", RuleId = "win.recycle-bin", Category = "recycle-bin", Tier = Tier.Safe, Kind = FindingKind.Files,
                Title = "Recycle Bin", Owner = "Recycle Bin", Detail = "All drives", Bytes = bin, What = Catalogue.Categories.Get("recycle-bin").What,
                After = Catalogue.Categories.Get("recycle-bin").After, Evidence = ["Things you deleted earlier."],
                Action = new ActionSpec(ActionKind.EmptyRecycleBin, "Empty"), Score = ctx.ScoreOf(bin, Tier.Safe, DateTimeOffset.MinValue),
            };

        long Left(string task) => tasks.Done.Contains(task) ? 0 : SampleTaskRunner.Sizes[task];
        var sys = new (string Task, long Bytes, string[] Evidence)[]
        {
            (SystemTaskIds.PreviousWindows, Left(SystemTaskIds.PreviousWindows), ["Windows was upgraded 41 days ago; going back is possible for 10 days after an upgrade, and that time has passed."]),
            (SystemTaskIds.WindowsUpdate, Left(SystemTaskIds.WindowsUpdate), ["Update files from the last 3 updates, all installed."]),
            (SystemTaskIds.DeliveryOptimization, Left(SystemTaskIds.DeliveryOptimization), ["Kept to share updates with other PCs."]),
            (SystemTaskIds.ComponentCleanup, tasks.Analyzed ? Left(SystemTaskIds.ComponentCleanup) : -1, [tasks.Analyzed ? "Windows reports 3 superseded packages and recommends a clean-up." : "Measured when you press Analyze (needs administrator)."]),
            (SystemTaskIds.MemoryDumps, Left(SystemTaskIds.MemoryDumps), ["From a blue screen 4 months ago."]),
            (SystemTaskIds.SystemTemp, Left(SystemTaskIds.SystemTemp), ["Older than 2 days."]),
            (SystemTaskIds.SystemLogs, Left(SystemTaskIds.SystemLogs), ["Servicing logs older than 30 days."]),
            (SystemTaskIds.ErrorReports, Left(SystemTaskIds.ErrorReports), ["12 reports, the newest 2 weeks old."]),
            (SystemTaskIds.RestorePoints, tasks.Analyzed ? Left(SystemTaskIds.RestorePoints) : -1, [tasks.Analyzed ? "5 restore points; the newest is from 3 days ago and stays." : "Measured when you press Analyze (needs administrator)."]),
            (SystemTaskIds.HibernationReduce, Left(SystemTaskIds.HibernationReduce), ["The hibernation file is 12.7 GB (40% of memory). The reduced size keeps Fast Startup and frees about half.", "This PC has no battery, so Hibernate is rarely useful."]),
            (SystemTaskIds.DriverPackages, tasks.Analyzed ? Left(SystemTaskIds.DriverPackages) : -1, [tasks.Analyzed ? "4 older graphics-driver packages; the one in use stays." : "Measured when you press Analyze (needs administrator)."]),
        };
        foreach (var (task, bytes, ev) in sys)
            if (bytes != 0) yield return SystemCatalogue.Create(ctx, task, bytes, false, ev, canElevate);

        yield return SystemCatalogue.Advice(ctx, "storage-sense", "Storage Sense is off", "Windows",
            "Windows can empty the Recycle Bin and remove temporary files on its own, every week or when space runs low.",
            "Nothing is removed until Storage Sense runs; you choose what it may do.", 0,
            ["Storage Sense has never run on this PC."], new ActionSpec(ActionKind.OpenUri, "Turn it on") { Uri = "ms-settings:storagepolicies" });
        yield return SystemCatalogue.Advice(ctx, "wsl.Ubuntu", "Linux (WSL) disk can be compacted", "Ubuntu (WSL)",
            "A WSL disk grows as Linux uses space but does not shrink by itself when files are deleted inside it.",
            "Linux files stay. WSL is shut down while it runs.", 0, ["The disk file takes 48 GB on this PC.", "Compacting returns what Linux no longer uses; how much is only known afterwards."],
            new ActionSpec(ActionKind.CopyCommand, "Copy the commands") { Command = "wsl --shutdown\nwsl --manage Ubuntu --set-sparse true" }, category: "tool-cleanup");
        yield return SystemCatalogue.Advice(ctx, "outlook-ost", "Outlook keeps a big offline copy of your mail", "Microsoft Outlook",
            "Outlook keeps a copy of your mailbox on this PC so it works offline. It is 9.8 GB.",
            "In Outlook: File › Account Settings › your account › Change › \u201cDownload email for the past\u201d: choose 6 months. Older mail stays on the server.", 0,
            ["alex@contoso.com.ost is 9.8 GB."]);
        yield return SystemCatalogue.Advice(ctx, "dotnet-sdk.8.0.404", "An older .NET SDK is installed", "Microsoft .NET SDK 8.0.404",
            "A newer SDK in the same feature band (8.0.416) is installed and replaces it.", "Projects keep building with 8.0.416.", 420 * MB,
            ["8.0.416 is installed."], new ActionSpec(ActionKind.Uninstall, "Uninstall") { Command = "MsiExec.exe /X{00000000-0000-0000-0000-000000000000}" }, category: "unused-app");
        yield return SystemCatalogue.Advice(ctx, "app.acrobat-trial", "Adobe Acrobat (trial)", "Adobe Acrobat (trial)",
            "Windows has no record of you opening it from Start, the taskbar or the desktop in 10 months.", "Uninstall it with its own uninstaller. You can install it again later.",
            1400 * MB, ["Last opened 304 days ago.", "Installed 2 years ago."], new ActionSpec(ActionKind.Uninstall, "Uninstall") { Command = "MsiExec.exe /X{AC76BA86-1033-FFFF-7760-000000000006}" }, category: "unused-app");
        yield return SystemCatalogue.Advice(ctx, "steam.570", "Skyline Racer", "Steam",
            "A game you last played 14 months ago.", "Uninstall from Steam. Your saves stay in Steam Cloud.", 61 * GB,
            ["Last played 14 months ago.", "61 GB on Windows (C:)."], new ActionSpec(ActionKind.OpenUri, "Uninstall in Steam") { Uri = "steam://uninstall/570" }, category: "game");
    }
}

/// <summary>Pretend elevated tasks: a little progress, then the task's pretend size is "freed".</summary>
public sealed class SampleTaskRunner(SampleShell shell) : ISystemTaskRunner
{
    private const long MB = 1L << 20;

    /// <summary>What each pretend task frees (the same numbers the sample's System tab shows).</summary>
    public static readonly IReadOnlyDictionary<string, long> Sizes = new Dictionary<string, long>
    {
        [SystemTaskIds.PreviousWindows] = 21_400 * MB, [SystemTaskIds.WindowsUpdate] = 3_200 * MB, [SystemTaskIds.DeliveryOptimization] = 1_900 * MB,
        [SystemTaskIds.ComponentCleanup] = 2_600 * MB, [SystemTaskIds.MemoryDumps] = 1_100 * MB, [SystemTaskIds.SystemTemp] = 880 * MB,
        [SystemTaskIds.SystemLogs] = 640 * MB, [SystemTaskIds.ErrorReports] = 310 * MB, [SystemTaskIds.RestorePoints] = 9_800 * MB,
        [SystemTaskIds.HibernationReduce] = 6_300 * MB, [SystemTaskIds.DriverPackages] = 1_700 * MB,
    };

    public HashSet<string> Done { get; } = [];
    public bool Analyzed { get; private set; }

    public async Task<TaskResult> RunAsync(string task, IReadOnlyDictionary<string, string> args, IProgress<string> progress, CancellationToken cancel)
    {
        progress.Report("Starting…");
        await Task.Delay(150, cancel).ConfigureAwait(false);
        if (task == SystemTaskIds.Analyze)
        {
            Analyzed = true;
            return new TaskResult { Ok = true, Summary = "Analysed.", Measurements = new() { [SystemTaskIds.ComponentCleanup] = 2_600L << 20, [SystemTaskIds.RestorePoints] = 9_800L << 20, [SystemTaskIds.DriverPackages] = 1_700L << 20 } };
        }
        progress.Report("Working…");
        await Task.Delay(150, cancel).ConfigureAwait(false);
        long freed = Done.Add(task) && Sizes.TryGetValue(task, out var size) ? size : 0;
        shell.SystemFreed(freed);
        return new TaskResult { Ok = true, Summary = "Done (sample).", BytesFreed = freed };
    }
}
