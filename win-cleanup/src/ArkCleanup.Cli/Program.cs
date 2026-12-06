using System.Globalization;
using System.Text.Json;
using ArkCleanup.Actions;
using ArkCleanup.Audit;
using ArkCleanup.Catalogue;
using ArkCleanup.Elevation;
using ArkCleanup.Inspection;
using ArkCleanup.Json;
using ArkCleanup.Model;
using ArkCleanup.Platform;
using ArkCleanup.Policy;
using ArkCleanup.Reporting;
using ArkCleanup.Sample;
using ArkCleanup.Scanning;
using ArkCleanup.Settings;
using ArkCleanup.Windows;

namespace ArkCleanup.Cli;

/// <summary>Exit codes are part of the contract (documented in ENTERPRISE.md).</summary>
internal enum Exit
{
    Ok = 0,
    Error = 1,
    Usage = 2,
    Partial = 3,
    PolicyBlocked = 4,
    NeedsAdmin = 5,
    NotWindows = 6,
    Found = 10,          // `scan --fail-above`: more than the threshold was found (Intune detection scripts)
}

internal static class Program
{
    private const string Help = """
        ark-cleanup-cli — ARK Cleanup for Windows from the command line

          ark-cleanup-cli scan    [--json FILE|-] [--csv FILE] [--max-tier 1|2|3] [--no-system] [--no-duplicates]
                              [--root DIR]... [--top N] [--fail-above-gb N] [--no-paths]
          ark-cleanup-cli clean   --tier 1 | --tier 2 | --ids ID[,ID…]  [--rules RULE[,RULE…]]
                              [--recycle-bin | --permanent] [--empty-recycle-bin] [--dry-run] [--yes] [--json FILE|-]
          ark-cleanup-cli system  list
          ark-cleanup-cli system  run TASK [--yes]          (as administrator; tasks: see `system list`)
          ark-cleanup-cli policy  [--json]                   effective Group Policy / Intune settings
          ark-cleanup-cli rules                              every rule ARK Cleanup knows, with its card
          ark-cleanup-cli audit   [--max N]                  recent entries of the audit log
          ark-cleanup-cli version

        Anywhere:  --sample  use the built-in sample PC (nothing of yours is touched)
                   --windows-tree DIR  scan a folder laid out like a Windows profile (testing)

        Exit codes: 0 ok · 1 error · 2 usage · 3 partly done · 4 blocked by policy · 5 needs administrator
                    6 needs Windows · 10 more than --fail-above-gb found
        Tier 3 ("Worth a look") is never cleaned by tier; name the items with --ids.
        """;

    private static int Main(string[] args)
    {
        try { return (int)Run(new Args(args)); }
        catch (UsageException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine("Run `ark-cleanup-cli help` for usage.");
            return (int)Exit.Usage;
        }
        catch (PolicyBlockedException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return (int)Exit.PolicyBlocked;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ark-cleanup-cli: " + ex.Message);
            return (int)Exit.Error;
        }
    }

    private static Exit Run(Args a)
    {
        switch (a.Command)
        {
            case "" or "help" or "--help" or "-h" or "/?":
                Console.WriteLine(Help);
                return Exit.Ok;
            case "version" or "--version":
                Console.WriteLine($"ark-cleanup-cli {AppInfo.Version}");
                return Exit.Ok;
            case "rules":
                return Rules();
            case "system" when (a.Positional(1) ?? "list") == "list":
                return System(a, null);
        }
        var env = Env.Create(a);
        return a.Command switch
        {
            "scan" => Scan(a, env),
            "clean" => Clean(a, env),
            "system" => System(a, env),
            "policy" => PolicyCmd(a, env),
            "audit" => Audit(a, env),
            _ => throw new UsageException($"Unknown command '{a.Command}'."),
        };
    }

    // ------------------------------------------------------------------ scan

    private static ScanResult DoScan(Args a, Env env)
    {
        var settings = env.Settings.Load();
        var options = settings.ToOptions() with
        {
            IncludeSystem = !a.Flag("--no-system"),
            IncludeDuplicates = !a.Flag("--no-duplicates") && settings.FindDuplicates,
            ExtraRoots = [.. settings.ToOptions().ExtraRoots, .. a.All("--root")],
        };
        if (a.Value("--max-tier") is string mt) options = options with { MaxTier = ParseTier(mt) };
        options = options.WithPolicy(env.Policy);
        var scanner = new Scanner(env.Folders, env.Facts, new SystemProcessProbe(), env.Inspector);
        bool interactive = !Console.IsErrorRedirected;
        var progress = interactive ? new Progress<ScanProgress>(p => Console.Error.Write($"\r{p.Phase,-20} {p.Findings,6:N0} items  {Format.Bytes(p.Bytes),10}   ")) : null;
        var result = scanner.Scan(options, progress);
        if (interactive) Console.Error.Write("\r" + new string(' ', 60) + "\r");
        return result;
    }

    private static Exit Scan(Args a, Env env)
    {
        var r = DoScan(a, env);
        bool paths = !a.Flag("--no-paths");
        if (a.Value("--json") is string json) Write(json, Report.Json(r, paths));
        if (a.Value("--csv") is string csv) Write(csv, Report.Csv(r));
        if (a.Value("--json") != "-") Console.WriteLine(Report.Text(r, a.Int("--top", 40)));
        if (a.Value("--fail-above-gb") is string gb && double.TryParse(gb, NumberStyles.Float, CultureInfo.InvariantCulture, out var limit))
        {
            long found = r.Findings.Where(f => f.Kind == FindingKind.Files && f.Tier <= (a.Value("--max-tier") is string m ? ParseTier(m) : Tier.Safe)).Sum(f => f.Bytes);
            if (found > limit * (1L << 30)) return Exit.Found;
        }
        return Exit.Ok;
    }

    // ------------------------------------------------------------------ clean

    private static Exit Clean(Args a, Env env)
    {
        if (env.Policy.ReportOnly) throw new PolicyBlockedException("Your organisation has set ARK Cleanup to report only. Nothing can be removed on this PC.");
        var ids = a.Value("--ids")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
        var rules = a.Value("--rules")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Tier? tier = a.Value("--tier") is string t ? ParseTier(t) : null;
        if (tier is null && ids is null) throw new UsageException("Say what to clean: --tier 1, --tier 2 or --ids.");
        if (tier == Tier.Review && ids is null) throw new UsageException("\"Worth a look\" items are never cleaned by tier. Name them with --ids (see `scan --json`).");

        var r = DoScan(a with { Extra = ["--no-system"] }, env);
        var chosen = r.Findings.Where(f => f.Kind == FindingKind.Files && f.Action.Kind == ActionKind.Remove)
            .Where(f => ids is not null ? ids.Contains(f.Id) : f.Tier == tier)
            .Where(f => rules is null || rules.Contains(f.RuleId) || rules.Contains(f.Category))
            .ToList();
        bool emptyBin = a.Flag("--empty-recycle-bin") && r.Findings.Any(f => f.Action.Kind == ActionKind.EmptyRecycleBin);
        long total = chosen.Sum(f => f.Bytes);
        Console.WriteLine($"{chosen.Count:N0} items, {Format.Bytes(total)}{(emptyBin ? " + the Recycle Bin" : "")}.");
        foreach (var f in chosen.Take(a.Int("--top", 25))) Console.WriteLine($"  [{(int)f.Tier}] {Format.Bytes(f.Bytes),9}  {f.Owner} — {f.Title}");
        if (a.Flag("--dry-run")) { Console.WriteLine("Dry run: nothing removed."); return Exit.Ok; }
        if (chosen.Count == 0 && !emptyBin) return Exit.Ok;
        if (!a.Flag("--yes"))
        {
            if (Console.IsInputRedirected) throw new UsageException("Add --yes to remove without asking (non-interactive run).");
            Console.Write("Remove these now? [y/N] ");
            if (!string.Equals(Console.ReadLine()?.Trim(), "y", StringComparison.OrdinalIgnoreCase)) { Console.WriteLine("Nothing removed."); return Exit.Ok; }
        }
        var choice = a.Flag("--permanent") ? RemovalChoice.Permanent : RemovalChoice.RecycleBin;
        var remover = new Remover(env.Folders, env.Facts, env.Shell, env.Policy, env.Audit, OperatingSystem.IsWindows() ? LockInspector.WhoHolds : null);
        var result = remover.Remove(r, chosen, choice);
        if (emptyBin) { env.Shell.EmptyRecycleBin(); env.Audit.Write(new AuditRecord { Action = "empty-recycle-bin", Outcome = "done" }); }
        Console.WriteLine($"Freed {Format.Bytes(result.BytesFreed)}{(result.BytesRecycled > 0 ? $", moved {Format.Bytes(result.BytesRecycled)} to the Recycle Bin" : "")}.");
        foreach (var o in result.Items.Where(i => i.Outcome != Outcome.Done)) Console.WriteLine($"  not done: {o.Owner} — {o.Title}: {o.Reason}");
        if (a.Value("--json") is string json)
            Write(json, JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["bytesFreed"] = result.BytesFreed.ToString(CultureInfo.InvariantCulture),
                ["bytesRecycled"] = result.BytesRecycled.ToString(CultureInfo.InvariantCulture),
                ["done"] = result.Done.ToString(CultureInfo.InvariantCulture),
                ["notDone"] = result.NotDone.ToString(CultureInfo.InvariantCulture),
            }, ArkCleanupJson.Indented.DictionaryStringString));
        return result.NotDone > 0 ? Exit.Partial : Exit.Ok;
    }

    // ------------------------------------------------------------------ system

    private static Exit System(Args a, Env? env)
    {
        string sub = a.Positional(1) ?? "list";
        if (sub == "list")
        {
            foreach (var t in SystemCatalogue.Tasks) Console.WriteLine($"{t.Task,-24} {Categories.Get(t.Category).Label}  ({t.Technical})");
            Console.WriteLine($"{SystemTaskIds.HibernationOff,-24} Turn hibernation off");
            Console.WriteLine($"{SystemTaskIds.ComponentResetBase,-24} Component clean-up that also removes the ability to uninstall updates");
            Console.WriteLine($"{SystemTaskIds.Analyze,-24} Measure the items above (read-only)");
            return Exit.Ok;
        }
        if (sub != "run" || env is null) throw new UsageException("system list | system run TASK");
        string task = a.Positional(2) ?? throw new UsageException("Which task? See `ark-cleanup-cli system list`.");
        if (env.Tasks is null) return Exit.NotWindows;
        if (!SystemTaskIds.All.Contains(task)) throw new UsageException($"Unknown task '{task}'.");
        if (OperatingSystem.IsWindows() && !env.IsSample && !WindowsEdition.IsAdministrator())
        {
            Console.Error.WriteLine("This needs an elevated prompt (Run as administrator).");
            return Exit.NeedsAdmin;
        }
        if (!SystemTaskIds.IsReadOnly(task) && !a.Flag("--yes") && Console.IsInputRedirected) throw new UsageException("Add --yes to run without asking.");
        var worker = new ElevatedWorker(env.Tasks, env.Policy, env.Audit);
        var req = new ElevatedRequest { Id = "cli", Task = task };
        string? refusal = worker.Check(req);
        if (refusal is not null) { Console.Error.WriteLine(refusal); return Exit.PolicyBlocked; }
        var result = env.Tasks.RunAsync(task, new Dictionary<string, string>(), new Progress<string>(s => Console.Error.WriteLine("  " + s)), CancellationToken.None).GetAwaiter().GetResult();
        env.Audit.Write(new AuditRecord { Action = "system-task", Rule = task, Bytes = result.BytesFreed, Outcome = result.Ok ? "done" : "failed", Reason = result.Summary });
        Console.WriteLine(result.Summary);
        foreach (var (k, v) in result.Measurements) Console.WriteLine($"  {k,-24} {(v < 0 ? "unknown" : Format.Bytes(v))}");
        if (result.BytesFreed > 0) Console.WriteLine($"Freed {Format.Bytes(result.BytesFreed)}.");
        return result.Ok ? Exit.Ok : Exit.Error;
    }

    // ------------------------------------------------------------------ policy, rules, audit

    private static Exit PolicyCmd(Args a, Env env)
    {
        var p = env.Policy;
        var rows = new Dictionary<string, string>
        {
            ["Managed"] = p.Managed ? "yes" : "no",
            ["ReportOnly"] = p.ReportOnly ? "1" : "0",
            ["MaxTier"] = ((int)p.MaxTier).ToString(CultureInfo.InvariantCulture),
            ["AllowSystemCleanup"] = p.AllowSystemCleanup ? "1" : "0",
            ["AllowPermanentDelete"] = p.AllowPermanentDelete ? "1" : "0",
            ["AllowProfileCleanup"] = p.AllowProfileCleanup ? "1" : "0",
            ["ProfileMaxAgeDays"] = p.ProfileMaxAgeDays.ToString(CultureInfo.InvariantCulture),
            ["AllowUninstall"] = p.AllowUninstall ? "1" : "0",
            ["TempMinAgeDays"] = p.TempMinAgeDays?.ToString(CultureInfo.InvariantCulture) ?? "(not set)",
            ["LargeFileMB"] = p.LargeFileMB?.ToString(CultureInfo.InvariantCulture) ?? "(not set)",
            ["StaleDays"] = p.StaleDays?.ToString(CultureInfo.InvariantCulture) ?? "(not set)",
            ["DisabledRules"] = string.Join("; ", p.DisabledRules),
            ["ExcludedPaths"] = string.Join("; ", p.ExcludedPaths),
            ["AuditLogPath"] = p.AuditLogPath ?? "(not set)",
            ["AllowMoveToDrive"] = p.AllowMoveToDrive ? "1" : "0",
            ["AllowFtp"] = p.AllowFtp ? "1" : "0",
            ["RequireFtps"] = p.RequireFtps ? "1" : "0",
            ["AllowedDestinations"] = p.AllowedDestinations.Count == 0 ? "(any drive)" : string.Join("; ", p.AllowedDestinations),
            ["AllowCloudFolders"] = p.AllowCloudFolders ? "1" : "0",
            ["AllowServersBeyondHome"] = p.AllowServersBeyondHome ? "1" : "0",
            ["AllowBackup"] = p.AllowBackup ? "1" : "0",
            ["AllowMakeRoom"] = p.AllowMakeRoom ? "1" : "0",
            ["Edition"] = env.Edition.Label,
        };
        if (a.Flag("--json")) Console.WriteLine(JsonSerializer.Serialize(rows, ArkCleanupJson.Indented.DictionaryStringString));
        else foreach (var (k, v) in rows) Console.WriteLine($"{k,-22} {v}");
        return Exit.Ok;
    }

    private static Exit Rules()
    {
        foreach (var r in LocationRules.All)
            Console.WriteLine($"{(int)Categories.Get(r.Category).Tier}  {r.Id,-30} {r.Root}\\{r.Pattern}");
        foreach (var id in new[] { "browser.*", "appdata.cache", "appdata.sw-cache", "appdata.logs", "appdata.temp", "appdata.crash", "appdata.idle", "editor.old-extension",
                     "editor.orphaned-workspace", "editor.old-cacheddata", "editor.ide-index", "editor.ide-logs", "editor.ide-old-local", "editor.ide-old-settings",
                     "leftover.teams-classic", "leftover.squirrel", "home.artifact.*", "home.downloads.installer", "home.downloads.archive", "home.downloads.disk-image",
                     "home.downloads.stale", "home.vm-image", "home.ml-model", "home.large-file", "home.large-media", "home.screenshots", "home.online-only", "home.duplicate" })
            Console.WriteLine($"   {id}");
        foreach (var t in SystemCatalogue.Tasks) Console.WriteLine($"{(int)Categories.Get(t.Category).Tier}  system.{t.Task}");
        return Exit.Ok;
    }

    private static Exit Audit(Args a, Env env)
    {
        foreach (var r in env.Audit.Recent(a.Int("--max", 50)))
            Console.WriteLine($"{r.Time.ToLocalTime():yyyy-MM-dd HH:mm:ss}  {r.Action,-16} {r.Outcome,-10} {(r.Bytes is long b ? Format.Bytes(b) : ""),10}  {r.Rule} {r.Path} {r.Reason}");
        if (env.Audit.CurrentFile is string f) Console.Error.WriteLine($"(from {Path.GetDirectoryName(f)})");
        return Exit.Ok;
    }

    // ------------------------------------------------------------------ helpers

    private static Tier ParseTier(string s) => s switch
    {
        "1" => Tier.Safe,
        "2" => Tier.Restorable,
        "3" => Tier.Review,
        _ => throw new UsageException($"A tier is 1, 2 or 3 (got '{s}')."),
    };

    private static void Write(string target, string text)
    {
        if (target == "-") Console.Out.Write(text);
        else File.WriteAllText(target, text);
    }
}

internal sealed class UsageException(string message) : Exception(message);

/// <summary>The platform the command runs against: this Windows PC, the sample, or a Windows-shaped folder.</summary>
internal sealed class Env
{
    public required KnownFolders Folders { get; init; }
    public required IFileFacts Facts { get; init; }
    public required IShell Shell { get; init; }
    public required ArkCleanupPolicy Policy { get; init; }
    public required EditionInfo Edition { get; init; }
    public required AuditLog Audit { get; init; }
    public required ISystemInspector? Inspector { get; init; }
    public required ISystemTaskRunner? Tasks { get; init; }
    public required SettingsStore Settings { get; init; }
    public bool IsSample { get; init; }

    public static Env Create(Args a)
    {
        if (a.Flag("--sample"))
        {
            var s = SampleMachine.Build(Path.Combine(Path.GetTempPath(), "ARK-Cleanup-sample-cli"));
            return new Env
            {
                Folders = s.Folders, Facts = s.Facts, Shell = s.Shell, Policy = ArkCleanupPolicy.None, Edition = new EditionInfo(EditionKind.Sample, true, false),
                Audit = AuditLog.None, Inspector = s.Inspector, Tasks = s.Tasks, Settings = new SettingsStore(null), IsSample = true,
            };
        }
        if (a.Value("--windows-tree") is string tree)
        {
            var f = KnownFolders.Rooted(Path.GetFullPath(tree));
            return new Env
            {
                Folders = f, Facts = new PortableFileFacts(), Shell = new NoShell(), Policy = ArkCleanupPolicy.None, Edition = new EditionInfo(EditionKind.Developer, false, false),
                Audit = AuditLog.None, Inspector = null, Tasks = null, Settings = new SettingsStore(null),
            };
        }
        if (!OperatingSystem.IsWindows()) throw new UsageException("ARK Cleanup scans Windows PCs. On this system use --sample or --windows-tree DIR.");
        var w = WindowsPlatform.Create();
        return new Env
        {
            Folders = w.Folders, Facts = w.Facts, Shell = w.Shell, Policy = w.Policy, Edition = w.Edition, Audit = w.Audit, Inspector = w.Inspector,
            Tasks = w.Tasks(), Settings = new SettingsStore(Path.Combine(w.DataDir, "settings.json")),
        };
    }

    private sealed class NoShell : IShell
    {
        public RecycleCheck CanRecycle(string path, long bytes) => RecycleCheck.No("No Recycle Bin here");
        public void Recycle(string path) => throw new NotSupportedException();
        public void EmptyRecycleBin() { }
        public void Reveal(string path) { }
        public void Open(string uri) { }
        public void RunCommandLine(string commandLine) { }
        public void MakeOnlineOnly(string path) { }
        public long FreeBytes(string path) => 0;
    }
}

/// <summary>A small, strict argument reader: a command, flags, valued options (repeatable), positionals.</summary>
internal sealed record Args(string[] Raw)
{
    private static readonly HashSet<string> Valued = new(StringComparer.Ordinal)
    {
        "--json", "--csv", "--max-tier", "--root", "--top", "--fail-above-gb", "--tier", "--ids", "--rules", "--max", "--windows-tree",
    };

    public string[] Extra { get; init; } = [];
    public string Command => Raw.Length > 0 ? Raw[0].ToLowerInvariant() : "";

    public bool Flag(string name) => Raw.Contains(name, StringComparer.Ordinal) || Extra.Contains(name, StringComparer.Ordinal);

    public string? Value(string name) => All(name).LastOrDefault();

    public IEnumerable<string> All(string name)
    {
        for (int i = 0; i < Raw.Length - 1; i++)
            if (Raw[i] == name) yield return Raw[i + 1];
    }

    public int Int(string name, int fallback) =>
        Value(name) is string s ? (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : throw new UsageException($"{name} needs a positive number.")) : fallback;

    /// <summary>The n-th word that is neither an option nor an option's value (0 = the command).</summary>
    public string? Positional(int n)
    {
        int seen = 0;
        for (int i = 0; i < Raw.Length; i++)
        {
            if (Raw[i].StartsWith("--", StringComparison.Ordinal)) { if (Valued.Contains(Raw[i])) i++; continue; }
            if (seen++ == n) return Raw[i];
        }
        return null;
    }
}
