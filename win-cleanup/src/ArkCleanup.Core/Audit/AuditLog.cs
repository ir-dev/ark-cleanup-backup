using System.Text;
using System.Text.Json;
using ArkCleanup.Json;
using ArkCleanup.Scanning;

namespace ArkCleanup.Audit;

/// <summary>One line of the audit log.</summary>
public sealed record AuditRecord
{
    public DateTimeOffset Time { get; init; } = DateTimeOffset.UtcNow;
    public string Machine { get; init; } = Environment.MachineName;
    public string User { get; init; } = Environment.UserName;
    public string Version { get; init; } = AppInfo.Version;
    public string? Edition { get; init; }
    public required string Action { get; init; }
    public string? FindingId { get; init; }
    public string? Rule { get; init; }
    public string? Category { get; init; }
    public int? Tier { get; init; }
    public string? Path { get; init; }
    public long? Bytes { get; init; }
    public string? Mode { get; init; }
    public string? Outcome { get; init; }
    public string? Reason { get; init; }
    /// <summary>"Move to a drive": the drive and the path on it ("Router USB: ARK Cleanup/PC/Videos/a.mp4").</summary>
    public string? Destination { get; init; }
}

/// <summary>Somewhere else every audit record is also sent (the Windows event log).</summary>
public interface IAuditSink
{
    void Write(AuditRecord record);
}

/// <summary>
/// An append-only JSON Lines log of every removal and system task: one file per month in
/// %LOCALAPPDATA%\ARK Cleanup\audit, plus (when policy sets AuditLogPath) one file per computer on a share,
/// plus any sink (the Application event log on Windows). Writing never throws: an audit failure must
/// not stop or undo a clean-up, but it is counted.
/// </summary>
public sealed class AuditLog
{
    private readonly string? _localDir;
    private readonly string? _centralDir;
    private readonly IAuditSink? _sink;
    private readonly string? _edition;
    private readonly object _gate = new();
    private readonly TimeProvider _time;

    public AuditLog(string? localDir, string? centralDir = null, IAuditSink? sink = null, string? edition = null, TimeProvider? time = null)
    {
        _localDir = localDir;
        _centralDir = centralDir;
        _sink = sink;
        _edition = edition;
        _time = time ?? TimeProvider.System;
    }

    public static readonly AuditLog None = new(null);

    public int Failures { get; private set; }
    public string? LocalDirectory => _localDir;

    public string? CurrentFile => _localDir is null ? null : System.IO.Path.Combine(_localDir, $"{_time.GetUtcNow():yyyy-MM}.jsonl");

    public void Write(AuditRecord record)
    {
        if (_localDir is null && _centralDir is null && _sink is null) return;
        record = record with { Time = _time.GetUtcNow(), Edition = record.Edition ?? _edition };
        string line = JsonSerializer.Serialize(record, ArkCleanupJson.Default.AuditRecord) + "\n";
        lock (_gate)
        {
            if (_localDir is not null) Append(System.IO.Path.Combine(_localDir, $"{record.Time:yyyy-MM}.jsonl"), line);
            if (_centralDir is not null) Append(System.IO.Path.Combine(_centralDir, $"{Sanitize(record.Machine)}.jsonl"), line);
            try { _sink?.Write(record); } catch (Exception) { Failures++; }
        }
    }

    private void Append(string file, string line)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            using var fs = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            var bytes = Encoding.UTF8.GetBytes(line);
            fs.Write(bytes);
        }
        catch (Exception) { Failures++; }
    }

    private static string Sanitize(string s) => string.Concat(s.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));

    /// <summary>The most recent records, newest first (for the History view).</summary>
    public IReadOnlyList<AuditRecord> Recent(int max = 200)
    {
        var list = new List<AuditRecord>();
        if (_localDir is null || !Directory.Exists(_localDir)) return list;
        foreach (var file in Directory.GetFiles(_localDir, "*.jsonl").OrderByDescending(f => f, StringComparer.Ordinal))
        {
            string[] lines;
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(fs);
                lines = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
            }
            catch (Exception) { continue; }
            for (int i = lines.Length - 1; i >= 0 && list.Count < max; i--)
            {
                try
                {
                    var r = JsonSerializer.Deserialize(lines[i], ArkCleanupJson.Default.AuditRecord);
                    if (r is not null) list.Add(r);
                }
                catch (JsonException) { }
            }
            if (list.Count >= max) break;
        }
        return list;
    }
}
