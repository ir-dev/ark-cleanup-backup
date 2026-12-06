using System.Text.Json;
using System.Text.RegularExpressions;
using ArkCleanup.Model;
using ArkCleanup.Platform;

namespace ArkCleanup.Scanning;

/// <summary>Phase 3: code editors. Superseded extension versions, data of deleted project folders, old IDE versions.</summary>
internal static partial class EditorsPhase
{
    private static readonly (string Owner, string DotFolder, string Roaming)[] VsCodeFamily =
    [
        ("Visual Studio Code", ".vscode", "Code"),
        ("Visual Studio Code Insiders", ".vscode-insiders", "Code - Insiders"),
        ("Cursor", ".cursor", "Cursor"),
        ("Windsurf", ".windsurf", "Windsurf"),
        ("VSCodium", ".vscode-oss", "VSCodium"),
    ];

    public static void Run(ScanContext ctx)
    {
        ctx.Report("Code editors");
        foreach (var (owner, dot, roaming) in VsCodeFamily)
        {
            OldExtensions(ctx, owner, Path.Combine(ctx.Folders.UserProfile, dot, "extensions"));
            OrphanedWorkspaces(ctx, owner, KnownFolders.Join(ctx.Folders.RoamingAppData, $@"{roaming}\User\workspaceStorage"));
            OldCachedData(ctx, owner, KnownFolders.Join(ctx.Folders.RoamingAppData, $@"{roaming}\CachedData"));
        }
        JetBrains(ctx, Path.Combine(ctx.Folders.LocalAppData, "JetBrains"), Path.Combine(ctx.Folders.RoamingAppData, "JetBrains"), "JetBrains");
        JetBrains(ctx, Path.Combine(ctx.Folders.LocalAppData, "Google"), Path.Combine(ctx.Folders.RoamingAppData, "Google"), "Android Studio", onlyPrefix: "AndroidStudio");
    }

    // ---------------- VS Code family ----------------

    [GeneratedRegex(@"-(win32|linux|darwin|alpine|web|universal)(-[a-z0-9]+)?$", RegexOptions.IgnoreCase)]
    private static partial Regex PlatformSuffix();

    /// <summary>"ms-python.python-2026.10.0-win32-x64" → ("ms-python.python", 2026.10.0, "-win32-x64").</summary>
    internal static (string Id, Version Version, string Platform)? ParseExtension(string folder)
    {
        string name = folder, platform = "";
        var m = PlatformSuffix().Match(name);
        if (m.Success) { platform = m.Value.ToLowerInvariant(); name = name[..m.Index]; }
        for (int i = name.Length - 1; i > 0; i--)
        {
            if (name[i] != '-' || i + 1 >= name.Length || !char.IsDigit(name[i + 1])) continue;
            var v = ParseVersion(name[(i + 1)..]);
            if (v is null) return null;
            string id = name[..i];
            return id.Contains('.', StringComparison.Ordinal) ? (id.ToLowerInvariant(), v, platform) : null;
        }
        return null;
    }

    internal static Version? ParseVersion(string s)
    {
        var parts = new List<int>();
        foreach (var piece in s.Split('.'))
        {
            int n = 0, used = 0;
            while (used < piece.Length && char.IsDigit(piece[used])) { n = n * 10 + (piece[used] - '0'); used++; if (n > 1_000_000) return null; }
            if (used == 0) break;
            parts.Add(n);
            if (used < piece.Length) break;          // "1.2.3-beta": stop at the first non-numeric part
            if (parts.Count == 4) break;
        }
        while (parts.Count < 2) parts.Add(0);
        return parts.Count switch
        {
            2 => new Version(parts[0], parts[1]),
            3 => new Version(parts[0], parts[1], parts[2]),
            _ => new Version(parts[0], parts[1], parts[2], parts[3]),
        };
    }

    private static void OldExtensions(ScanContext ctx, string owner, string extDir)
    {
        if (!Directory.Exists(extDir) || ctx.IsExcluded(extDir)) return;
        var entries = ctx.Walker.List(extDir).Where(e => e.IsDirectory && !ctx.Walker.IsLink(e)).ToList();
        var obsolete = ReadObsolete(Path.Combine(extDir, ".obsolete"));
        var parsed = entries.Select(e => (Entry: e, P: ParseExtension(e.Name))).Where(x => x.P is not null).ToList();
        var candidates = new List<(Entry Entry, string Why)>();
        foreach (var group in parsed.GroupBy(x => x.P!.Value.Id + x.P!.Value.Platform, StringComparer.OrdinalIgnoreCase))
        {
            var ordered = group.OrderByDescending(x => x.P!.Value.Version).ToList();
            foreach (var old in ordered.Skip(1))
                candidates.Add((old.Entry, $"Version {ordered[0].P!.Value.Version} of {group.First().P!.Value.Id} is installed next to it."));
        }
        foreach (var e in entries)
            if (obsolete.Contains(e.Name) && candidates.All(c => !PathUtil.Same(c.Entry.Path, e.Path)))
                candidates.Add((e, $"{owner} marked it as no longer used."));
        var measures = ctx.MeasureAll(candidates.Select(c => c.Entry.Path).ToList());
        for (int i = 0; i < candidates.Count; i++)
            ctx.AddFiles("editor.old-extension", "old-ext-version", [ScanContext.Item(candidates[i].Entry.Path, measures[i], true)], owner: owner,
                evidence: [candidates[i].Why], processes: [], minBytes: 64 << 10);
    }

    private static HashSet<string> ReadObsolete(string file)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(file)) return set;
            using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
                foreach (var p in doc.RootElement.EnumerateObject())
                    if (p.Value.ValueKind == JsonValueKind.True) set.Add(p.Name);
        }
        catch (Exception) { }
        return set;
    }

    private static void OrphanedWorkspaces(ScanContext ctx, string owner, string storage)
    {
        if (!Directory.Exists(storage) || ctx.IsExcluded(storage)) return;
        ctx.Claim(storage);
        var orphans = new List<(string Dir, string Folder)>();
        foreach (var e in ctx.Walker.List(storage).Where(e => e.IsDirectory && !ctx.Walker.IsLink(e)))
        {
            string? folder = WorkspaceFolder(Path.Combine(e.Path, "workspace.json"));
            if (folder is null) continue;
            if (IsDefinitelyGone(folder)) orphans.Add((e.Path, folder));
        }
        var measures = ctx.MeasureAll(orphans.Select(o => o.Dir).ToList());
        var items = new List<ItemPath>();
        var evidence = new List<string>();
        for (int i = 0; i < orphans.Count; i++)
        {
            if (measures[i].Bytes == 0) continue;
            items.Add(ScanContext.Item(orphans[i].Dir, measures[i], true));
            if (evidence.Count < 5) evidence.Add($"{orphans[i].Folder} no longer exists.");
        }
        if (items.Count > 5) evidence.Add($"… and {items.Count - 5:N0} more.");
        ctx.AddFiles("editor.orphaned-workspace", "orphaned-data", items, owner: owner, evidence: evidence, detail: storage, minBytes: 256 << 10,
            id: ScanContext.MakeId("editor.orphaned-workspace", storage));
    }

    /// <summary>The local folder a VS Code workspace.json points at, or null for remote or unreadable ones.</summary>
    internal static string? WorkspaceFolder(string workspaceJson)
    {
        try
        {
            if (!File.Exists(workspaceJson)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllBytes(workspaceJson));
            string? uri = null;
            if (doc.RootElement.TryGetProperty("folder", out var f) && f.ValueKind == JsonValueKind.String) uri = f.GetString();
            else if (doc.RootElement.TryGetProperty("workspace", out var w) && w.ValueKind == JsonValueKind.String) uri = w.GetString();
            return uri is null ? null : FileUriToPath(uri);
        }
        catch (Exception) { return null; }
    }

    /// <summary>file:///c%3A/Users/x → c:\Users\x. Remote, UNC and other schemes → null (never judged).</summary>
    internal static string? FileUriToPath(string uri)
    {
        if (!uri.StartsWith("file:///", StringComparison.OrdinalIgnoreCase)) return null;
        string rest = Uri.UnescapeDataString(uri["file://".Length..]);
        if (rest.Length >= 3 && rest[0] == '/' && char.IsLetter(rest[1]) && rest[2] == ':')
            return char.ToUpperInvariant(rest[1]) + rest[2..].Replace('/', '\\');
        return Path.DirectorySeparatorChar == '/' ? rest : null;     // POSIX path (tests, WSL-less Linux); never guessed on Windows
    }

    /// <summary>Gone for sure: the drive or volume is present but the folder is not. An unplugged drive is never "gone".</summary>
    internal static bool IsDefinitelyGone(string folder)
    {
        try
        {
            string? root = Path.GetPathRoot(folder);
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal) || !Directory.Exists(root)) return false;
            return !Directory.Exists(folder) && !File.Exists(folder);
        }
        catch (Exception) { return false; }
    }

    private static void OldCachedData(ScanContext ctx, string owner, string cachedData)
    {
        if (!Directory.Exists(cachedData) || ctx.IsExcluded(cachedData)) return;
        ctx.Claim(cachedData);
        var dirs = ctx.Walker.List(cachedData).Where(e => e.IsDirectory && !ctx.Walker.IsLink(e)).ToList();
        if (dirs.Count < 2) return;
        var measures = ctx.MeasureAll(dirs.Select(d => d.Path).ToList());
        int newest = 0;
        for (int i = 1; i < dirs.Count; i++)
            if (Later(measures[i], dirs[i]) > Later(measures[newest], dirs[newest])) newest = i;
        for (int i = 0; i < dirs.Count; i++)
        {
            if (i == newest) continue;
            ctx.AddFiles("editor.old-cacheddata", "old-app-version", [ScanContext.Item(dirs[i].Path, measures[i], true)], owner: owner,
                what: "Prepared code of an earlier version of the editor.", evidence: [$"The version in use keeps its own copy ({dirs[newest].Name[..Math.Min(8, dirs[newest].Name.Length)]}…)."],
                minBytes: 1L << 20);
        }
    }

    private static DateTimeOffset Later(Measure m, Entry e) => m.Newest > e.Touched ? m.Newest : e.Touched;

    // ---------------- JetBrains / Android Studio ----------------

    [GeneratedRegex(@"^(?<prod>[A-Za-z][A-Za-z\-]*?)(?<ver>\d{4}\.\d+(\.\d+)?)$")]
    private static partial Regex IdeFolder();

    internal static (string Product, Version Version)? ParseIdeFolder(string name)
    {
        var m = IdeFolder().Match(name);
        if (!m.Success) return null;
        var v = ParseVersion(m.Groups["ver"].Value);
        return v is null ? null : (m.Groups["prod"].Value, v);
    }

    private static void JetBrains(ScanContext ctx, string local, string roaming, string vendor, string? onlyPrefix = null)
    {
        foreach (var (root, isLocal) in new[] { (local, true), (roaming, false) })
        {
            if (!Directory.Exists(root) || ctx.IsExcluded(root)) continue;
            var ides = ctx.Walker.List(root)
                .Where(e => e.IsDirectory && !ctx.Walker.IsLink(e))
                .Select(e => (Entry: e, P: ParseIdeFolder(e.Name)))
                .Where(x => x.P is not null && (onlyPrefix is null || x.P.Value.Product.StartsWith(onlyPrefix, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            foreach (var group in ides.GroupBy(x => x.P!.Value.Product, StringComparer.OrdinalIgnoreCase))
            {
                var ordered = group.OrderByDescending(x => x.P!.Value.Version).ToList();
                var current = ordered[0];
                string product = Pretty(group.Key);
                foreach (var x in ordered) ctx.Claim(x.Entry.Path);
                if (isLocal)
                {
                    foreach (var sub in new[] { "caches", "index" })
                    {
                        string p = Path.Combine(current.Entry.Path, sub);
                        if (!Directory.Exists(p)) continue;
                        var m = ctx.Walker.MeasurePath(p);
                        ctx.AddFiles("editor.ide-index", "ide-index", [ScanContext.Item(p, m, true, RemoveMode.Contents)], owner: $"{product} {current.P!.Value.Version}",
                            processes: IdeProcesses, minBytes: 50L << 20, evidence: ["Close the editor first; it uses these files while open."]);
                    }
                    string log = Path.Combine(current.Entry.Path, "log");
                    if (Directory.Exists(log))
                    {
                        var m = ctx.Walker.MeasurePath(log);
                        ctx.AddFiles("editor.ide-logs", "logs", [ScanContext.Item(log, m, true, RemoveMode.Contents)], owner: $"{product} {current.P!.Value.Version}", minBytes: 1L << 20);
                    }
                }
                var olds = ordered.Skip(1).ToList();
                var measures = ctx.MeasureAll(olds.Select(o => o.Entry.Path).ToList());
                for (int i = 0; i < olds.Count; i++)
                {
                    var (entry, p) = olds[i];
                    var lastChange = measures[i].Files > 0 ? measures[i].Newest : entry.LastWrite;
                    int idle = ctx.AgeDays(lastChange);
                    if (idle < 14) continue;          // still in use while someone migrates
                    var evidence = new[] { $"{product} {current.P!.Value.Version} is the version in use.", $"Nothing in it changed for {KnownLocationsPhase.Plural(idle, "day")}." };
                    if (isLocal)
                        ctx.AddFiles("editor.ide-old-local", "old-app-version", [ScanContext.Item(entry.Path, measures[i], true)], owner: $"{product} {p!.Value.Version}",
                            what: $"Caches, indexes and logs of {product} {p!.Value.Version}.", evidence: evidence, minBytes: 1L << 20);
                    else
                        ctx.AddFiles("editor.ide-old-settings", "app-leftover", [ScanContext.Item(entry.Path, measures[i], true)], owner: $"{product} {p!.Value.Version}",
                            what: $"Settings of {product} {p!.Value.Version}. The newer version copied them when it first started.", evidence: evidence, minBytes: 1L << 20);
                }
            }
        }
    }

    private static readonly string[] IdeProcesses = ["idea64", "rider64", "pycharm64", "webstorm64", "clion64", "goland64", "datagrip64", "phpstorm64", "rubymine64", "studio64", "fleet"];

    private static string Pretty(string product) => product switch
    {
        "IntelliJIdea" => "IntelliJ IDEA Ultimate",
        "IdeaIC" => "IntelliJ IDEA Community",
        "PyCharmCE" => "PyCharm Community",
        "AndroidStudio" => "Android Studio",
        _ => product,
    };
}

/// <summary>Phase 4: leftovers of apps that were removed or replaced, and updater packages kept after updating.</summary>
internal static class LeftoversPhase
{
    public static void Run(ScanContext ctx)
    {
        ctx.Report("App leftovers");
        ClassicTeams(ctx);
        Squirrel(ctx);
    }

    private static void ClassicTeams(ScanContext ctx)
    {
        string roaming = KnownFolders.Join(ctx.Folders.RoamingAppData, @"Microsoft\Teams");
        string local = KnownFolders.Join(ctx.Folders.LocalAppData, @"Microsoft\Teams");
        bool installed = File.Exists(Path.Combine(local, "Update.exe")) || File.Exists(KnownFolders.Join(local, @"current\Teams.exe"));
        if (installed) return;
        var paths = new[] { roaming, local }.Where(Directory.Exists).Where(p => !ctx.IsExcluded(p)).ToList();
        if (paths.Count == 0) return;
        var measures = ctx.MeasureAll(paths);
        var items = paths.Select((p, i) => ScanContext.Item(p, measures[i], true)).Where(i => i.Bytes > 0).ToList();
        foreach (var p in paths) ctx.Claim(p);
        ctx.AddFiles("leftover.teams-classic", "app-leftover", items, owner: "Microsoft Teams (classic)",
            what: "Data of classic Microsoft Teams, which is no longer installed. Microsoft replaced it with the new Teams app.",
            evidence: ["Classic Teams' program (Update.exe) is not on this PC."], processes: ["Teams"], minBytes: 1L << 20,
            id: ScanContext.MakeId("leftover.teams-classic", roaming));
    }

    /// <summary>Squirrel-updated apps (Slack, Discord, GitHub Desktop, …) keep every update package; only the newest full one is needed.</summary>
    private static void Squirrel(ScanContext ctx)
    {
        foreach (var app in ctx.Walker.List(ctx.Folders.LocalAppData).Where(e => e.IsDirectory && !ctx.Walker.IsLink(e)))
        {
            string packages = Path.Combine(app.Path, "packages");
            if (!File.Exists(Path.Combine(app.Path, "Update.exe")) || !File.Exists(Path.Combine(packages, "RELEASES"))) continue;
            if (ctx.IsExcluded(packages)) continue;
            var nupkgs = ctx.Walker.List(packages).Where(e => !e.IsDirectory && e.Name.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase)).ToList();
            var full = nupkgs.Where(e => e.Name.EndsWith("-full.nupkg", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(e => SquirrelVersion(e.Name)).ThenByDescending(e => e.LastWrite).FirstOrDefault();
            if (full.Path is null) continue;
            var olds = nupkgs.Where(e => !PathUtil.Same(e.Path, full.Path)).ToList();
            if (olds.Count == 0) continue;
            var items = olds.Select(e => new ItemPath(e.Path, ctx.Walker.SizeOf(e), 1, false, e.LastWrite) { Length = e.Length }).ToList();
            string owner = ctx.OwnerOf(app.Path);
            ctx.AddFiles("leftover.squirrel", "updater-leftover", items, owner: owner,
                what: "Update packages the app's updater keeps after installing them.",
                evidence: [$"The newest full package, {full.Name}, stays so future updates keep working."], detail: packages, minBytes: 1L << 20,
                id: ScanContext.MakeId("leftover.squirrel", packages));
        }
    }

    internal static Version SquirrelVersion(string fileName)
    {
        // "Slack-4.41.105-full.nupkg" → 4.41.105
        string stem = fileName[..^".nupkg".Length];
        foreach (var suffix in new[] { "-full", "-delta" })
            if (stem.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) stem = stem[..^suffix.Length];
        int dash = stem.LastIndexOf('-');
        return (dash >= 0 ? EditorsPhase.ParseVersion(stem[(dash + 1)..]) : null) ?? new Version(0, 0);
    }
}
