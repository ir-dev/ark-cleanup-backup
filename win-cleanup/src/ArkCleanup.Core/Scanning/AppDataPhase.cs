using ArkCleanup.Catalogue;
using ArkCleanup.Model;
using ArkCleanup.Platform;

namespace ArkCleanup.Scanning;

/// <summary>
/// Phase 5: one pass over AppData that (a) finds cache, log and temp folders by name inside any app's data,
/// (b) totals every app's folder so a large one nothing has touched in a year can be pointed out.
/// Folders an earlier phase claimed (browsers, editors, known locations) are skipped.
/// </summary>
internal static class AppDataPhase
{
    private const int MatchDepth = 8;

    private sealed class Unit(string path)
    {
        public string Path { get; } = path;
        public long Bytes;
        public long Files;
        public DateTimeOffset Newest = DateTimeOffset.MinValue;
        public bool Partial;
        /// <summary>Part of it is handled elsewhere or never entered: then it is never called "idle".</summary>
        public bool Mixed;

        public void Add(Measure m)
        {
            Bytes += m.Bytes;
            Files += m.Files;
            if (m.Newest > Newest) Newest = m.Newest;
            Partial |= m.Partial;
        }
    }

    public static void Run(ScanContext ctx)
    {
        ctx.Report("App data");
        var never = new HashSet<string>(PathUtil.Comparer);
        foreach (var rel in Names.AppDataNeverEnter)
        {
            never.Add(PathUtil.Normalize(KnownFolders.Join(ctx.Folders.LocalAppData, rel)));
            never.Add(PathUtil.Normalize(KnownFolders.Join(ctx.Folders.RoamingAppData, rel)));
        }

        var units = new List<(Unit Unit, int Depth)>();
        foreach (var root in new[] { ctx.Folders.LocalAppData, ctx.Folders.RoamingAppData, ctx.Folders.LocalLow })
        {
            if (!Directory.Exists(root)) continue;
            foreach (var e in ctx.Walker.List(root))
            {
                if (!e.IsDirectory || ctx.Walker.IsLink(e) || Skip(ctx, never, e.Path)) continue;
                bool vendor = IsVendor(e.Name);
                if (!vendor) { units.Add((new Unit(e.Path), 1)); continue; }
                foreach (var c in ctx.Walker.List(e.Path))
                    if (c.IsDirectory && !ctx.Walker.IsLink(c) && !Skip(ctx, never, c.Path)) units.Add((new Unit(c.Path), 2));
            }
        }

        Parallel.ForEach(units, new ParallelOptions { MaxDegreeOfParallelism = ctx.Options.Workers, CancellationToken = ctx.Cancel }, u =>
        {
            Visit(ctx, never, u.Unit, u.Unit.Path, u.Depth);
            Idle(ctx, u.Unit);
        });
    }

    private static readonly HashSet<string> VendorNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Google", "Packages", "Adobe", "NVIDIA Corporation", "Apple Computer", "Mozilla", "JetBrains", "Programs",
    };

    private static bool IsVendor(string name) => VendorNames.Contains(name);

    private static bool Skip(ScanContext ctx, HashSet<string> never, string path) =>
        never.Contains(PathUtil.Normalize(path)) || ctx.IsClaimed(path) || ctx.IsExcluded(path);

    private static void Visit(ScanContext ctx, HashSet<string> never, Unit unit, string dir, int depth)
    {
        ctx.Cancel.ThrowIfCancellationRequested();
        var entries = ctx.Walker.List(dir, out bool denied);
        if (denied) { unit.Partial = true; Interlocked.Increment(ref ctx.FoldersDeniedCount); }
        foreach (var e in entries)
        {
            if ((e.Attributes & FileAttributes.ReparsePoint) != 0 && ctx.Walker.IsLink(e)) continue;
            if (!e.IsDirectory)
            {
                unit.Files++;
                if (ctx.Facts.IsCloudPlaceholder(e.Attributes)) continue;
                unit.Bytes += ctx.Walker.SizeOf(e);
                if (e.Touched > unit.Newest) unit.Newest = e.Touched;
                continue;
            }
            if (Skip(ctx, never, e.Path)) { unit.Mixed = true; continue; }
            var kind = Classify(e, dir, depth);
            if (kind is not null)
            {
                Measure m;
                (string Rule, string Category)? accepted = kind;
                if (kind.Value.Category == "logs" && kind.Value.Rule == "appdata.logs")
                {
                    int logLike = 0, total = 0;
                    m = ctx.Walker.MeasureDir(e.Path, f => { total++; if (LooksLikeLog(f.Name)) logLike++; });
                    if (total == 0 || logLike * 10 < total * 9) accepted = null;          // a "logs" folder that is not (only) logs
                }
                else
                {
                    m = ctx.Walker.MeasureDir(e.Path, null);
                    if (kind.Value.Category == "temp" && ctx.AgeDays(m.Newest) < ctx.Options.TempMinAgeDays) accepted = null;
                }
                unit.Add(m);
                if (accepted is not null)
                {
                    unit.Mixed = true;
                    var evidence = new List<string> { $"{m.Files:N0} files." };
                    if (accepted.Value.Category == "temp") evidence.Add($"Nothing in it changed for at least {KnownLocationsPhase.Plural(ctx.Options.TempMinAgeDays, "day")}.");
                    if (accepted.Value.Rule == "appdata.cache") evidence.Add($"A folder named “{e.Name}” inside the app's own data: apps put only rebuildable copies there.");
                    ctx.AddFiles(accepted.Value.Rule, accepted.Value.Category, [ScanContext.Item(e.Path, m, true, RemoveMode.Contents)],
                        evidence: evidence, minBytes: 1L << 20, sizeIsEstimate: m.Partial);
                }
                continue;
            }
            if (depth < MatchDepth) Visit(ctx, never, unit, e.Path, depth + 1);
            else unit.Add(ctx.Walker.MeasureDir(e.Path, null));
        }
    }

    /// <summary>Which generic rule a folder matches, judged by its name and its parent's. Needs an owner above it (depth ≥ 2).</summary>
    internal static (string Rule, string Category)? Classify(in Entry e, string parent, int depth)
    {
        if (depth < 1) return null;
        string name = e.Name;
        string parentName = Path.GetFileName(parent);
        if (Names.ServiceWorkerCacheNames.Contains(name) && parentName.Equals("Service Worker", StringComparison.OrdinalIgnoreCase))
            return ("appdata.sw-cache", "app-cache");
        if (Names.AppCacheNames.Contains(name))
            return name.StartsWith("Crash", StringComparison.OrdinalIgnoreCase) ? ("appdata.crash", "logs") : ("appdata.cache", "app-cache");
        if (Names.LogFolderNames.Contains(name)) return ("appdata.logs", "logs");
        if (Names.TempFolderNames.Contains(name)) return ("appdata.temp", "temp");
        return null;
    }

    internal static bool LooksLikeLog(string fileName)
    {
        if (fileName.Contains(".log", StringComparison.OrdinalIgnoreCase)) return true;
        return Names.LogExtensions.Contains(Path.GetExtension(fileName));
    }

    private static void Idle(ScanContext ctx, Unit unit)
    {
        if (unit.Mixed || unit.Bytes < ctx.Options.AppDataLargeBytes) return;
        if (PathUtil.IsUnder(unit.Path, Path.Combine(ctx.Folders.LocalAppData, "Packages"))) return;   // Store apps: "Reset" in Settings, not deletion
        int age = ctx.AgeDays(unit.Newest);
        if (age < ctx.Options.AppDataIdleDays || age == int.MaxValue) return;
        ctx.AddFiles("appdata.idle", "app-data", [new ItemPath(unit.Path, unit.Bytes, unit.Files, true, unit.Newest)],
            evidence: [$"Nothing in it changed since {unit.Newest.ToLocalTime():d MMMM yyyy} ({KnownLocationsPhase.Plural(age, "day")}).", "If the app is still installed, it will start as if new."],
            minBytes: ctx.Options.AppDataLargeBytes, sizeIsEstimate: unit.Partial);
    }
}
