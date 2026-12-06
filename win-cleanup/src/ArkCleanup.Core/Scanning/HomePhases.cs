using System.Collections.Concurrent;
using System.Security.Cryptography;
using ArkCleanup.Catalogue;
using ArkCleanup.Model;
using ArkCleanup.Platform;

namespace ArkCleanup.Scanning;

/// <summary>
/// Phase 6: the user's own folders. Project build output (by name AND a marker beside it), Downloads
/// (installers, archives, disk images, forgotten files), big files, VM disks, AI models, old screen
/// captures, OneDrive files that could be online-only, plus the "what takes the space" totals.
/// AppData is left to the earlier phases; links, cloud placeholders and .git are never entered.
/// </summary>
internal static class HomeWalkPhase
{
    private sealed class Bags
    {
        public readonly ConcurrentDictionary<string, ConcurrentBag<ItemPath>> Screenshots = new(PathUtil.Comparer);
        public readonly ConcurrentDictionary<string, ConcurrentBag<ItemPath>> OnlineOnly = new(PathUtil.Comparer);
    }

    public static void Run(ScanContext ctx)
    {
        ctx.Report("Your folders");
        var f = ctx.Folders;
        var units = new List<(string Path, string Top, int Depth)>();
        var looseFiles = new List<(Entry Entry, string Top)>();
        var roots = new List<string> { f.UserProfile };
        foreach (var known in new[] { f.Downloads, f.Documents, f.Desktop, f.Pictures, f.Videos, f.Music }.Concat(f.CloudRoots).Concat(ctx.Options.ExtraRoots))
            if (Directory.Exists(known) && !roots.Any(r => PathUtil.IsUnder(known, r))) roots.Add(known);

        foreach (var root in roots)
        {
            if (!Directory.Exists(root) || ctx.IsExcluded(root)) continue;
            bool isProfile = PathUtil.Same(root, f.UserProfile);
            foreach (var e in ctx.Walker.List(root))
            {
                if ((e.Attributes & FileAttributes.ReparsePoint) != 0 && ctx.Walker.IsLink(e)) continue;
                string top = isProfile ? e.Name : Path.GetFileName(root);
                if (e.IsDirectory)
                {
                    if (isProfile && Names.HomeSkipTop.Contains(e.Name)) continue;
                    if (Names.NeverEnter.Contains(e.Name) || ctx.IsExcluded(e.Path) || ctx.IsClaimed(e.Path)) continue;
                    units.Add((e.Path, top, 1));
                }
                else looseFiles.Add((e, isProfile ? "(files in your user folder)" : top));
            }
        }

        var bags = new Bags();
        var shotRoots = Names.ScreenshotFolders.Select(s => KnownFolders.Join(f.UserProfile, s))
            .Concat([Path.Combine(f.Pictures, "Screenshots"), Path.Combine(f.Videos, "Captures")])
            .Distinct(PathUtil.Comparer).ToArray();
        foreach (var (e, top) in looseFiles) File(ctx, bags, shotRoots, e, top);
        Parallel.ForEach(units, new ParallelOptions { MaxDegreeOfParallelism = ctx.Options.Workers, CancellationToken = ctx.Cancel },
            u => Visit(ctx, bags, shotRoots, u.Path, u.Top, u.Depth));

        foreach (var (folder, items) in bags.Screenshots.OrderBy(k => k.Key, PathUtil.Comparer))
        {
            var list = items.OrderBy(i => i.Path, PathUtil.Comparer).ToList();
            ctx.AddFiles("home.screenshots", "screenshots", list, detail: folder, id: ScanContext.MakeId("home.screenshots", folder),
                evidence: [$"{list.Count:N0} captures older than {ctx.Options.ScreenshotDays} days."], minBytes: 10L << 20);
        }
        foreach (var (group, items) in bags.OnlineOnly.OrderBy(k => k.Key, PathUtil.Comparer))
        {
            var list = items.OrderByDescending(i => i.Bytes).ThenBy(i => i.Path, PathUtil.Comparer).ToList();
            ctx.AddFiles("home.online-only", "online-only", list, owner: "OneDrive", detail: group, id: ScanContext.MakeId("home.online-only", group),
                evidence: [$"{list.Count:N0} files of at least {list.Min(i => i.Bytes) >> 20:N0} MB, unchanged for {ctx.Options.OnlineOnlyIdleDays}+ days.", "None of them is set to “Always keep on this device”."],
                action: new ActionSpec(ActionKind.OnlineOnly, "Free up space"), minBytes: ctx.Options.OnlineOnlyMinBytes);
        }
    }

    /// <summary>Windows' own folders are never walked, even when someone adds a whole drive as an extra folder.</summary>
    private static bool IsSystemFolder(ScanContext ctx, string path)
    {
        var f = ctx.Folders;
        foreach (var sys in new[] { f.Windows, f.ProgramFiles, f.ProgramFilesX86, f.ProgramData, f.LocalAppData, f.RoamingAppData, f.LocalLow })
            if (PathUtil.IsUnder(path, sys)) return true;
        return false;
    }

    private static void Visit(ScanContext ctx, Bags bags, string[] shotRoots, string dir, string top, int depth)
    {
        ctx.Cancel.ThrowIfCancellationRequested();
        if (IsSystemFolder(ctx, dir)) return;
        var entries = ctx.Walker.List(dir, out bool denied);
        if (denied) Interlocked.Increment(ref ctx.FoldersDeniedCount);
        HashSet<string>? siblings = null;
        foreach (var e in entries)
        {
            if ((e.Attributes & FileAttributes.ReparsePoint) != 0 && ctx.Walker.IsLink(e)) continue;
            if (!e.IsDirectory) { File(ctx, bags, shotRoots, e, top); continue; }
            if (Names.NeverEnter.Contains(e.Name) || ctx.IsExcluded(e.Path) || ctx.IsClaimed(e.Path)) continue;
            siblings ??= entries.Where(x => !x.IsDirectory).Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var art = Artifact(e, siblings);
            if (art is not null)
            {
                var m = ctx.Walker.MeasureDir(e.Path, null);
                ctx.CountTop(top, m.Bytes);
                ctx.CountKind("Code & projects", m.Bytes);
                Interlocked.Add(ref ctx.FilesSeenCount, m.Files);
                var markerTime = MarkerTime(dir, entries, art);
                var lastWork = markerTime > m.Newest ? markerTime : m.Newest;
                int idle = ctx.AgeDays(lastWork);
                string evidence = idle < ctx.Options.ActiveProjectDays
                    ? $"You worked on this project {KnownLocationsPhase.Plural(idle, "day")} ago; it will need to be rebuilt."
                    : $"Project untouched for {KnownLocationsPhase.Plural(idle, "day")}.";
                string marker = art.MarkerInside ? $"{e.Name}{Path.DirectorySeparatorChar}{art.Markers[0]}" : art.Markers.FirstOrDefault(mk => siblings.Any(s => PathUtil.Like(s, mk))) ?? art.Markers[0];
                ctx.AddFiles("home.artifact." + art.Name.TrimStart('.').ToLowerInvariant(), "dev-artifact",
                    [new ItemPath(e.Path, m.Bytes, m.Files, true, lastWork)], owner: Owners.ProjectOf(e.Path),
                    after: $"Recreate it with: {art.Restore}.", evidence: [evidence, $"Recognised by {marker} next to it."], minBytes: 1L << 20, sizeIsEstimate: m.Partial);
                continue;
            }
            if (depth < ctx.Options.HomeMaxDepth) Visit(ctx, bags, shotRoots, e.Path, top, depth + 1);
        }
    }

    internal static ArtifactRule? Artifact(Entry dir, HashSet<string> siblingFiles)
    {
        foreach (var rule in Names.Artifacts)
        {
            if (!rule.Name.Equals(dir.Name, StringComparison.OrdinalIgnoreCase)) continue;
            if (rule.MarkerInside)
            {
                if (rule.Markers.Any(m => System.IO.File.Exists(Path.Combine(dir.Path, m)))) return rule;
                continue;
            }
            foreach (var marker in rule.Markers)
            {
                if (marker == "*" ? siblingFiles.Count > 0 : siblingFiles.Any(s => PathUtil.Like(s, marker))) return rule;
                // Unity / Unreal markers can be folders ("ProjectSettings")
                if (!marker.Contains('*', StringComparison.Ordinal) && Directory.Exists(Path.Combine(Path.GetDirectoryName(dir.Path)!, marker))) return rule;
            }
        }
        return null;
    }

    private static DateTimeOffset MarkerTime(string dir, List<Entry> entries, ArtifactRule art)
    {
        var t = DateTimeOffset.MinValue;
        foreach (var e in entries)
            if (!e.IsDirectory && art.Markers.Any(m => m != "*" && PathUtil.Like(e.Name, m)) && e.LastWrite > t) t = e.LastWrite;
        return t;
    }

    private static string KindOf(string ext) =>
        Names.MediaExtensions.Contains(ext) ? (IsAudio(ext) ? "Music & audio" : "Videos") :
        ext.ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".heic" or ".gif" or ".bmp" or ".tif" or ".tiff" or ".raw" or ".cr2" or ".nef" or ".arw" or ".dng" or ".webp" or ".psd" ? "Pictures" :
        ext.ToLowerInvariant() is ".pdf" or ".docx" or ".doc" or ".xlsx" or ".xls" or ".pptx" or ".ppt" or ".txt" or ".md" or ".odt" or ".rtf" or ".csv" or ".one" ? "Documents" :
        Names.ArchiveExtensions.Contains(ext) ? "Archives" :
        Names.InstallerExtensions.Contains(ext) ? "Installers" :
        Names.DiskImageExtensions.Contains(ext) ? "Disk images" :
        Names.VmExtensions.Contains(ext) ? "Virtual machines" :
        Names.ModelExtensions.Contains(ext) ? "AI models" : "Other";

    private static bool IsAudio(string ext) => ext.ToLowerInvariant() is ".mp3" or ".wav" or ".flac" or ".m4a" or ".aac" or ".ogg" or ".wma" or ".aiff";

    private static void File(ScanContext ctx, Bags bags, string[] shotRoots, Entry e, string top)
    {
        Interlocked.Increment(ref ctx.FilesSeenCount);
        if (ctx.Facts.IsCloudPlaceholder(e.Attributes)) return;
        long size = ctx.Walker.SizeOf(e);
        string ext = Path.GetExtension(e.Name);
        ctx.CountTop(top, size);
        ctx.CountKind(KindOf(ext), size);
        if (Names.SensitiveExtensions.Contains(ext) || Names.SensitiveFileNames.Contains(e.Name)) return;
        if ((e.Attributes & FileAttributes.System) != 0) return;

        var f = ctx.Folders;
        int age = ctx.AgeDays(e.LastWrite);
        var item = new ItemPath(e.Path, size, 1, false, e.LastWrite) { Length = e.Length };
        bool inDownloads = PathUtil.IsUnder(e.Path, f.Downloads, allowSame: false);
        string? cloud = f.CloudRoots.FirstOrDefault(c => PathUtil.IsUnder(e.Path, c, allowSame: false));
        bool claimed = false;

        // A OneDrive file that is also in the cloud: "keep it online only" frees the space without deleting anything,
        // which is always the better suggestion than removing it (removing a synced file removes it from every device).
        if (cloud is not null && !ctx.Facts.IsPinned(e.Attributes) && size >= ctx.Options.OnlineOnlyMinBytes && age >= ctx.Options.OnlineOnlyIdleDays)
        {
            var segs = PathUtil.Segments(PathUtil.Relative(cloud, e.Path));
            string group = segs.Length > 1 ? Path.Combine(cloud, segs[0]) : cloud;
            bags.OnlineOnly.GetOrAdd(group, _ => []).Add(item);
            return;
        }

        if (inDownloads)
        {
            if (Names.InstallerExtensions.Contains(ext) && age >= ctx.Options.InstallerMinAgeDays)
                claimed = ctx.AddFiles("home.downloads.installer", "installer", [item], owner: "Downloads", evidence: InstallerEvidence(ctx, e.Name, age), minBytes: 1L << 20) is not null;
            else if (Names.ArchiveExtensions.Contains(ext) && age >= ctx.Options.ArchiveMinAgeDays)
                claimed = ctx.AddFiles("home.downloads.archive", "archive", [item], owner: "Downloads", evidence: ArchiveEvidence(e, age), minBytes: 1L << 20) is not null;
            else if (Names.DiskImageExtensions.Contains(ext) && age >= ctx.Options.DiskImageMinAgeDays)
                claimed = ctx.AddFiles("home.downloads.disk-image", "disk-image", [item], owner: "Downloads", evidence: [$"Downloaded {KnownLocationsPhase.Plural(age, "day")} ago."], minBytes: 1L << 20) is not null;
            else if (age >= ctx.Options.StaleDays && size >= 10L << 20)
                claimed = ctx.AddFiles("home.downloads.stale", "stale-download", [item], owner: "Downloads", evidence: [$"Not changed for {KnownLocationsPhase.Plural(age, "day")}."], minBytes: 10L << 20) is not null;
        }
        if (!claimed)
        {
            if (Names.VmExtensions.Contains(ext) && size >= 256L << 20)
                claimed = ctx.AddFiles("home.vm-image", "vm-image", [item], evidence: [$"Last changed {KnownLocationsPhase.Plural(age, "day")} ago."], minBytes: 256L << 20) is not null;
            else if (Names.ModelExtensions.Contains(ext) && size >= 100L << 20)
                claimed = ctx.AddFiles("home.ml-model", "ml-models", [item], evidence: [$"Last changed {KnownLocationsPhase.Plural(age, "day")} ago."], minBytes: 100L << 20) is not null;
            else if (size >= ctx.Options.LargeFileBytes)
                claimed = ctx.AddFiles(Names.MediaExtensions.Contains(ext) ? "home.large-media" : "home.large-file", Names.MediaExtensions.Contains(ext) ? "large-media" : "large-file",
                    [item], evidence: [$"Last changed {KnownLocationsPhase.Plural(age, "day")} ago."], minBytes: ctx.Options.LargeFileBytes) is not null;
        }
        if (!claimed && age >= ctx.Options.ScreenshotDays)
        {
            string? shots = shotRoots.FirstOrDefault(r => PathUtil.IsUnder(e.Path, r, allowSame: false));
            if (shots is not null) { bags.Screenshots.GetOrAdd(shots, _ => []).Add(item); claimed = true; }
        }
        if (cloud is null && size >= ctx.Options.DuplicateMinBytes && e.Length <= ctx.Options.DuplicateMaxBytes)
            ctx.DuplicateCandidates.Add(e);
    }

    private static readonly HashSet<string> NoiseTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "setup", "installer", "install", "x64", "x86", "arm64", "amd64", "win", "win64", "win32", "windows", "full", "latest", "stable",
        "release", "user", "system", "offline", "online", "web", "msi", "exe", "the", "for", "and", "client", "desktop",
    };

    /// <summary>Evidence that an installer was already used: an installed app whose name contains the installer's main word.</summary>
    internal static List<string> InstallerEvidence(ScanContext ctx, string fileName, int age)
    {
        var ev = new List<string> { $"Downloaded {KnownLocationsPhase.Plural(age, "day")} ago." };
        var tokens = Tokens(Path.GetFileNameWithoutExtension(fileName));
        foreach (var app in ctx.InstalledApps)
        {
            if (tokens.Any(t => app.Contains(t, StringComparison.OrdinalIgnoreCase)))
            {
                ev.Add($"“{app}” is installed on this PC.");
                break;
            }
        }
        return ev;
    }

    internal static List<string> Tokens(string stem)
    {
        var list = new List<string>();
        foreach (var raw in stem.Split([' ', '-', '_', '.', '(', ')', '[', ']', '+'], StringSplitOptions.RemoveEmptyEntries))
        {
            string letters = new(raw.TakeWhile(char.IsLetter).ToArray());
            // CamelCase names: "ZoomInstallerFull" → Zoom, Installer, Full; "VSCodeUserSetup" → VSCode, User, Setup
            int start = 0;
            for (int i = 1; i <= letters.Length; i++)
            {
                if (i < letters.Length && !(char.IsUpper(letters[i]) && char.IsLower(letters[i - 1]))) continue;
                string word = letters[start..i];
                start = i;
                if (word.Length >= 4 && !NoiseTokens.Contains(word)) list.Add(word);
            }
        }
        return list;
    }

    private static List<string> ArchiveEvidence(Entry e, int age)
    {
        var ev = new List<string> { $"Downloaded {KnownLocationsPhase.Plural(age, "day")} ago." };
        string stem = Path.GetFileNameWithoutExtension(e.Name);
        if (stem.EndsWith(".tar", StringComparison.OrdinalIgnoreCase)) stem = stem[..^4];
        string? dir = Path.GetDirectoryName(e.Path);
        if (dir is not null && Directory.Exists(Path.Combine(dir, stem))) ev.Add($"Already unpacked into “{stem}” next to it.");
        return ev;
    }
}

/// <summary>Phase 7: byte-identical copies. Same size → same first and last 64 KB → same SHA-256 of everything.</summary>
internal static class DuplicatesPhase
{
    private const int Edge = 64 * 1024;

    public static void Run(ScanContext ctx)
    {
        if (!ctx.Options.IncludeDuplicates || ctx.Options.Policy.IsDisabled("home.duplicate", "duplicate")) return;
        ctx.Report("Duplicate copies");
        var bySize = ctx.DuplicateCandidates
            .GroupBy(e => e.Length)
            .Where(g => g.Count() > 1)
            .OrderByDescending(g => g.Key)
            .Select(g => g.OrderBy(e => e.Path, PathUtil.Comparer).ToList())
            .ToList();
        var groups = new ConcurrentBag<List<Entry>>();
        Parallel.ForEach(bySize, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, ctx.Options.Workers), CancellationToken = ctx.Cancel }, sameSize =>
        {
            foreach (var edge in sameSize.GroupBy(e => Hash(e.Path, edgesOnly: true)).Where(g => g.Key is not null && g.Count() > 1))
                foreach (var full in edge.GroupBy(e => Hash(e.Path, edgesOnly: false)).Where(g => g.Key is not null && g.Count() > 1))
                {
                    // Hard links are one file under two names, not two copies.
                    var distinct = full.GroupBy(e => ctx.Facts.HardLinkIdentity(e.Path) ?? e.Path, PathUtil.Comparer).Select(g => g.First()).ToList();
                    if (distinct.Count > 1) groups.Add(distinct);
                }
        });

        foreach (var group in groups.OrderByDescending(g => g[0].Length).ThenBy(g => g[0].Path, PathUtil.Comparer))
        {
            var keep = Keeper(ctx, group);
            foreach (var e in group.Where(x => !PathUtil.Same(x.Path, keep.Path)))
            {
                var item = new ItemPath(e.Path, ctx.Walker.SizeOf(e), 1, false, e.LastWrite) { Length = e.Length };
                ctx.AddFiles("home.duplicate", "duplicate", [item], twin: keep.Path,
                    evidence: [$"Same bytes as {keep.Path}, which stays.", group.Count > 2 ? $"{group.Count} copies in all." : ""], minBytes: 1);
            }
        }
    }

    /// <summary>The copy that stays: one in your own folders over Downloads or Desktop, then the oldest, then the shortest path.</summary>
    internal static Entry Keeper(ScanContext ctx, List<Entry> group)
    {
        var f = ctx.Folders;
        int Rank(Entry e) =>
            PathUtil.IsUnder(e.Path, f.Downloads) ? 3 :
            PathUtil.IsUnder(e.Path, f.Desktop) ? 2 :
            new[] { f.Documents, f.Pictures, f.Videos, f.Music }.Any(r => PathUtil.IsUnder(e.Path, r)) ? 0 : 1;
        return group.OrderBy(Rank).ThenBy(e => e.Created).ThenBy(e => e.Path.Length).ThenBy(e => e.Path, PathUtil.Comparer).First();
    }

    internal static string? Hash(string path, bool edgesOnly)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
            if (!edgesOnly || fs.Length <= 2 * Edge) return Convert.ToHexString(SHA256.HashData(fs));
            var buffer = new byte[2 * Edge];
            fs.ReadExactly(buffer, 0, Edge);
            fs.Seek(-Edge, SeekOrigin.End);
            fs.ReadExactly(buffer, Edge, Edge);
            return Convert.ToHexString(SHA256.HashData(buffer));
        }
        catch (Exception) { return null; }
    }
}
