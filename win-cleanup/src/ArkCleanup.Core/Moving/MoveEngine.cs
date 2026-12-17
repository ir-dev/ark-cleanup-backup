using System.Security.Cryptography;
using ArkCleanup.Audit;

namespace ArkCleanup.Moving;

/// <summary>Everything a move needs besides the job.</summary>
public sealed class MoveOptions
{
    public required IMoveTargetSource Source { get; init; }
    public required MoveStore Store { get; init; }
    public ILocalRemover Remover { get; init; } = new FileRemover();
    public IPowerStatus Power { get; init; } = NoPower.Instance;
    public IKeepAwake KeepAwake { get; init; } = NoKeepAwake.Instance;
    public TimeProvider Time { get; init; } = TimeProvider.System;
    public Func<double?> LinkMbps { get; init; } = () => null;
    /// <summary>The drive's speed check, used for the time left until the move has measured its own speed.</summary>
    public SpeedProfile? Probe { get; init; }
    /// <summary>How the engine waits between tries when the drive is gone (2, 4, 8, 15, 30, 30… s). Tests shorten it.</summary>
    public Func<TimeSpan, CancellationToken, Task>? Delay { get; init; }
    public Action<AuditRecord>? Audit { get; init; }
    /// <summary>Bytes per write call inside a chunk, so the speed is sampled smoothly.</summary>
    public int Block { get; init; } = 256 * 1024;
    /// <summary>
    /// Back up by itself: asked before every chunk and every file; true stops the run cleanly, keeping the journal (a
    /// move started by hand takes over, or the charger was unplugged).
    /// </summary>
    public Func<bool>? Yield { get; init; }
    /// <summary>The drive's index when the caller has read it already (a backup run reads it to pick the files). The engine adds to this very object.</summary>
    public DriveIndex? Index { get; init; }
    /// <summary>How long a move started by hand waits for a running backup to stop after its current chunk.</summary>
    public TimeSpan BackupWait { get; init; } = TimeSpan.FromMinutes(2);
}

public enum MovePhase { Connecting, Moving, WaitingForDrive, Paused, PausedForBattery, Finished }

/// <summary>One row of the moving screen.</summary>
public sealed record MoveFileView(string Name, long Size, MoveState State, int Percent, string? Reason);

/// <summary>What the moving screen shows, once a second and at every change.</summary>
public sealed record MoveSnapshot
{
    public MovePhase Phase { get; init; }
    public IReadOnlyList<MoveFileView> Files { get; init; } = [];
    public long BytesDone { get; init; }
    public long BytesTotal { get; init; }
    public double ThroughputBps { get; init; }
    public EtaRange? Eta { get; init; }
    public IReadOnlyList<string> Advice { get; init; } = [];
}

/// <summary>How a move ended.</summary>
public sealed record MoveSummary
{
    public int Moved { get; init; }
    public long BytesFreed { get; init; }
    public IReadOnlyList<(string Reason, int Count)> Stayed { get; init; } = [];
    public bool Stopped { get; init; }
    public bool DriveFull { get; init; }
    public bool Recycled { get; init; }
    public required string Folder { get; init; }
    public required string Drive { get; init; }
    /// <summary>A backup: the originals stayed, so nothing was freed.</summary>
    public bool Kept { get; init; }
    /// <summary>A backup that stopped cleanly before the end (a move took over, the conditions changed): it carries on at the next run.</summary>
    public bool Yielded { get; init; }
    /// <summary>A backup whose drive went away: the next run tries again.</summary>
    public bool DriveLost { get; init; }
    /// <summary>Files that failed (not the ones skipped because they changed or went away).</summary>
    public int Failed { get; init; }
    /// <summary>The drive is a cloud folder on this PC: <see cref="BytesFreed"/> counts only files that are online-only already.</summary>
    public bool Cloud { get; init; }
    /// <summary>The sizes of the files moved (a cloud folder's done text says this, since the room comes back later).</summary>
    public long BytesMoved { get; init; }
}

/// <summary>Pause, Carry on and Stop, from the screen to the engine.</summary>
public sealed class MoveControl
{
    private readonly object _gate = new();
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool IsPaused { get; private set; }
    public bool StopRequested { get; private set; }

    public void Pause() => Set(() => IsPaused = true);
    public void Resume() => Set(() => IsPaused = false);
    public void Stop() => Set(() => StopRequested = true);

    private void Set(Action change)
    {
        TaskCompletionSource old;
        lock (_gate)
        {
            change();
            old = _changed;
            _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        old.TrySetResult();
    }

    /// <summary>Returns when Pause/Carry on/Stop is pressed, or after <paramref name="timeout"/>.</summary>
    public async Task WaitAsync(TimeSpan timeout, CancellationToken ct)
    {
        Task changed;
        lock (_gate) changed = _changed.Task;
        await Task.WhenAny(changed, Task.Delay(timeout, ct)).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
    }
}

/// <summary>Pause or Stop arrived between two steps.</summary>
public sealed class MoveInterruptedException : Exception
{
    public MoveInterruptedException() { }
    public MoveInterruptedException(string message) : base(message) { }
    public MoveInterruptedException(string message, Exception inner) : base(message, inner) { }
    public bool Stop { get; init; }
    /// <summary>A backup giving way (<see cref="MoveOptions.Yield"/>): the journal stays as it is.</summary>
    public bool Yield { get; init; }
}

/// <summary>
/// The drive refused the remembered password (FTP 530) when connecting again: the move is left paused, and Carry on
/// asks for the password (SPEC.md, "Quitting and closing the screen"). It never fails the move.
/// </summary>
public sealed class MoveNeedsSignInException : Exception
{
    public MoveNeedsSignInException() : base(MoveWords.WrongPassword) { }
    public MoveNeedsSignInException(string message) : base(message) { }
    public MoveNeedsSignInException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>This file stays on the PC, for <see cref="Exception.Message"/> (one of the SPEC.md reasons).</summary>
public sealed class MoveSkippedException : Exception
{
    public MoveSkippedException() { }
    public MoveSkippedException(string message) : base(message) { }
    public MoveSkippedException(string message, Exception inner) : base(message, inner) { }
    public MoveState State { get; init; } = MoveState.Skipped;
    /// <summary>Delete the unfinished copy on the drive (false once the copy is checked: it stays).</summary>
    public bool DeletePart { get; init; } = true;
}

/// <summary>
/// "Move to a drive" (move-spec/SPEC.md, "The move"): one file at a time, biggest first. Each is copied in 4 MiB
/// chunks with a SHA-256 per chunk, read back and compared (bad chunks written again once), given its real name,
/// dated, and only then removed from this PC; the drive's index and the Moved list are written after each file.
/// The journal lets a move carry on after Pause, a lost drive, a closed app or a restart.
/// A backup (<see cref="MoveJob.Keep"/>) is the same journal, chunks and check, but the original stays:
/// … → checking → safe → done, recorded in the index with "kept": true (SPEC.md, "Back up by itself").
/// </summary>
public sealed class MoveEngine(MoveOptions o)
{
    private static readonly int[] Backoff = [2, 4, 8, 15, 30];
    private readonly object _gate = new();
    private readonly Queue<double> _writeSamples = new();
    private readonly Queue<double> _readSamples = new();
    private IMoveTarget? _target;
    private DriveIndex? _index;
    private MoveJob? _job;
    private IProgress<MoveSnapshot>? _progress;
    private long _counted;
    private long _lastTick;
    private long _lastByte;
    private long _lastSave;
    private long _lastPower;
    private bool _checking;
    private long _checkedOfCurrent;
    private bool _batteryPaused;
    private int _keptPending;
    private long _lastIndexWrite;
    private bool _cloud;
    private long _cloudFreed;
    private volatile MovePhase _phase = MovePhase.Connecting;

    /// <summary>
    /// A new move: each file's size and date as they are now, its place on the drive, biggest first (same size: by path).
    /// <paramref name="relative"/> gives what <see cref="MoveCore.RemotePath"/> is passed for a file (<see cref="DriveFiles.Relative"/> on Windows).
    /// </summary>
    public static MoveJob Plan(DriveRecord drive, string device, IEnumerable<(string Path, string? FindingId)> files, Func<string, string> relative,
        TimeProvider time, bool recycle = false)
    {
        var items = new List<MoveItem>();
        foreach (var (path, finding) in files)
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || items.Any(i => string.Equals(i.Source, fi.FullName, StringComparison.OrdinalIgnoreCase))) continue;
            string rel = relative(fi.FullName);
            items.Add(new MoveItem
            {
                Source = fi.FullName, Relative = rel, Remote = MoveCore.RemotePath(device, rel), Size = fi.Length,
                Mtime = DriveFiles.Ms(fi.LastWriteTimeUtc), FindingId = finding,
            });
        }
        items = [.. items.OrderByDescending(i => i.Size).ThenBy(i => i.Source, StringComparer.Ordinal)];
        return new MoveJob
        {
            Id = time.GetUtcNow().ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..6],
            DriveId = drive.Id, DriveLabel = drive.Label, Device = device, Started = DriveFiles.Iso(time.GetUtcNow()), Recycle = recycle, Files = items,
        };
    }

    public async Task<MoveSummary> RunAsync(MoveJob job, MoveControl control, IProgress<MoveSnapshot>? progress, CancellationToken ct)
    {
        _job = job;
        _progress = progress;
        _lastTick = _lastByte = o.Time.GetTimestamp();
        using var awake = o.KeepAwake.Begin();
        using var timer = o.Time.CreateTimer(_ => Tick(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        job.Status = "running";
        Save(force: true);
        _index = o.Index;
        _lastIndexWrite = o.Time.GetTimestamp();
        bool stopped = false, full = false, yielded = false, lost = false;
        // A move by hand takes over: it holds move.lock, and a running backup (this process or the background one)
        // stops after its current chunk. The backup holds backup.lock for its whole run (BackupRunner).
        using var moveLock = job.Keep ? null : o.Store.TryLock(MoveStore.MoveLock);
        try
        {
            if (!job.Keep) await WaitForBackupAsync(ct).ConfigureAwait(false);
            _target = await ConnectAsync(job, control, first: true, ct).ConfigureAwait(false);
            if (job.Keep) lost = _target is null;
            else stopped = _target is null;
            foreach (var f in job.Files)
            {
                if (stopped || full || yielded || lost) break;
                if (f.IsFinished) continue;
                int failures = 0;
                while (true)
                {
                    await WaitWhilePausedAsync(control, ct).ConfigureAwait(false);
                    if (control.StopRequested) { stopped = true; break; }
                    if (o.Yield?.Invoke() == true) { yielded = true; break; }
                    _phase = MovePhase.Moving;
                    try
                    {
                        await MoveOneAsync(job, f, control, ct).ConfigureAwait(false);
                        break;
                    }
                    catch (MoveInterruptedException ie)
                    {
                        Save(force: true);
                        if (ie.Yield) { yielded = true; break; }
                        if (!ie.Stop) continue;
                        if (f.State < MoveState.Safe) { await DeletePartQuietly(f, ct).ConfigureAwait(false); Reset(f); }
                        stopped = true;
                        break;
                    }
                    catch (MoveSkippedException sk)
                    {
                        if (sk.DeletePart) await DeletePartQuietly(f, ct).ConfigureAwait(false);
                        Finish(job, f, sk.State, sk.Message);
                        break;
                    }
                    catch (FileTooBigForDriveException)
                    {
                        await DeletePartQuietly(f, ct).ConfigureAwait(false);
                        Finish(job, f, MoveState.Skipped, MoveWords.ReasonFat);
                        break;
                    }
                    catch (DriveFullException)
                    {
                        await DeletePartQuietly(f, ct).ConfigureAwait(false);
                        Reset(f);
                        Finish(job, f, MoveState.Failed, MoveWords.ReasonFull);
                        full = true;
                        break;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or InvalidOperationException
                                                  && !ct.IsCancellationRequested)
                    {
                        if (ex is DriveGoneException || !await ReachableAsync(ct).ConfigureAwait(false))
                        {
                            // A backup never waits for its drive: it ends here and the next run carries on from the journal.
                            if (job.Keep) { Save(force: true); lost = true; break; }
                            _target = await ConnectAsync(job, control, first: false, ct).ConfigureAwait(false);
                            if (_target is null) { stopped = true; break; }
                            continue;
                        }
                        if (++failures < 2) continue;
                        await DeletePartQuietly(f, ct).ConfigureAwait(false);
                        Finish(job, f, MoveState.Failed, MoveWords.ReasonRejected);
                        break;
                    }
                }
            }
            // Kept files: the index is written every 20 files or 60 s, and here at the end of the run. An entry lost
            // costs only a second check, so a drive that just went away does not fail the run for this.
            try { await FlushIndexAsync(ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or InvalidOperationException) { }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            job.Status = "paused";       // the app is closing: the journal carries on next time
            Save(force: true);
            throw;
        }
        finally
        {
            if (_target is not null) { try { await _target.DisposeAsync().ConfigureAwait(false); } catch (Exception) { } }
            _target = null;
        }

        if (job.Keep)
        {
            // A backup keeps its journal as it is: whatever is unfinished carries on at the next run, from the last checked chunk.
            job.Status = job.Files.All(f => f.IsFinished) ? "finished" : "paused";
        }
        else
        {
            foreach (var f in job.Files.Where(f => !f.IsFinished))
            {
                Reset(f);
                f.State = MoveState.Skipped;
                f.Reason = full ? MoveWords.ReasonFull : MoveWords.ReasonStopped;
            }
            job.Status = stopped ? "stopped" : "finished";
        }
        _phase = MovePhase.Finished;
        Save(force: true);
        var summary = Summarise(job, stopped, full) with { Yielded = yielded, DriveLost = lost, Cloud = _cloud };
        if (_cloud && !job.Recycle && !job.Keep) summary = summary with { BytesFreed = _cloudFreed };
        // A backup run may be several journals in a row: BackupRunner writes its one "backup-summary".
        if (!job.Keep)
            o.Audit?.Invoke(new AuditRecord
            {
                Action = "move-summary", Bytes = summary.BytesFreed, Mode = job.Recycle ? "recycle" : "permanent",
                Outcome = full ? "drive-full" : stopped ? "stopped" : "done", Destination = job.DriveLabel,
                Reason = $"{summary.Moved} moved, {summary.Stayed.Sum(s => s.Count)} stayed",
            });
        Report();
        return summary;
    }

    private static MoveSummary Summarise(MoveJob job, bool stopped, bool full) => new()
    {
        Moved = job.Files.Count(f => f.State == MoveState.Done),
        BytesFreed = job.Recycle || job.Keep ? 0 : job.Files.Where(f => f.State == MoveState.Done).Sum(f => f.Size),
        BytesMoved = job.Files.Where(f => f.State == MoveState.Done).Sum(f => f.Size),
        Stayed = job.Files.Where(f => f.State is MoveState.Failed or MoveState.Skipped)
            .GroupBy(f => f.Reason ?? MoveWords.ReasonRejected, StringComparer.Ordinal).Select(g => (g.Key, g.Count())).ToList(),
        Failed = job.Files.Count(f => f.State == MoveState.Failed),
        Stopped = stopped, DriveFull = full, Recycled = job.Recycle, Kept = job.Keep,
        Folder = MoveCore.DeviceFolder(job.Device), Drive = job.DriveLabel,
    };

    /// <summary>A move by hand waits here until a running backup has let go of the drive (it stops after its current chunk).</summary>
    private async Task WaitForBackupAsync(CancellationToken ct)
    {
        long start = o.Time.GetTimestamp();
        while (o.Store.IsLocked(MoveStore.BackupLock) && o.Time.GetElapsedTime(start) < o.BackupWait)
            await Task.Delay(100, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------------------------------ one file

    private async Task MoveOneAsync(MoveJob job, MoveItem f, MoveControl control, CancellationToken ct)
    {
        var t = _target!;
        if (f.State == MoveState.Removed) { await RecordAsync(job, f, ct).ConfigureAwait(false); return; }

        var fi = new FileInfo(f.Source);
        if (!fi.Exists) throw new MoveSkippedException(MoveWords.ReasonMissing) { DeletePart = f.State < MoveState.Safe };
        long size = fi.Length, mtime = DriveFiles.Ms(fi.LastWriteTimeUtc);

        if (f.State == MoveState.Safe)
        {
            if (f.Final is not null && size == f.Size && mtime == f.Mtime && await t.SizeAsync(f.Final, ct).ConfigureAwait(false) == f.Size)
            {
                if (job.Keep) await RecordKeptAsync(job, f, ct).ConfigureAwait(false);
                else await RemoveAsync(job, f, ct).ConfigureAwait(false);
                return;
            }
            Reset(f);
        }
        if (f.State == MoveState.Waiting || size != f.Size || mtime != f.Mtime)
        {
            if (f.State != MoveState.Waiting) await DeletePartQuietly(f, ct).ConfigureAwait(false);   // changed since: start again from 0
            Reset(f);
            f.Size = size;
            f.Mtime = mtime;
        }
        if (MoveCore.IsFat(t.FileSystem) && f.Size > MoveCore.FatLimit) throw new MoveSkippedException(MoveWords.ReasonFat) { DeletePart = false };

        string dir = Dir(f.Remote);
        string part = PartOf(f);
        await t.EnsureFolderAsync(dir, ct).ConfigureAwait(false);

        string? checkPath = null;
        bool atFinal = false;
        if (f.State is MoveState.Copied or MoveState.Checking)
        {
            if (f.Sha256 is not null && f.Chunks.Count == MoveCore.ChunkCount(f.Size))
            {
                if (await t.SizeAsync(part, ct).ConfigureAwait(false) == f.Size) checkPath = part;
                else if (await t.SizeAsync(f.Final ?? f.Remote, ct).ConfigureAwait(false) == f.Size) { checkPath = f.Final ?? f.Remote; atFinal = true; }   // renamed just before the app stopped
            }
            if (checkPath is null) Reset(f);
        }
        if (checkPath is null)
        {
            await CopyAsync(f, part, control, ct).ConfigureAwait(false);
            checkPath = part;
        }

        f.State = MoveState.Checking;
        Save(force: true);
        var bad = await VerifyAsync(f, checkPath, control, ct).ConfigureAwait(false);
        if (bad.Count > 0 && f.Linked && !atFinal)
        {
            // The copy is a second name for the original: writing "the bad chunks again" would write into the original.
            // Drop the link and make a plain copy instead.
            await t.DeleteAsync(part, ct).ConfigureAwait(false);
            Reset(f);
            await CopyAsync(f, part, control, ct, link: false).ConfigureAwait(false);
            f.State = MoveState.Checking;
            Save(force: true);
            bad = await VerifyAsync(f, part, control, ct).ConfigureAwait(false);
        }
        if (bad.Count > 0 && atFinal)
        {
            // Not the copy this move made: copy afresh; the name is taken, so it ends up as "name (2)".
            Reset(f);
            await CopyAsync(f, part, control, ct).ConfigureAwait(false);
            checkPath = part;
            atFinal = false;
            f.State = MoveState.Checking;
            Save(force: true);
            bad = await VerifyAsync(f, part, control, ct).ConfigureAwait(false);
        }
        if (bad.Count > 0)
        {
            await RepairAsync(f, part, bad, ct).ConfigureAwait(false);
            bad = await VerifyAsync(f, part, control, ct).ConfigureAwait(false);
            if (bad.Count > 0) throw new MoveSkippedException(MoveWords.ReasonMismatch) { State = MoveState.Failed };
        }

        string final = atFinal ? checkPath : await FinishNameAsync(f, part, ct).ConfigureAwait(false);
        await t.SetModifiedAsync(final, DriveFiles.FromMs(f.Mtime), ct).ConfigureAwait(false);
        f.Final = final;
        f.State = MoveState.Safe;
        Save(force: true);
        Report();
        if (job.Keep) await RecordKeptAsync(job, f, ct).ConfigureAwait(false);
        else await RemoveAsync(job, f, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Step 2: copy into the part file from where the journal and the drive agree, hashing each chunk. In a cloud folder
    /// on the same disk the part file is a hard link to the original instead (no extra room); the chunk hashes still
    /// come from reading the file. A backup never links: its copy must stay as it is when the original is edited.
    /// </summary>
    private async Task CopyAsync(MoveItem f, string part, MoveControl control, CancellationToken ct, bool link = true)
    {
        var t = _target!;
        long from = 0;
        if (f.Linked)
        {
            // A link left by a try that did not finish: remove that name (never the file) and start again.
            await t.DeleteAsync(part, ct).ConfigureAwait(false);
            Reset(f);
        }
        if (f.State == MoveState.Copying)
            from = MoveCore.ResumeFrom(f.Offset, await t.SizeAsync(part, ct).ConfigureAwait(false));
        int keep = (int)Math.Min(from / MoveCore.Chunk, f.Chunks.Count);
        from = (long)keep * MoveCore.Chunk;

        using var whole = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[MoveCore.Chunk];
        var local = OpenLocal(f.Source);
        await using (local.ConfigureAwait(false))
        {
            // The chunks before the resume point keep their hashes; the whole-file hash is rebuilt from the local file.
            for (int i = 0; i < keep; i++)
            {
                int n = await ReadLocalAsync(local, buf, ChunkLength(f.Size, i), ct).ConfigureAwait(false);
                whole.AppendData(buf, 0, n);
                if (!string.Equals(Hex(buf.AsSpan(0, n)), f.Chunks[i], StringComparison.Ordinal))
                {
                    keep = 0;
                    from = 0;
                    whole.GetHashAndReset();
                    break;
                }
            }
            f.Chunks.RemoveRange(keep, f.Chunks.Count - keep);
            f.Offset = from;
            f.Sha256 = null;
            f.State = MoveState.Copying;
            if (link && from == 0 && _job is { Keep: false } && t is ILinkTarget lt && f.Size > 0)
            {
                f.Linked = true;                    // in the journal before the link exists, so it is never mistaken for a part file
                Save(force: true);
                if (!await lt.TryLinkAsync(f.Source, part, ct).ConfigureAwait(false)) f.Linked = false;
            }
            Save(force: true);
            Report();
            local.Seek(from, SeekOrigin.Begin);

            var w = f.Linked ? null : await t.OpenWriteAsync(part, from, ct).ConfigureAwait(false);
            try
            {
                while (f.Offset < f.Size)
                {
                    Interrupt(control);
                    int want = ChunkLength(f.Size, f.Chunks.Count);
                    int n = await ReadLocalAsync(local, buf, want, ct).ConfigureAwait(false);
                    if (n < want) throw new MoveSkippedException(MoveWords.ReasonChanged);
                    if (w is null) Count(n);
                    else
                    {
                        for (int off = 0; off < n; off += o.Block)
                        {
                            int len = Math.Min(o.Block, n - off);
                            await w.WriteAsync(buf.AsMemory(off, len), ct).ConfigureAwait(false);
                            Count(len);
                        }
                        await w.CommitAsync(ct).ConfigureAwait(false);
                    }
                    whole.AppendData(buf, 0, n);
                    f.Chunks.Add(Hex(buf.AsSpan(0, n)));
                    f.Offset += n;
                    Save(force: false);
                }
                if (Changed(f)) throw new MoveSkippedException(MoveWords.ReasonChanged);
                if (w is not null) await w.CompleteAsync(f.Size, ct).ConfigureAwait(false);
            }
            finally
            {
                if (w is not null) await w.DisposeAsync().ConfigureAwait(false);
            }
        }
        f.Sha256 = Convert.ToHexStringLower(whole.GetHashAndReset());
        f.State = MoveState.Copied;
        Save(force: true);
    }

    /// <summary>Step 3: read the copy back; the chunks whose SHA-256 differs from the recorded one.</summary>
    private async Task<List<int>> VerifyAsync(MoveItem f, string path, MoveControl control, CancellationToken ct)
    {
        var t = _target!;
        var bad = new List<int>();
        long remote = await t.SizeAsync(path, ct).ConfigureAwait(false);
        int count = (int)MoveCore.ChunkCount(f.Size);
        var buf = new byte[MoveCore.Chunk];
        _checking = true;
        _checkedOfCurrent = 0;
        try
        {
            if (remote >= 0)
            {
                var s = await t.OpenReadAsync(path, 0, ct).ConfigureAwait(false);
                await using (s.ConfigureAwait(false))
                {
                    for (int i = 0; i < count; i++)
                    {
                        Interrupt(control);
                        int want = ChunkLength(f.Size, i);
                        int n = await ReadRemoteAsync(s, buf, want, ct).ConfigureAwait(false);
                        if (n < want) { for (int j = i; j < count; j++) bad.Add(j); break; }
                        if (!string.Equals(Hex(buf.AsSpan(0, n)), f.Chunks[i], StringComparison.Ordinal)) bad.Add(i);
                        _checkedOfCurrent += n;
                    }
                }
            }
            else for (int j = 0; j < count; j++) bad.Add(j);
            if (remote != f.Size && bad.Count == 0) bad.Add(Math.Max(0, count - 1));     // too long: rewrite the end, which cuts it off
        }
        finally { _checking = false; }
        return bad;
    }

    /// <summary>Writes the bad chunks again: in place on a folder, from the first bad chunk on (REST) over FTP.</summary>
    private async Task RepairAsync(MoveItem f, string part, List<int> bad, CancellationToken ct)
    {
        var t = _target!;
        var buf = new byte[MoveCore.Chunk];
        var local = OpenLocal(f.Source);
        await using (local.ConfigureAwait(false))
        {
            if (t.CanRewriteInPlace)
            {
                foreach (int i in bad)
                {
                    long at = (long)i * MoveCore.Chunk;
                    local.Seek(at, SeekOrigin.Begin);
                    int n = await ReadLocalAsync(local, buf, ChunkLength(f.Size, i), ct).ConfigureAwait(false);
                    if (n > 0 && !string.Equals(Hex(buf.AsSpan(0, n)), f.Chunks[i], StringComparison.Ordinal)) throw new MoveSkippedException(MoveWords.ReasonChanged);
                    var w = await t.OpenWriteAsync(part, Math.Min(at, Math.Max(0, await t.SizeAsync(part, ct).ConfigureAwait(false))), ct).ConfigureAwait(false);
                    await using (w.ConfigureAwait(false))
                    {
                        await w.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                        await w.CommitAsync(ct).ConfigureAwait(false);
                        await w.CompleteAsync(f.Size, ct).ConfigureAwait(false);
                    }
                    Count(n);
                }
                return;
            }
            long remote = await t.SizeAsync(part, ct).ConfigureAwait(false);
            int first = remote > f.Size || remote < 0 ? 0 : bad.Min();
            long start = Math.Min((long)first * MoveCore.Chunk, Math.Max(0, remote));
            first = (int)(start / MoveCore.Chunk);
            start = (long)first * MoveCore.Chunk;
            local.Seek(start, SeekOrigin.Begin);
            var wr = await t.OpenWriteAsync(part, start, ct).ConfigureAwait(false);
            await using (wr.ConfigureAwait(false))
            {
                for (int i = first; i < MoveCore.ChunkCount(f.Size); i++)
                {
                    int n = await ReadLocalAsync(local, buf, ChunkLength(f.Size, i), ct).ConfigureAwait(false);
                    if (!string.Equals(Hex(buf.AsSpan(0, n)), f.Chunks[i], StringComparison.Ordinal)) throw new MoveSkippedException(MoveWords.ReasonChanged);
                    await wr.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    Count(n);
                }
                await wr.CommitAsync(ct).ConfigureAwait(false);
                await wr.CompleteAsync(f.Size, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Step 4: the real name; the same content already there counts as done; other content makes "name (2)".</summary>
    private async Task<string> FinishNameAsync(MoveItem f, string part, CancellationToken ct)
    {
        var t = _target!;
        string dir = Dir(f.Remote), name = NameOf(f.Remote);
        for (int n = 1; n < 1000; n++)
        {
            string candidate = dir + "/" + (n == 1 ? name : MoveCore.CollisionName(name, n));
            if (await t.RenameAsync(part, candidate, ct).ConfigureAwait(false)) return candidate;
            if (await t.SizeAsync(candidate, ct).ConfigureAwait(false) == f.Size
                && string.Equals(await DriveFiles.HashAsync(t, candidate, ct).ConfigureAwait(false), f.Sha256, StringComparison.Ordinal))
            {
                await t.DeleteAsync(part, ct).ConfigureAwait(false);
                return candidate;
            }
        }
        throw new IOException(MoveWords.ReasonRejected);
    }

    /// <summary>Step 5: remove the original, for good, if it is still exactly what was copied.</summary>
    private async Task RemoveAsync(MoveJob job, MoveItem f, CancellationToken ct)
    {
        var fi = new FileInfo(f.Source);
        if (fi.Exists)
        {
            if (fi.Length != f.Size || DriveFiles.Ms(fi.LastWriteTimeUtc) != f.Mtime)
                throw new MoveSkippedException(MoveWords.ReasonChanged) { DeletePart = false };
            // The "copy" must not be the original itself (SPEC.md "On the drive", Links): then there is nothing to keep.
            if (FolderTarget.IsOriginal(_target!, f.Remote, f.Source))
                throw new MoveSkippedException(MoveWords.ReasonRejected) { State = MoveState.Failed, DeletePart = false };
            string? reason = o.Remover.Remove(f.Source);
            if (reason is not null) throw new MoveSkippedException(reason) { DeletePart = false };
        }
        f.State = MoveState.Removed;
        Save(force: true);
        await RecordAsync(job, f, ct).ConfigureAwait(false);
    }

    /// <summary>Step 6: the drive's index, the Moved list, the audit log.</summary>
    private async Task RecordAsync(MoveJob job, MoveItem f, CancellationToken ct)
    {
        var t = _target!;
        string final = f.Final ?? f.Remote;
        string prefix = MoveCore.Root + "/" + MoveCore.DeviceFolder(job.Device) + "/";
        string below = final.StartsWith(prefix, StringComparison.Ordinal) ? final[prefix.Length..] : final;
        string now = DriveFiles.Iso(o.Time.GetUtcNow());
        _index ??= await DriveFiles.ReadIndexAsync(t, job.Device, ct).ConfigureAwait(false);
        var old = _index.Files.FirstOrDefault(e => e.Remote == below);
        _index.Files.RemoveAll(e => e.Remote == below);
        // No "kept": the original is gone. Keys of the entry this replaces that this version does not know stay; what a
        // check noted about the old copy ("checked", "damaged") does not: this is a new copy, checked just now.
        _index.Files.Add(new DriveIndexEntry { Remote = below, Source = f.Source, Size = f.Size, Mtime = f.Mtime, Sha256 = f.Sha256 ?? "", Moved = now, Extra = BackupCheck.FreshExtra(old?.Extra) });
        await DriveFiles.WriteIndexAsync(t, _index with { Device = job.Device }, ct).ConfigureAwait(false);
        _keptPending = 0;
        _lastIndexWrite = o.Time.GetTimestamp();
        o.Store.AddMoved(new MovedRecord
        {
            Id = job.Id + "/" + job.Files.IndexOf(f), Name = Path.GetFileName(f.Source), Source = f.Source, Remote = final, DriveId = job.DriveId,
            DriveLabel = job.DriveLabel, Size = f.Size, Mtime = f.Mtime, Sha256 = f.Sha256 ?? "", Moved = now,
        });
        if (t is ILinkTarget cloud)
        {
            // The file is now in the cloud folder only: ask the sync app to keep it online-only. Its room counts as
            // "free again" only once that has happened (release.json keeps asking while it uploads).
            _cloud = true;
            if (CloudRelease.Queue(o.Store, cloud.Cloud, cloud.LocalPath(final), f.Size, job.DriveId, o.Time, kept: false)) _cloudFreed += f.Size;
        }
        o.Audit?.Invoke(new AuditRecord
        {
            Action = "move", FindingId = f.FindingId, Path = f.Source, Bytes = f.Size, Mode = job.Recycle ? "recycle" : "permanent",
            Outcome = "done", Destination = job.DriveLabel + ": " + final,
        });
        f.State = MoveState.Done;
        Save(force: true);
        Report();
    }

    /// <summary>
    /// A backup's last step: the original stays, and the index entry says "kept". The index itself is written at least
    /// every 20 files or 60 s and at the end of the run (SPEC.md, "On the drive").
    /// </summary>
    private async Task RecordKeptAsync(MoveJob job, MoveItem f, CancellationToken ct)
    {
        var t = _target!;
        string final = f.Final ?? f.Remote;
        string prefix = MoveCore.Root + "/" + MoveCore.DeviceFolder(job.Device) + "/";
        string below = final.StartsWith(prefix, StringComparison.Ordinal) ? final[prefix.Length..] : final;
        _index ??= await DriveFiles.ReadIndexAsync(t, job.Device, ct).ConfigureAwait(false);
        var old = _index.Files.FirstOrDefault(e => e.Remote == below);
        _index.Files.RemoveAll(e => e.Remote == below);
        _index.Files.Add(new DriveIndexEntry
        {
            Remote = below, Source = f.Source, Size = f.Size, Mtime = f.Mtime, Sha256 = f.Sha256 ?? "", Moved = DriveFiles.Iso(o.Time.GetUtcNow()),
            Kept = true, Extra = BackupCheck.FreshExtra(old?.Extra),
        });
        _keptPending++;
        if (_keptPending >= 20 || o.Time.GetElapsedTime(_lastIndexWrite).TotalSeconds >= 60) await FlushIndexAsync(ct).ConfigureAwait(false);
        if (t is ILinkTarget cloud)
        {
            // A backup into a cloud folder is a second copy on this disk until the sync app has uploaded it: ask for it
            // to be online-only then. It never counts as "free again" (the original is still here).
            _cloud = true;
            CloudRelease.Queue(o.Store, cloud.Cloud, cloud.LocalPath(final), f.Size, job.DriveId, o.Time, kept: true);
        }
        // No audit line per copied file (a first backup is thousands of files and removes nothing): the run's summary
        // and every file that failed are logged.
        f.State = MoveState.Done;
        Save(force: true);
        Report();
    }

    private async Task FlushIndexAsync(CancellationToken ct)
    {
        if (_keptPending == 0 || _index is null || _target is null || _job is null) return;
        await DriveFiles.WriteIndexAsync(_target, _index with { Device = _job.Device }, ct).ConfigureAwait(false);
        _keptPending = 0;
        _lastIndexWrite = o.Time.GetTimestamp();
    }

    private void Finish(MoveJob job, MoveItem f, MoveState state, string reason)
    {
        f.State = state;
        f.Reason = reason;
        Save(force: true);
        o.Audit?.Invoke(new AuditRecord
        {
            Action = job.Keep ? "backup" : "move", FindingId = f.FindingId, Path = f.Source, Bytes = f.Size, Outcome = state == MoveState.Failed ? "failed" : "skipped",
            Reason = reason, Destination = job.DriveLabel,
        });
        Report();
    }

    private static void Reset(MoveItem f)
    {
        f.State = MoveState.Waiting;
        f.Offset = 0;
        f.Chunks.Clear();
        f.Sha256 = null;
        f.Final = null;
        f.Linked = false;
    }

    private async Task DeletePartQuietly(MoveItem f, CancellationToken ct)
    {
        if (_target is null) return;
        try { await _target.DeleteAsync(PartOf(f), ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { }
    }

    // ------------------------------------------------------------------------------------------ the drive coming and going

    /// <summary>Connects and checks the marker. When the drive is not there: "Waiting for the drive…", trying after 2, 4, 8, 15, 30, 30… s. Null when stopped.</summary>
    private async Task<IMoveTarget?> ConnectAsync(MoveJob job, MoveControl control, bool first, CancellationToken ct)
    {
        if (_target is not null) { try { await _target.DisposeAsync().ConfigureAwait(false); } catch (Exception) { } _target = null; }
        for (int attempt = 0; ; attempt++)
        {
            if (control.StopRequested) return null;
            if (job.Keep && (attempt > 0 || !first)) return null;      // a backup does not wait for its drive
            if (attempt > 0 || !first)
            {
                _phase = MovePhase.WaitingForDrive;
                Report();
                var wait = TimeSpan.FromSeconds(Backoff[Math.Min(attempt, Backoff.Length - 1)]);
                var delay = o.Delay is null ? control.WaitAsync(wait, ct) : o.Delay(wait, ct);
                await delay.ConfigureAwait(false);
                if (control.StopRequested) return null;
            }
            IMoveTarget? t = null;
            try
            {
                t = await o.Source.OpenAsync(ct).ConfigureAwait(false);
                var marker = await DriveFiles.ReadMarkerAsync(t, ct).ConfigureAwait(false);
                if (marker?.Id == job.DriveId)
                {
                    _phase = MovePhase.Moving;
                    _lastByte = o.Time.GetTimestamp();
                    return t;
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                if (t is not null) { try { await t.DisposeAsync().ConfigureAwait(false); } catch (Exception) { } }
                job.Status = "paused";
                _phase = MovePhase.Paused;
                Save(force: true);
                throw new MoveNeedsSignInException(MoveWords.WrongPassword, ex);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
            if (t is not null) { try { await t.DisposeAsync().ConfigureAwait(false); } catch (Exception) { } }
        }
    }

    /// <summary>
    /// Stop for a move that is not running (it was interrupted when the app quit): deletes its unfinished copies from
    /// the drive and closes the journal. The files stay on the PC. Only Stop cleans up.
    /// </summary>
    public static async Task StopUnfinishedAsync(MoveJob job, IMoveTarget? target, MoveStore store, CancellationToken ct)
    {
        foreach (var f in job.Files.Where(f => !f.IsFinished))
        {
            if (target is not null && f.State < MoveState.Safe)
            {
                try { await target.DeleteAsync(PartOf(f), ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException) { }
            }
            if (f.State == MoveState.Removed)
            {
                // The original is already gone: keep it findable for Bring back (the drive's index catches up next move).
                store.AddMoved(new MovedRecord
                {
                    Id = job.Id + "/" + job.Files.IndexOf(f), Name = Path.GetFileName(f.Source), Source = f.Source, Remote = f.Final ?? f.Remote,
                    DriveId = job.DriveId, DriveLabel = job.DriveLabel, Size = f.Size, Mtime = f.Mtime, Sha256 = f.Sha256 ?? "", Moved = job.Started,
                });
                f.State = MoveState.Done;
                continue;
            }
            f.State = MoveState.Skipped;                      // a checked copy (Safe) stays on the drive; the original stays here
            f.Reason = MoveWords.ReasonStopped;
        }
        job.Status = "stopped";
        store.SaveJob(job);
    }

    private async Task<bool> ReachableAsync(CancellationToken ct)
    {
        try { return _target is not null && await _target.IsReachableAsync(ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return false; }
    }

    private async Task WaitWhilePausedAsync(MoveControl control, CancellationToken ct)
    {
        while ((control.IsPaused || _batteryPaused) && !control.StopRequested)
        {
            _phase = control.IsPaused ? MovePhase.Paused : MovePhase.PausedForBattery;
            Save(force: true);
            Report();
            await control.WaitAsync(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
        }
    }

    private void Interrupt(MoveControl control)
    {
        if (control.StopRequested) throw new MoveInterruptedException { Stop = true };
        if (o.Yield?.Invoke() == true) throw new MoveInterruptedException { Yield = true };
        if (control.IsPaused || _batteryPaused) throw new MoveInterruptedException();
    }

    // ------------------------------------------------------------------------------------------ speed, time left, advice

    private void Count(int bytes)
    {
        Interlocked.Add(ref _counted, bytes);
        Interlocked.Exchange(ref _lastByte, o.Time.GetTimestamp());
    }

    private void Tick()
    {
        try
        {
            long now = o.Time.GetTimestamp();
            double seconds = o.Time.GetElapsedTime(_lastTick, now).TotalSeconds;
            _lastTick = now;
            long bytes = Interlocked.Exchange(ref _counted, 0);
            if (_phase == MovePhase.Moving && seconds > 0)
            {
                lock (_gate)
                {
                    var q = _checking ? _readSamples : _writeSamples;
                    q.Enqueue(bytes / seconds);
                    while (q.Count > 30) q.Dequeue();
                }
            }
            if (o.Time.GetElapsedTime(_lastPower, now).TotalSeconds >= 5)
            {
                _lastPower = now;
                var (pct, charging) = o.Power.Read();
                if (!_batteryPaused && MoveCore.ShouldPause(pct, charging)) _batteryPaused = true;
                else if (_batteryPaused && (charging == true || pct is null or > 15)) _batteryPaused = false;
            }
            Report();
        }
        catch (Exception) { /* a display tick must never stop a move */ }
    }

    private static (double Mean, double Cv) Stats(Queue<double> q)
    {
        if (q.Count == 0) return (0, 0);
        double mean = q.Average();
        if (mean <= 0) return (0, 0);
        double sd = Math.Sqrt(q.Sum(x => (x - mean) * (x - mean)) / q.Count);
        return (mean, sd / mean);
    }

    private void Report()
    {
        var job = _job;
        if (job is null || _progress is null) return;
        double write, read, cv;
        lock (_gate)
        {
            (write, cv) = Stats(_writeSamples);
            (read, _) = Stats(_readSamples);
        }
        double shownSpeed = write;
        if (write <= 0) { write = o.Probe?.WriteBps ?? 0; cv = 0; }
        if (read <= 0) read = o.Probe?.ReadBps ?? write;
        double perFile = o.Probe?.PerFileS ?? 0;

        long total = 0, done = 0, copyLeft = 0, uncheckedBytes = 0;
        int filesLeft = 0;
        var views = new List<MoveFileView>(job.Files.Count);
        foreach (var f in job.Files)
        {
            total += f.Size;
            int pct = f.Size == 0 ? 100 : (int)Math.Clamp(f.Offset * 100 / f.Size, 0, 100);
            views.Add(new MoveFileView(Path.GetFileName(f.Source), f.Size, f.State, f.State == MoveState.Copying ? pct : f.State >= MoveState.Copied ? 100 : 0, f.Reason));
            if (f.IsFinished) { if (f.State == MoveState.Done) done += f.Size; continue; }
            filesLeft++;
            if (f.State <= MoveState.Copying) { copyLeft += f.Size - f.Offset; uncheckedBytes += f.Offset; done += f.Offset / 2; }
            else if (f.State is MoveState.Copied or MoveState.Checking) { uncheckedBytes += Math.Max(0, f.Size - _checkedOfCurrent); done += f.Size / 2 + _checkedOfCurrent / 2; }
            else done += f.Size;
        }
        EtaRange? eta = null;
        var a = MoveCore.Estimate(copyLeft, filesLeft, write, read, perFile, true, cv);
        var b = MoveCore.Estimate(uncheckedBytes, 0, read, read, 0, false, cv);
        if (a is not null && b is not null) eta = new EtaRange(a.Seconds + b.Seconds, a.Low + b.Low, a.High + b.High);

        var advice = new List<string>();
        if (_phase == MovePhase.Moving)
        {
            double stalled = o.Time.GetElapsedTime(Interlocked.Read(ref _lastByte)).TotalSeconds;
            var (pct, charging) = o.Power.Read();
            advice.AddRange(MoveCore.Diagnose(new DiagnoseInput
            {
                LinkMbps = o.LinkMbps(), ThroughputBps = shownSpeed > 0 ? shownSpeed : null, StalledSeconds = stalled,
                Battery = pct, Charging = charging,
            }));
        }
        _progress.Report(new MoveSnapshot
        {
            Phase = _phase, Files = views, BytesDone = done, BytesTotal = total, ThroughputBps = shownSpeed, Eta = eta, Advice = advice,
        });
    }

    // ------------------------------------------------------------------------------------------ helpers

    private void Save(bool force)
    {
        if (_job is null) return;
        long now = o.Time.GetTimestamp();
        if (!force && o.Time.GetElapsedTime(_lastSave, now).TotalSeconds < 2) return;
        _lastSave = now;
        try { o.Store.SaveJob(_job); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the next save tries again */ }
    }

    private static bool Changed(MoveItem f)
    {
        var fi = new FileInfo(f.Source);
        return !fi.Exists || fi.Length != f.Size || DriveFiles.Ms(fi.LastWriteTimeUtc) != f.Mtime;
    }

    private static FileStream OpenLocal(string path)
    {
        try { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan); }
        catch (FileNotFoundException) { throw new MoveSkippedException(MoveWords.ReasonMissing); }
        catch (DirectoryNotFoundException) { throw new MoveSkippedException(MoveWords.ReasonMissing); }
        catch (UnauthorizedAccessException) { throw new MoveSkippedException(MoveWords.ReasonUnreadable); }
        catch (IOException) { throw new MoveSkippedException(MoveWords.ReasonInUse); }
    }

    /// <summary>
    /// Reads the original. Only a refusal says the app is not allowed to read it (<see cref="MoveWords.ReasonUnreadable"/>,
    /// a file that cannot be backed up: <see cref="MoveCore.CannotWhy"/>). Another app holding a part of the file is
    /// "in use"; any other error fails the file as the Mac's mover does (<see cref="MoveWords.ReasonMismatch"/>), and the
    /// next run tries it again.
    /// </summary>
    private static async Task<int> ReadLocalAsync(Stream s, byte[] buf, int want, CancellationToken ct)
    {
        try { return await ReadFullAsync(s, buf, want, ct).ConfigureAwait(false); }
        catch (UnauthorizedAccessException) { throw new MoveSkippedException(MoveWords.ReasonUnreadable); }
        catch (IOException ex) when (ex.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021)) { throw new MoveSkippedException(MoveWords.ReasonInUse); }     // sharing or lock violation
        catch (IOException) { throw new MoveSkippedException(MoveWords.ReasonMismatch); }
    }

    private async Task<int> ReadRemoteAsync(Stream s, byte[] buf, int want, CancellationToken ct)
    {
        int got = 0;
        while (got < want)
        {
            int n = await s.ReadAsync(buf.AsMemory(got, Math.Min(o.Block, want - got)), ct).ConfigureAwait(false);
            if (n == 0) break;
            got += n;
            Count(n);
        }
        return got;
    }

    private static async Task<int> ReadFullAsync(Stream s, byte[] buf, int want, CancellationToken ct)
    {
        int got = 0;
        while (got < want)
        {
            int n = await s.ReadAsync(buf.AsMemory(got, want - got), ct).ConfigureAwait(false);
            if (n == 0) break;
            got += n;
        }
        return got;
    }

    private static int ChunkLength(long size, int index) => (int)Math.Clamp(size - (long)index * MoveCore.Chunk, 0, MoveCore.Chunk);

    private static string Hex(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

    internal static string Dir(string remote) => remote[..remote.LastIndexOf('/')];

    internal static string NameOf(string remote) => remote[(remote.LastIndexOf('/') + 1)..];

    internal static string PartOf(MoveItem f) => Dir(f.Remote) + "/" + MoveCore.PartName(NameOf(f.Remote));
}
