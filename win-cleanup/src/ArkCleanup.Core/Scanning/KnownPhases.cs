using System.Text.Json;
using ArkCleanup.Catalogue;
using ArkCleanup.Model;
using ArkCleanup.Platform;

namespace ArkCleanup.Scanning;

/// <summary>Phase 1: the catalogue of known locations (Catalogue/LocationRules.cs).</summary>
internal static class KnownLocationsPhase
{
    private sealed record Job(LocationRule Rule, string Path, string? Group);

    public static void Run(ScanContext ctx)
    {
        ctx.Report("Known places");
        var jobs = new List<Job>();
        foreach (var rule in LocationRules.All)
        {
            ctx.Cancel.ThrowIfCancellationRequested();
            if (ctx.Options.Policy.IsDisabled(rule.Id, rule.Category)) continue;
            if (Categories.Get(rule.Category).Tier > ctx.Options.MaxTier) continue;
            string? basePath = ctx.Folders.Base(rule.Root, rule.AppRoot);
            if (basePath is null || !Directory.Exists(basePath)) continue;
            foreach (var match in ctx.Walker.Expand(basePath, rule.Pattern))
            {
                if (ctx.IsExcluded(match)) continue;
                ctx.Claim(match);
                switch (rule.Mode)
                {
                    case RuleMode.Whole:
                    case RuleMode.Contents:
                        jobs.Add(new Job(rule, match, null));
                        break;
                    case RuleMode.Children:
                    case RuleMode.Aged:
                        foreach (var child in ctx.Walker.List(match))
                        {
                            if (ctx.Walker.IsLink(child)) continue;
                            jobs.Add(new Job(rule, child.Path, match));
                        }
                        break;
                }
            }
        }

        var measures = ctx.MeasureAll(jobs.Select(j => j.Path).ToList());
        var aged = new Dictionary<string, (LocationRule Rule, List<ItemPath> Items, bool Partial)>(PathUtil.Comparer);
        for (int i = 0; i < jobs.Count; i++)
        {
            var (rule, path, group) = jobs[i];
            var m = measures[i];
            bool isDir = Directory.Exists(path);
            switch (rule.Mode)
            {
                case RuleMode.Whole:
                {
                    var items = new List<ItemPath> { ScanContext.Item(path, m, isDir, RemoveMode.Whole, isDir ? 0 : SafeLength(path)) };
                    if (rule.Companion is not null)
                    {
                        string stem = Path.GetFileNameWithoutExtension(path);
                        string comp = Path.Combine(Path.GetDirectoryName(path)!, rule.Companion.Replace("{stem}", stem, StringComparison.Ordinal));
                        if (File.Exists(comp))
                        {
                            var cm = ctx.Walker.MeasurePath(comp);
                            items.Add(ScanContext.Item(comp, cm, false, RemoveMode.Whole, SafeLength(comp)));
                        }
                    }
                    Add(ctx, rule, items, m);
                    break;
                }
                case RuleMode.Contents:
                    Add(ctx, rule, [ScanContext.Item(path, m, isDir, isDir ? RemoveMode.Contents : RemoveMode.Whole, isDir ? 0 : SafeLength(path))], m);
                    break;
                case RuleMode.Children:
                    Add(ctx, rule, [ScanContext.Item(path, m, isDir, RemoveMode.Whole, isDir ? 0 : SafeLength(path))], m);
                    break;
                case RuleMode.Aged:
                {
                    int minAge = rule.Id == "win.temp" ? ctx.Options.TempMinAgeDays : rule.MinAgeDays;
                    if (!aged.TryGetValue(group!, out var bag)) aged[group!] = bag = (rule, [], false);
                    if (m.Files == 0 && isDir) continue;              // empty folders cost nothing worth listing
                    var newest = m.Newest == DateTimeOffset.MinValue ? Touched(path) : m.Newest;
                    if (ctx.AgeDays(newest) < minAge) continue;
                    bag.Items.Add(ScanContext.Item(path, m with { Newest = newest }, isDir, RemoveMode.Whole, isDir ? 0 : SafeLength(path)));
                    if (m.Partial) aged[group!] = bag with { Partial = true };
                    break;
                }
            }
        }

        foreach (var (group, (rule, items, partial)) in aged.OrderBy(k => k.Key, PathUtil.Comparer))
        {
            if (items.Count == 0) continue;
            int minAge = rule.Id == "win.temp" ? ctx.Options.TempMinAgeDays : rule.MinAgeDays;
            ctx.AddFiles(rule.Id, rule.Category, items, owner: rule.Owner, what: rule.What, after: rule.After,
                evidence: [$"{items.Count:N0} items in {group}, none changed or added in the last {Plural(minAge, "day")}.", rule.Evidence ?? ""],
                processes: rule.Processes, tool: rule.Tool, detail: group, minBytes: rule.MinBytes, sizeIsEstimate: partial,
                id: ScanContext.MakeId(rule.Id, group));
        }
    }

    private static void Add(ScanContext ctx, LocationRule rule, List<ItemPath> items, Measure m)
    {
        var evidence = new List<string>();
        int age = ctx.AgeDays(m.Newest);
        if (m.Files > 0 && age >= 7 && age != int.MaxValue) evidence.Add($"Nothing in it changed for {Plural(age, "day")}.");
        if (m.Files > 0) evidence.Add($"{m.Files:N0} files.");
        if (rule.Evidence is not null) evidence.Add(rule.Evidence);
        ctx.AddFiles(rule.Id, rule.Category, items, owner: rule.Owner, what: rule.What, after: rule.After, evidence: evidence,
            processes: rule.Processes, tool: rule.Tool, minBytes: rule.MinBytes, sizeIsEstimate: m.Partial);
    }

    internal static long SafeLength(string path)
    {
        try { return new FileInfo(path).Length; } catch (Exception) { return 0; }
    }

    private static DateTimeOffset Touched(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) { var di = new DirectoryInfo(path); return di.LastWriteTimeUtc > di.CreationTimeUtc ? di.LastWriteTimeUtc : di.CreationTimeUtc; }
            return fi.LastWriteTimeUtc > fi.CreationTimeUtc ? fi.LastWriteTimeUtc : fi.CreationTimeUtc;
        }
        catch (Exception) { return DateTimeOffset.MinValue; }
    }

    internal static string Plural(int n, string word) => n == 1 ? $"1 {word}" : $"{n:N0} {word}s";
}

/// <summary>Phase 2: browser profiles (Chromium and Gecko), one finding per profile.</summary>
internal static class BrowsersPhase
{
    private sealed record Job(BrowserInfo Browser, string Id, string Label, string Base, List<string> Paths);

    public static void Run(ScanContext ctx)
    {
        ctx.Report("Browsers");
        var jobs = new List<Job>();
        foreach (var b in Names.Browsers)
        {
            string ud = ctx.Folders.Resolve(b.Root, b.UserData);
            if (!Directory.Exists(ud) || ctx.IsExcluded(ud)) continue;
            string slug = Slug(b.Owner);
            if (!b.Gecko)
            {
                ctx.Claim(ud);
                var names = ProfileNames(Path.Combine(ud, "Local State"));
                var profiles = ctx.Walker.List(ud).Where(e => e.IsDirectory && !ctx.Walker.IsLink(e) && IsChromiumProfile(e)).Select(e => e.Path).ToList();
                if (File.Exists(Path.Combine(ud, "Preferences"))) profiles.Insert(0, ud);       // Opera keeps one profile in its root
                foreach (var profile in profiles)
                {
                    var caches = Names.ChromiumProfileCaches.Select(c => KnownFolders.Join(profile, c)).Where(Directory.Exists).ToList();
                    if (caches.Count == 0) continue;
                    string dirName = Path.GetFileName(profile);
                    string label = names.TryGetValue(dirName, out var n) ? $"{n} ({dirName})" : dirName;
                    jobs.Add(new Job(b, $"browser.{slug}.profile", label, profile, caches));
                }
                var shared = Names.ChromiumUserDataCaches.Select(c => KnownFolders.Join(ud, c)).Where(Directory.Exists).ToList();
                if (shared.Count > 0) jobs.Add(new Job(b, $"browser.{slug}.shared", "shared by all profiles", ud, shared));
            }
            else
            {
                ctx.Claim(ud);
                string cacheRoot = ctx.Folders.Resolve(Root.LocalAppData, b.CacheRoot!);
                ctx.Claim(cacheRoot);
                if (!Directory.Exists(cacheRoot)) continue;
                foreach (var profile in ctx.Walker.List(cacheRoot).Where(e => e.IsDirectory && !ctx.Walker.IsLink(e)))
                {
                    var caches = Names.GeckoCaches.Select(c => Path.Combine(profile.Path, c)).Where(Directory.Exists).ToList();
                    if (caches.Count > 0) jobs.Add(new Job(b, $"browser.{slug}.profile", profile.Name, profile.Path, caches));
                }
            }
        }

        var flat = jobs.SelectMany(j => j.Paths).ToList();
        var measures = ctx.MeasureAll(flat);
        int k = 0;
        foreach (var job in jobs)
        {
            var items = new List<ItemPath>();
            bool partial = false;
            foreach (var p in job.Paths)
            {
                var m = measures[k++];
                partial |= m.Partial;
                if (m.Bytes > 0) items.Add(ScanContext.Item(p, m, true, RemoveMode.Contents));
            }
            if (items.Count == 0) continue;
            ctx.AddFiles(job.Id, "browser-cache", items, owner: job.Browser.Owner, processes: job.Browser.Processes,
                detail: $"{job.Label}: " + string.Join(", ", items.Select(i => PathUtil.Relative(job.Base, i.Path))),
                evidence: [$"Profile: {job.Label}.", "Passwords, history, bookmarks, cookies and site settings are separate and stay."],
                minBytes: 1L << 20, sizeIsEstimate: partial, id: ScanContext.MakeId(job.Id, job.Base));
        }
    }

    private static bool IsChromiumProfile(in Entry e) =>
        e.Name.Equals("Default", StringComparison.OrdinalIgnoreCase) || e.Name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase) ||
        e.Name.Equals("Guest Profile", StringComparison.OrdinalIgnoreCase) || e.Name.Equals("System Profile", StringComparison.OrdinalIgnoreCase) ||
        File.Exists(Path.Combine(e.Path, "Preferences"));

    /// <summary>Profile folder → the name the person gave it, from Chromium's "Local State" file.</summary>
    internal static Dictionary<string, string> ProfileNames(string localState)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(localState) || new FileInfo(localState).Length > 8 << 20) return map;
            using var doc = JsonDocument.Parse(File.ReadAllBytes(localState));
            if (doc.RootElement.TryGetProperty("profile", out var profile) && profile.TryGetProperty("info_cache", out var cache) && cache.ValueKind == JsonValueKind.Object)
                foreach (var p in cache.EnumerateObject())
                    if (p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
                        map[p.Name] = name.GetString()!;
        }
        catch (Exception) { /* a profile name is a nicety; the folder name will do */ }
        return map;
    }

    internal static string Slug(string s) => Slugs.Of(s);
}
