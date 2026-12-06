using System.Globalization;
using System.Text;
using System.Text.Json;
using ArkCleanup.Json;
using ArkCleanup.Model;
using ArkCleanup.Scanning;

namespace ArkCleanup.Reporting;

/// <summary>
/// The report's JSON shape, versioned on purpose: scripts, Intune remediations and SIEM imports read it.
/// Add fields freely; renaming or removing one means a new schema id. docs: ENTERPRISE.md "JSON report".
/// </summary>
public sealed record ReportDocument
{
    public string Schema { get; init; } = "ark-cleanup.report/1";
    public required string Version { get; init; }
    public required string Machine { get; init; }
    public required string User { get; init; }
    public required DateTimeOffset Generated { get; init; }
    public required double DurationSeconds { get; init; }
    public bool Managed { get; init; }
    public long FilesSeen { get; init; }
    public required List<ReportVolume> Volumes { get; init; }
    public required ReportTotals Totals { get; init; }
    public required List<ReportItem> Findings { get; init; }
    public Dictionary<string, long> SpaceByKind { get; init; } = [];
}

public sealed record ReportVolume(string Name, string Root, long TotalBytes, long FreeBytes, bool IsSystem);

public sealed record ReportTotals(long SafeBytes, long RestorableBytes, long ReviewBytes, long SystemBytes, int Count);

public sealed record ReportItem
{
    public required string Id { get; init; }
    public required string Rule { get; init; }
    public required string Category { get; init; }
    public required int Tier { get; init; }
    public required string Kind { get; init; }
    public required string Title { get; init; }
    public required string Owner { get; init; }
    public required string Detail { get; init; }
    public long Bytes { get; init; }
    public long Files { get; init; }
    public bool SizeIsEstimate { get; init; }
    public DateTimeOffset? LastWrite { get; init; }
    public bool NeedsAdmin { get; init; }
    public required string Action { get; init; }
    public string? Tool { get; init; }
    public double Score { get; init; }
    public List<string> Evidence { get; init; } = [];
    public List<string> CloseFirst { get; init; } = [];
    public List<string> Paths { get; init; } = [];
}

public static class Report
{
    public static ReportDocument Build(ScanResult r, bool includePaths = true) => new()
    {
        Version = r.Version,
        Machine = r.Machine,
        User = r.User,
        Generated = r.Finished,
        DurationSeconds = Math.Round((r.Finished - r.Started).TotalSeconds, 2),
        Managed = r.Managed,
        FilesSeen = r.FilesSeen,
        Volumes = r.Volumes.Select(v => new ReportVolume(v.Name, v.Root, v.TotalBytes, v.FreeBytes, v.IsSystem)).ToList(),
        Totals = new ReportTotals(r.TotalBytes(Tier.Safe), r.TotalBytes(Tier.Restorable), r.TotalBytes(Tier.Review),
            r.Findings.Where(f => f.Kind == FindingKind.System).Sum(f => f.Bytes), r.Findings.Count),
        Findings = r.Findings.Select(f => new ReportItem
        {
            Id = f.Id, Rule = f.RuleId, Category = f.Category, Tier = (int)f.Tier, Kind = f.Kind.ToString().ToLowerInvariant(),
            Title = f.Title, Owner = f.Owner, Detail = f.Detail, Bytes = f.Bytes, Files = f.Files, SizeIsEstimate = f.SizeIsEstimate,
            LastWrite = f.LastWrite, NeedsAdmin = f.NeedsAdmin, Action = f.Action.Kind.ToString(), Tool = f.ToolCommand, Score = f.Score,
            Evidence = [.. f.Evidence], CloseFirst = [.. f.CloseFirst], Paths = includePaths ? f.Paths.Select(p => p.Path).ToList() : [],
        }).ToList(),
        SpaceByKind = new Dictionary<string, long>(r.SpaceByKind),
    };

    public static string Json(ScanResult r, bool includePaths = true) =>
        JsonSerializer.Serialize(Build(r, includePaths), ArkCleanupJson.Indented.ReportDocument);

    public static string Csv(ScanResult r)
    {
        var sb = new StringBuilder();
        sb.AppendLine("tier,kind,category,rule,owner,title,bytes,files,last_write,detail,id");
        foreach (var f in r.Findings)
            sb.AppendLine(string.Join(',', ((int)f.Tier).ToString(CultureInfo.InvariantCulture), f.Kind.ToString(), f.Category, f.RuleId, Q(f.Owner), Q(f.Title),
                f.Bytes.ToString(CultureInfo.InvariantCulture), f.Files.ToString(CultureInfo.InvariantCulture),
                f.LastWrite?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "", Q(f.Detail), f.Id));
        return sb.ToString();
    }

    private static string Q(string s)
    {
        // Spreadsheet formula injection: a cell starting with = + - @ is prefixed with a quote.
        if (s.Length > 0 && "=+-@\t\r".Contains(s[0], StringComparison.Ordinal)) s = "'" + s;
        return "\"" + s.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    /// <summary>A plain-text summary for the console (`ark-cleanup-cli scan`).</summary>
    public static string Text(ScanResult r, int top = 40)
    {
        var sb = new StringBuilder();
        var sys = r.SystemVolume;
        if (sys is not null)
            sb.AppendLine(CultureInfo.InvariantCulture, $"{sys.Name}: {Format.Bytes(sys.UsedBytes)} used of {Format.Bytes(sys.TotalBytes)} ({sys.UsedFraction:P0}), {Format.Bytes(sys.FreeBytes)} free");
        foreach (var tier in new[] { Tier.Safe, Tier.Restorable, Tier.Review })
        {
            var (title, _, _) = Catalogue.Categories.Card(tier);
            sb.AppendLine(CultureInfo.InvariantCulture, $"{(int)tier} {title,-18} {Format.Bytes(r.TotalBytes(tier)),10}  ({r.Findings.Count(f => f.Tier == tier && f.Kind == FindingKind.Files)} items)");
        }
        long system = r.Findings.Where(f => f.Kind == FindingKind.System).Sum(f => f.Bytes);
        if (system > 0) sb.AppendLine(CultureInfo.InvariantCulture, $"  Windows (System tab) {Format.Bytes(system),10}");
        sb.AppendLine();
        foreach (var f in r.Findings.Where(f => f.Kind == FindingKind.Files).OrderByDescending(f => f.Score).ThenBy(f => f.Id, StringComparer.Ordinal).Take(top))
            sb.AppendLine(CultureInfo.InvariantCulture, $"[{(int)f.Tier}] {Format.Bytes(f.Bytes),9}  {f.Owner} — {f.Title}  {f.Detail}");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"{r.FilesSeen:N0} files looked at in {(r.Finished - r.Started).TotalSeconds:N1} s.");
        return sb.ToString();
    }
}

/// <summary>Sizes and ages the way Windows shows them (1024-based, "GB").</summary>
public static class Format
{
    public static string Bytes(long bytes)
    {
        if (bytes < 0) return "unknown";
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        if (u == 0) return bytes == 1 ? "1 byte" : $"{bytes:N0} bytes";
        return v >= 100 ? $"{v:N0} {units[u]}" : v >= 10 ? $"{v:N1} {units[u]}" : $"{v:N2} {units[u]}";
    }

    public static string Age(DateTimeOffset? when, DateTimeOffset now)
    {
        if (when is null || when == DateTimeOffset.MinValue) return "";
        var days = (int)(now - when.Value).TotalDays;
        return days switch
        {
            <= 0 => "today",
            1 => "yesterday",
            < 30 => $"{days} days ago",
            < 60 => "a month ago",
            < 365 => $"{days / 30} months ago",
            < 730 => "a year ago",
            _ => $"{days / 365} years ago",
        };
    }
}
