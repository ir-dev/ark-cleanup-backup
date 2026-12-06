using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using ArkCleanup.Audit;
using ArkCleanup.Json;
using ArkCleanup.Policy;

namespace ArkCleanup.Elevation;

/// <summary>
/// The fixed list of Windows-level tasks the elevated helper knows. The helper accepts nothing else: no
/// paths, no commands, no file names from the unelevated side. Arguments are limited to choices among
/// items the helper finds again by itself (see each task in ArkCleanup.Windows/SystemTasks.cs).
/// </summary>
public static class SystemTaskIds
{
    public const string Analyze = "analyze";
    public const string SystemTemp = "system-temp";
    public const string WindowsUpdate = "windows-update";
    public const string DeliveryOptimization = "delivery-optimization";
    public const string ComponentCleanup = "component-cleanup";
    public const string ComponentResetBase = "component-resetbase";
    public const string PreviousWindows = "previous-windows";
    public const string UpgradeLeftovers = "upgrade-leftovers";
    public const string MemoryDumps = "memory-dumps";
    public const string ErrorReports = "error-reports";
    public const string SystemLogs = "system-logs";
    public const string RestorePoints = "restore-points";
    public const string HibernationReduce = "hibernation-reduce";
    public const string HibernationOff = "hibernation-off";
    public const string DriverPackages = "driver-packages";
    public const string UserProfiles = "user-profiles";
    public const string CompactOs = "compact-os";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        Analyze, SystemTemp, WindowsUpdate, DeliveryOptimization, ComponentCleanup, ComponentResetBase, PreviousWindows,
        UpgradeLeftovers, MemoryDumps, ErrorReports, SystemLogs, RestorePoints, HibernationReduce, HibernationOff,
        DriverPackages, UserProfiles, CompactOs,
    };

    /// <summary>Tasks that only read (measure); allowed even when policy forbids system clean-up.</summary>
    public static bool IsReadOnly(string task) => task == Analyze;
}

public sealed record ElevatedRequest
{
    public required string Id { get; init; }
    public required string Task { get; init; }
    public Dictionary<string, string> Args { get; init; } = [];
}

public sealed record TaskResult
{
    public bool Ok { get; init; }
    public long BytesFreed { get; init; }
    public string Summary { get; init; } = "";
    public List<string> Details { get; init; } = [];
    /// <summary>For "analyze": task id → bytes it would free (−1 when unknown).</summary>
    public Dictionary<string, long> Measurements { get; init; } = [];

    public static TaskResult Fail(string summary) => new() { Ok = false, Summary = summary };
}

public sealed record ElevatedMessage
{
    /// <summary>"progress", "result" or "hello".</summary>
    public required string Type { get; init; }
    public string? RequestId { get; init; }
    public string? Text { get; init; }
    public TaskResult? Result { get; init; }
}

/// <summary>Runs one task; implemented by ArkCleanup.Windows (real) and by fakes in tests and the sample.</summary>
public interface ISystemTaskRunner
{
    Task<TaskResult> RunAsync(string task, IReadOnlyDictionary<string, string> args, IProgress<string> progress, CancellationToken cancel);
}

/// <summary>Line-delimited JSON over any stream (a named pipe in production, a memory pipe in tests).</summary>
public static class Wire
{
    public const int MaxLine = 1 << 20;

    public static async Task WriteAsync<T>(Stream stream, T message, JsonTypeInfo<T> type, CancellationToken cancel = default)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, type);
        await stream.WriteAsync(bytes, cancel).ConfigureAwait(false);
        await stream.WriteAsync("\n"u8.ToArray(), cancel).ConfigureAwait(false);
        await stream.FlushAsync(cancel).ConfigureAwait(false);
    }

    public static async Task<T?> ReadAsync<T>(StreamReader reader, JsonTypeInfo<T> type, CancellationToken cancel = default) where T : class
    {
        string? line = await reader.ReadLineAsync(cancel).ConfigureAwait(false);
        if (line is null) return null;
        if (line.Length > MaxLine) throw new InvalidDataException("Message too long.");
        return JsonSerializer.Deserialize(line, type);
    }
}

/// <summary>
/// The elevated side. Reads requests, refuses anything not on the list or not allowed by policy, runs the
/// task, streams progress, returns the result, writes the audit log, and stops at "bye" or end of stream.
/// </summary>
public sealed class ElevatedWorker(ISystemTaskRunner runner, ArkCleanupPolicy policy, AuditLog audit)
{
    public async Task ServeAsync(Stream pipe, CancellationToken cancel = default)
    {
        using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        await Wire.WriteAsync(pipe, new ElevatedMessage { Type = "hello", Text = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture) }, ArkCleanupJson.Default.ElevatedMessage, cancel).ConfigureAwait(false);
        while (!cancel.IsCancellationRequested)
        {
            ElevatedRequest? req;
            try { req = await Wire.ReadAsync(reader, ArkCleanupJson.Default.ElevatedRequest, cancel).ConfigureAwait(false); }
            catch (JsonException) { break; }
            catch (InvalidDataException) { break; }
            if (req is null || req.Task == "bye") break;
            var result = await HandleAsync(pipe, req, cancel).ConfigureAwait(false);
            await Wire.WriteAsync(pipe, new ElevatedMessage { Type = "result", RequestId = req.Id, Result = result }, ArkCleanupJson.Default.ElevatedMessage, cancel).ConfigureAwait(false);
        }
    }

    private async Task<TaskResult> HandleAsync(Stream pipe, ElevatedRequest req, CancellationToken cancel)
    {
        string? refusal = Check(req);
        if (refusal is not null)
        {
            audit.Write(new AuditRecord { Action = "system-task", Rule = req.Task, Outcome = "refused", Reason = refusal });
            return TaskResult.Fail(refusal);
        }
        var progress = new PipeProgress(pipe, req.Id, cancel);
        TaskResult result;
        try
        {
            result = await runner.RunAsync(req.Task, req.Args, progress, cancel).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { result = TaskResult.Fail("Stopped."); }
        catch (Exception ex) { result = TaskResult.Fail("The task failed: " + ex.Message); }
        await progress.DrainAsync().ConfigureAwait(false);
        audit.Write(new AuditRecord
        {
            Action = "system-task",
            Rule = req.Task,
            Bytes = result.BytesFreed,
            Outcome = result.Ok ? "done" : "failed",
            Reason = result.Summary,
        });
        return result;
    }

    /// <summary>Why a request is refused (unknown task, bad arguments, policy), or null when it may run.</summary>
    public string? Check(ElevatedRequest req)
    {
        if (!SystemTaskIds.All.Contains(req.Task)) return $"Unknown task '{req.Task}'.";
        if (req.Args.Count > 16 || req.Args.Any(a => a.Key.Length > 64 || a.Value.Length > 4096)) return "Too many or too long arguments.";
        if (policy.ReportOnly && !SystemTaskIds.IsReadOnly(req.Task)) return "Your organisation has set ARK Cleanup to report only.";
        if (!policy.AllowSystemCleanup && !SystemTaskIds.IsReadOnly(req.Task)) return "Your organisation does not allow Windows-level clean-ups from ARK Cleanup.";
        if (req.Task == SystemTaskIds.UserProfiles && !policy.AllowProfileCleanup) return "Removing user profiles is turned off by your organisation's policy.";
        return null;
    }

    /// <summary>Sends progress lines in order without blocking the task.</summary>
    private sealed class PipeProgress(Stream pipe, string requestId, CancellationToken cancel) : IProgress<string>
    {
        private Task _tail = Task.CompletedTask;
        private readonly object _gate = new();

        public void Report(string value)
        {
            lock (_gate)
                _tail = _tail.ContinueWith(_ => Wire.WriteAsync(pipe, new ElevatedMessage { Type = "progress", RequestId = requestId, Text = value }, ArkCleanupJson.Default.ElevatedMessage, cancel),
                    cancel, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        }

        public async Task DrainAsync()
        {
            Task t;
            lock (_gate) t = _tail;
            try { await t.ConfigureAwait(false); } catch (Exception) { }
        }
    }
}

/// <summary>The unelevated side of a connected pipe: send a task, follow its progress, get its result.</summary>
public sealed class ElevationSession : IAsyncDisposable
{
    private readonly Stream _pipe;
    private readonly StreamReader _reader;
    private readonly SemaphoreSlim _one = new(1, 1);
    private int _next;

    public ElevationSession(Stream pipe)
    {
        _pipe = pipe;
        _reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
    }

    /// <summary>Waits for the helper's hello (proves the elevated side is up and speaking the protocol).</summary>
    public async Task<bool> HandshakeAsync(CancellationToken cancel)
    {
        var hello = await Wire.ReadAsync(_reader, ArkCleanupJson.Default.ElevatedMessage, cancel).ConfigureAwait(false);
        return hello?.Type == "hello";
    }

    public async Task<TaskResult> RunAsync(string task, IReadOnlyDictionary<string, string>? args = null, IProgress<string>? progress = null, CancellationToken cancel = default)
    {
        await _one.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            string id = Interlocked.Increment(ref _next).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var req = new ElevatedRequest { Id = id, Task = task, Args = args is null ? [] : new Dictionary<string, string>(args) };
            await Wire.WriteAsync(_pipe, req, ArkCleanupJson.Default.ElevatedRequest, cancel).ConfigureAwait(false);
            while (true)
            {
                var msg = await Wire.ReadAsync(_reader, ArkCleanupJson.Default.ElevatedMessage, cancel).ConfigureAwait(false)
                          ?? throw new IOException("The administrator helper closed the connection.");
                if (msg.RequestId != id) continue;
                if (msg.Type == "progress" && msg.Text is not null) progress?.Report(msg.Text);
                else if (msg.Type == "result") return msg.Result ?? TaskResult.Fail("No result.");
            }
        }
        finally { _one.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        try { await Wire.WriteAsync(_pipe, new ElevatedRequest { Id = "0", Task = "bye" }, ArkCleanupJson.Default.ElevatedRequest).ConfigureAwait(false); }
        catch (Exception) { }
        _reader.Dispose();
        await _pipe.DisposeAsync().ConfigureAwait(false);
        _one.Dispose();
    }
}
