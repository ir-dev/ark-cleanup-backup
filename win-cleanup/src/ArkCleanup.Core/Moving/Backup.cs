using System.Globalization;
using System.Security;
using System.Security.Cryptography;
using ArkCleanup.Audit;
using ArkCleanup.Platform;

namespace ArkCleanup.Moving;

/// <summary>What Back up by itself reads besides the battery (move-spec/SPEC.md, auto_may_run). Null = unknown.</summary>
public interface IBackupConditions
{
    /// <summary>Windows' battery saver is on.</summary>
    bool? BatterySaver();
    /// <summary>The PC has a network connection.</summary>
    bool? Online();
    /// <summary>The connection is one Windows counts as metered (a phone's hotspot, a data plan).</summary>
    bool? Metered();
}

public sealed class NoBackupConditions : IBackupConditions
{
    public static readonly NoBackupConditions Instance = new();
    public bool? BatterySaver() => null;
    public bool? Online() => null;
    public bool? Metered() => null;
}

/// <summary>
/// The background job that wakes Back up by itself (Windows: a per-user scheduled task). An edition that cannot keep
/// one (Microsoft Store, organisation MSIX) backs up while the app is open instead.
/// </summary>
public interface IBackupSchedule
{
    bool Supported { get; }
    /// <summary>Registers or updates the job (<paramref name="on"/>), or removes it. False when the system refused.</summary>
    bool Apply(bool on, bool onBattery, bool needsNetwork);
}

public sealed class NoBackupSchedule : IBackupSchedule
{
    public static readonly NoBackupSchedule Instance = new();
    public bool Supported => false;
    public bool Apply(bool on, bool onBattery, bool needsNetwork) => false;
}

/// <summary>
/// Keeps the background job in step with backup.json and the organisation's policy. What was registered is kept in
/// backup-task.txt, so Task Scheduler is asked only when something changed: the switch, "Also on battery", the kind
/// of drive, or where the app is (a portable copy that was moved).
/// </summary>
public static class BackupScheduler
{
    /// <summary>
    /// The editions that keep the per-user scheduled task: the installed (MSI) and portable ones. An MSIX package (the
    /// Microsoft Store and organisation editions) cannot register one for its own executable in a supported way, so
    /// those back up while the app is open (<see cref="MoveWords.BackupWhileOpen"/>); the sample PC never backs up by
    /// itself, and a developer build keeps no task either.
    /// </summary>
    public static bool KeepsTask(EditionKind kind) => kind is EditionKind.Installer or EditionKind.Portable;

    /// <summary>Should a job exist at all?</summary>
    public static bool Wanted(BackupSettings s, Policy.ArkCleanupPolicy policy) =>
        s.On && s.DriveId.Length > 0 && policy.AllowBackup && policy.AllowMoveToDrive;

    /// <summary>Null: nothing to do (or this edition keeps no job). True: registered or removed. False: Windows refused.</summary>
    public static bool? Sync(MoveStore store, IBackupSchedule schedule, Policy.ArkCleanupPolicy policy, string exe)
    {
        if (!schedule.Supported) return null;
        var s = store.Backup();
        string? had = store.TaskNote();
        if (!Wanted(s, policy))
        {
            if (had is null) return null;
            bool gone = schedule.Apply(false, false, false);
            if (gone) store.SaveTaskNote(null);
            return gone;
        }
        var drive = store.Drive(s.DriveId);
        bool needsNetwork = drive is not null && !DriveService.IsLocal(drive);
        string want = $"{exe}|battery={s.OnBattery}|network={needsNetwork}";
        if (string.Equals(had, want, StringComparison.Ordinal)) return null;
        bool ok = schedule.Apply(true, s.OnBattery, needsNetwork);
        if (ok) store.SaveTaskNote(want);
        return ok;
    }
}

/// <summary>Everything a backup run needs.</summary>
public sealed class BackupOptions
{
    public required MoveStore Store { get; init; }
    public required DriveService Drives { get; init; }
    /// <summary>The user profile: what a file's place on the drive is relative to.</summary>
    public required string Profile { get; init; }
    public IFileFacts Facts { get; init; } = new PortableFileFacts();
    public TimeProvider Time { get; init; } = TimeProvider.System;
    public Action<AuditRecord>? Audit { get; init; }
    /// <summary>Files per journal: a run is as many journals in a row as it takes, so the journal file stays small.</summary>
    public int Batch { get; init; } = 200;
    /// <summary>Bytes per write call inside a chunk (tests make it small).</summary>
    public int Block { get; init; } = 256 * 1024;
    /// <summary>Tests: a further reason to stop cleanly (a run "cut at a random chunk").</summary>
    public Func<bool>? AlsoYield { get; init; }
}

public sealed record BackupProgress(int Done, int Total);

/// <summary>How a run ended. <see cref="Wait"/> is "" or a code of SPEC.md "Why a backup waits".</summary>
public sealed record BackupResult
{
    /// <summary>False when nothing was tried: off, not due yet, or another backup is running.</summary>
    public bool Ran { get; init; }
    public string Wait { get; init; } = "";
    public int Copied { get; init; }
    /// <summary>Files that failed (SPEC.md "A run" step 8): not those that cannot be backed up, are gone, changed while they were copied, or are in use by an open app.</summary>
    public int Failed { get; init; }
    public int Waiting { get; init; }
    public int Safe { get; init; }
    /// <summary>Files that cannot be backed up (<see cref="BackupSettings.Cannot"/>) after this run: as it found them, or as they were when it was cut short.</summary>
    public long Cannot { get; init; }
    public RoomResult? Room { get; init; }
}

/// <summary>
/// Back up by itself (move-spec/SPEC.md): one drive, chosen folders, no clicks. A run asks <see cref="MoveCore.AutoDue"/>
/// and <see cref="MoveCore.AutoMayRun"/> first and stops at once when there is nothing to do; connects without ever
/// asking for a password; picks with <see cref="MoveCore.BackupPick"/>; and sends each file through the move engine
/// with the original kept. It gives way to a move started by hand after its current chunk, and carries on from its
/// journal at the next run. Then Make room by itself, when it is on; and a run that reached the drive and was not
/// stopped ends with SPEC.md "After the copying": a few copies read back, this PC's status file, everyone else's, and
/// the Read me.
/// </summary>
public sealed class BackupRunner(BackupOptions o)
{
    private string _why = "";
    private long _lastConditions;
    private bool _checked;

    /// <summary>The check that costs nothing: is Back up by itself on, with a drive, and due? Only backup.json and the clock are read.</summary>
    public static bool IsDue(MoveStore store, TimeProvider time)
    {
        var s = store.Backup();
        if (!s.On || s.DriveId.Length == 0) return false;
        return MoveCore.AutoDue(time.GetUtcNow().ToUnixTimeSeconds(), s.LastTry > 0 ? s.LastTry : null, s.Failures);
    }

    /// <summary>The folders a new backup starts with on Windows: Pictures and Videos.</summary>
    public static List<string> DefaultFolders(KnownFolders folders) =>
        new[] { folders.Pictures, folders.Videos }.Where(f => !string.IsNullOrEmpty(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>What auto_may_run is asked, from this PC's readings.</summary>
    public AutoInput Conditions(BackupSettings s, DriveRecord? drive)
    {
        var (pct, charging) = o.Drives.Power.Read();
        var c = o.Drives.Conditions;
        return new AutoInput
        {
            Charging = charging, Battery = pct, Saver = c.BatterySaver(), Hot = null, Online = c.Online(), Metered = c.Metered(),
            Local = drive is not null && DriveService.IsLocal(drive), OnBattery = s.OnBattery, OnMetered = s.OnMetered,
        };
    }

    /// <summary>
    /// One run. <paramref name="byHand"/> is Back up now: it skips auto_due and auto_may_run (the person asked), but
    /// should_pause still applies. Never throws for what a drive or a file does; cancelling throws.
    /// </summary>
    public async Task<BackupResult> RunAsync(bool byHand, IProgress<BackupProgress>? progress, CancellationToken ct, IProgress<RoomProgress>? roomProgress = null,
        IProgress<CheckProgress>? checkProgress = null)
    {
        var policy = o.Drives.Policy;
        var s = OwnFolders.Clean(o.Store.Backup());
        if (!policy.AllowBackup || !policy.AllowMoveToDrive || s.DriveId.Length == 0 || (!s.On && !byHand)) return new BackupResult();
        long startS = o.Time.GetUtcNow().ToUnixTimeSeconds();
        if (!byHand && !MoveCore.AutoDue(startS, s.LastTry > 0 ? s.LastTry : null, s.Failures)) return new BackupResult { Wait = s.Wait, Safe = s.Safe, Waiting = s.Waiting, Cannot = s.Cannot };

        var drive = o.Store.Drive(s.DriveId);
        if (!byHand)
        {
            string wait = drive is null ? "wait_drive" : MoveCore.AutoMayRun(Conditions(s, drive));
            if (wait.Length > 0) return Waits(wait);
        }
        if (drive is null) return Waits("wait_drive");
        var (pct0, charging0) = o.Drives.Power.Read();
        if (MoveCore.ShouldPause(pct0, charging0)) return Waits("wait_charger");

        using var held = o.Store.TryLock(MoveStore.BackupLock, tries: 1);
        if (held is null) return new BackupResult { Wait = s.Wait, Safe = s.Safe, Waiting = s.Waiting, Cannot = s.Cannot };      // another backup is at work
        if (o.Store.IsLocked(MoveStore.MoveLock)) return Waits("busy");

        // Files that only wait for a cloud's sync app: ask again for them to be online-only.
        try { CloudRelease.Sweep(o.Store, o.Drives.Cloud, o.Time); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        string device = o.Drives.DeviceName;
        int copied = 0, failed = 0, gone = 0, waiting = s.Waiting, safe = s.Safe;
        var lasting = new List<(string Why, string Name)>();       // files that cannot be backed up (cannot_why)
        var denied = new List<string>();                             // chosen folders (or folders in them) Windows will not let the app open
        (long Count, string Why, List<string> Names)? cannot = null;  // set once a run has tried every file it picked
        long bytes = 0;
        string why = "";
        bool reached = false, done = false;
        RoomResult? room = null;
        try
        {
            // 2. Connect; the marker id must be driveId. Never ask for a password from the background.
            var res = await o.Drives.OpenKnownAsync(drive, ct).ConfigureAwait(false);
            if (res.Connection is not { } conn)
            {
                why = res.Problem is DriveProblem.NeedsSignIn or DriveProblem.WrongPassword ? "sign_in" : "wait_drive";
                return Finish();
            }
            reached = true;
            DriveIndex index;
            IReadOnlyList<string> pick;
            Dictionary<string, BackupFile> byId;
            MoveJob? old = o.Store.Job(MoveStore.BackupJobId);
            await using (conn.Target.ConfigureAwait(false))
            {
                // 3. The drive's index; the folders; backup_pick gives the files, newest first.
                index = await DriveFiles.ReadIndexAsync(conn.Target, device, ct).ConfigureAwait(false);
                var files = Walk(s.Folders, Skips(drive), denied);
                byId = files.ToDictionary(f => f.Id, StringComparer.Ordinal);
                pick = MoveCore.BackupPick(files, index.Files.Where(e => e is not null).Select(e => ((string?)e.Source, e.Size, e.Mtime, BackupCheck.IsDamaged(e))),
                    o.Time.GetUtcNow().ToUnixTimeMilliseconds(), s.Kinds);
                waiting = pick.Count;
                safe = Safe(index);
                if (old is not null) await DropStaleAsync(conn.Target, old, drive, device, pick, byId, ct).ConfigureAwait(false);
            }
            progress?.Report(new BackupProgress(0, pick.Count));

            // 4. Each file through the same journal, chunks and check as a move, but the original stays.
            bool stop = false;
            for (int at = 0; at < pick.Count && !stop; at += o.Batch)
            {
                ct.ThrowIfCancellationRequested();
                if (Yield(byHand, s, drive)) { why = _why; stop = true; break; }
                var job = Plan(drive, device, pick.Skip(at).Take(o.Batch).Select(id => byId[id]), old, s);
                int before = copied;
                var engine = new MoveEngine(new MoveOptions
                {
                    Source = conn.Source, Store = o.Store, Power = o.Drives.Power, KeepAwake = byHand ? o.Drives.KeepAwake : NoKeepAwake.Instance,
                    Time = o.Time, Audit = o.Audit, Index = index, Block = o.Block, Yield = () => Yield(byHand, s, drive),
                });
                var report = progress is null ? null : new Relay(snap => progress.Report(new BackupProgress(before + snap.Files.Count(f => f.State == MoveState.Done), pick.Count)));
                MoveSummary sum;
                try { sum = await engine.RunAsync(job, new MoveControl(), report, ct).ConfigureAwait(false); }
                catch (MoveNeedsSignInException) { why = "sign_in"; reached = false; break; }
                copied += sum.Moved;
                bytes += sum.BytesMoved;
                Count(job);
                if (sum.DriveFull) { why = "full"; stop = true; }
                else if (sum.DriveLost) { why = "wait_drive"; reached = false; stop = true; }
                else if (sum.Yielded) { why = _why; stop = true; }
            }
            waiting = Math.Max(0, pick.Count - copied - lasting.Count - gone);
            safe = Safe(index);
            done = !stop && why.Length == 0;
            // Tried every file it picked (nothing stopped it): what cannot be backed up is said from this run, the
            // folders it may not open first (SPEC.md "A run" step 3 and 8).
            if (pick.Count == 0) cannot = CannotOf(denied, []);
            else if (done) cannot = CannotOf(denied, lasting);

            // 6. Then Make room by itself, when it is on. Not while a check's damaged copies wait for OK: the drive
            //    may be wearing out (SPEC.md "Not while copies are damaged").
            if (done && s.Room is "age" or "tight" or "moved" && policy.AllowMakeRoom && !policy.ReportOnly && s.Damaged == 0 && s.Lost == 0)
            {
                var again = await o.Drives.OpenKnownAsync(drive, ct).ConfigureAwait(false);
                if (again.Connection is { } rc)
                {
                    await using (rc.Target.ConfigureAwait(false))
                    {
                        bool recycle = !policy.AllowPermanentDelete;
                        room = await MakeRoom.RunAsync(new RoomOptions
                        {
                            Target = rc.Target, Index = index, Drive = drive, Device = device, Rule = s.Room, Store = o.Store,
                            Folders = s.Folders, Skip = Skips(drive), Kinds = s.Kinds, Facts = o.Facts, Progress = roomProgress,
                            Remover = o.Drives.Remover(recycle), Recycle = recycle, Space = o.Drives.DeviceSpace(o.Profile), Time = o.Time, Audit = o.Audit,
                            Yield = () => Yield(byHand, s, drive),
                        }, ct).ConfigureAwait(false);
                        if (room.Stopped && _why.Length > 0) why = _why;
                    }
                }
            }

            // 7. After the copying (SPEC.md): the run reached the drive and was not stopped; failed files do not matter.
            //    Its check goes by the clock as these steps start (the copying may have taken hours); lastOk stays the
            //    run's time. safe is then counted from the index as these steps left it, when they got that far.
            if (done && reached && why.Length == 0)
            {
                long afterS = o.Time.GetUtcNow().ToUnixTimeSeconds();
                int picked = pick.Count;
                int? left = await AfterRunAsync(drive, device, s, byHand, afterS, failed > 0 ? s.LastOk : startS, checkProgress,
                    () => progress?.Report(new BackupProgress(copied, picked)), ct).ConfigureAwait(false);
                if (left is int n) safe = n;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or InvalidOperationException or SecurityException)
        {
            // The drive went away between two steps, or would not be read: the next run tries again.
            if (why.Length == 0) why = "wait_drive";
            reached = false;
        }
        return Finish();

        BackupResult Waits(string code)
        {
            o.Store.UpdateBackup(b => b with { Wait = code });
            return new BackupResult { Ran = true, Wait = code, Safe = s.Safe, Waiting = s.Waiting, Cannot = s.Cannot };
        }

        // What a batch's files count for (SPEC.md "A run" step 8). Of those that ended failed or skipped: one that
        // cannot be backed up (too big for FAT32, not allowed to read it) is said, and is not a failure; one that is no
        // longer here is nothing to do; one that changed while it was copied, or that an open app keeps in use (a mail
        // file Outlook never closes), waits for the next run and stays counted in waiting, so a file that is always
        // open never makes the backup look late; any other failed.
        void Count(MoveJob job)
        {
            foreach (var f in job.Files)
            {
                if (f.State is not (MoveState.Failed or MoveState.Skipped)) continue;
                string reason = f.Reason ?? "";
                string code = MoveCore.CannotWhy(reason);
                if (code.Length > 0) lasting.Add((code, Path.GetFileName(f.Source)));
                else if (reason == MoveWords.ReasonMissing) gone++;
                else if (reason is not (MoveWords.ReasonChanged or MoveWords.ReasonInUse)) failed++;
            }
        }

        // 8. lastTry, lastOk, failures (0 after a run that finished or had nothing to do; +1 when the drive could not
        //    be reached or a file failed), wait, safe and waiting; cannot, cannotWhy and cannotNames after a run that
        //    tried every file it picked (a run cut short leaves them as they were).
        BackupResult Finish()
        {
            bool bad = !reached || failed > 0 || why is "full" or "sign_in" or "wait_drive";
            var saved = o.Store.UpdateBackup(b =>
            {
                var next = b with
                {
                    LastTry = startS, LastOk = done && !bad ? startS : b.LastOk, Failures = bad ? b.Failures + 1 : done ? 0 : b.Failures,
                    Wait = why, Safe = safe, Waiting = waiting,
                };
                return cannot is { } c ? next with { Cannot = c.Count, CannotWhy = c.Why, CannotNames = c.Names } : next;
            });
            if (copied > 0 || failed > 0 || bad || lasting.Count > 0 || denied.Count > 0)
                o.Audit?.Invoke(new AuditRecord
                {
                    Action = "backup-summary", Bytes = bytes, Mode = "keep", Destination = drive?.Label,
                    Outcome = why.Length > 0 ? why : failed > 0 ? "some-failed" : "done",
                    Reason = $"{copied} backed up, {failed} failed, {lasting.Count + denied.Count} cannot be backed up, {waiting} waiting",
                });
            return new BackupResult { Ran = true, Wait = why, Copied = copied, Failed = failed, Waiting = waiting, Safe = safe, Cannot = saved.Cannot, Room = room };
        }
    }

    /// <summary>
    /// The cannot keys of a run that tried every file it picked: the folders Windows would not let the app open (reason
    /// "denied", named by the folder), then the files that cannot be backed up for a reason of their own.
    /// </summary>
    private static (long Count, string Why, List<string> Names) CannotOf(IReadOnlyList<string> denied, IReadOnlyList<(string Why, string Name)> lasting)
    {
        var whys = lasting.Select(l => l.Why).Concat(denied.Count > 0 ? ["denied"] : Array.Empty<string>()).Distinct(StringComparer.Ordinal).ToList();
        var names = denied.Select(d => Path.GetFileName(Path.TrimEndingDirectorySeparator(d)) is { Length: > 0 } n ? n : d)
            .Concat(lasting.Select(l => l.Name)).Take(3).ToList();
        return (denied.Count + lasting.Count, whys.Count == 1 ? whys[0] : "", names);
    }

    /// <summary>The copies the index holds (SPEC.md "A run" step 8: its entries not marked damaged).</summary>
    private static int Safe(DriveIndex index) => index.Files.Count(e => e is not null && !BackupCheck.IsDamaged(e));

    /// <summary>
    /// What a run that reached the drive does once the copying is done (SPEC.md "After the copying"), in this order: it
    /// reads a few copies back when a check is due (never after Back up now, and at most once per
    /// <see cref="MoveCore.CheckEvery"/>), leaves this PC's status for the others who back up to the drive, notes who
    /// they are and how much room is left, and makes sure the drive explains itself. Each step is on its own (an error
    /// in one never stops the next), and none of it can fail the run: whatever goes wrong here is simply tried again at
    /// the next one. When the drive went away while the check read it (or asked to be signed in again), the rest waits
    /// for the next run. <paramref name="nowS"/> is the clock as these steps start: the check's now, its "checked"
    /// stamps, checkedAt and whether a check is due. <paramref name="afterCheck"/> is told when the check has ended (the
    /// screen shows the run again). Returns the copies the index holds as these steps left it (entries not marked
    /// damaged, after the check), or null when they could not read it.
    /// </summary>
    private async Task<int?> AfterRunAsync(DriveRecord drive, string device, BackupSettings s, bool byHand, long nowS, long lastOkS, IProgress<CheckProgress>? progress,
        Action? afterCheck, CancellationToken ct)
    {
        int? safe = null;
        try
        {
            var res = await o.Drives.OpenKnownAsync(drive, ct).ConfigureAwait(false);
            if (res.Connection is not { } conn) return null;
            await using (conn.Target.ConfigureAwait(false))
            {
                var (index, readable) = await DriveFiles.LoadIndexAsync(conn.Target, device, ct).ConfigureAwait(false);
                if (!byHand && (nowS < s.CheckedAt || nowS - s.CheckedAt >= MoveCore.CheckEvery))
                {
                    CheckResult found;
                    try
                    {
                        found = await BackupCheck.RunAsync(new CheckOptions
                        {
                            Target = conn.Target, Index = index, Device = device, Store = o.Store, DriveId = drive.Id, NowS = nowS, Facts = o.Facts,
                            Progress = progress, Yield = () => Yield(byHand, s, drive), Asked = () => o.AlsoYield?.Invoke() == true || o.Store.IsLocked(MoveStore.MoveLock),
                            Folders = s.Folders, Skip = Skips(drive), Kinds = s.Kinds, Added = s.Added, Readable = readable,
                        }, ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        found = new CheckResult();
                    }
                    finally
                    {
                        afterCheck?.Invoke();
                    }
                    if (found.Gone) return Safe(index);     // the drive went away while it was read: nothing more to do there now
                }
                safe = Safe(index);
                await BackupFamily.LeaveAsync(conn.Target, o.Store, drive, device, index, nowS, lastOkS, o.Time, ct).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // Never the run's problem.
        }
        return safe;
    }

    /// <summary>
    /// Check my backup, as the person asked for it: a bigger helping than an automatic run takes
    /// (<see cref="MoveCore.CheckNowFiles"/> copies or <see cref="MoveCore.CheckNowBytes"/>). Holds the drive like a
    /// backup run, and stops when a move asks for it (between files and within one) or <paramref name="ct"/> is
    /// cancelled. Returns what it found and the sentence that says so (<see cref="MoveCore.CheckText"/>, with the copies
    /// it could not look at); <see cref="CheckResult.Error"/> says why when it could not run (SPEC.md's busy words when
    /// a backup or a move has the drive). Never throws.
    /// </summary>
    public async Task<CheckResult> CheckNowAsync(IProgress<CheckProgress>? progress, CancellationToken ct, int maxFiles = MoveCore.CheckNowFiles,
        long maxBytes = MoveCore.CheckNowBytes)
    {
        var policy = o.Drives.Policy;
        if (!policy.AllowBackup || !policy.AllowMoveToDrive) return new CheckResult { Error = MoveWords.PolicyNoBackup, ByPolicy = true };
        var s = OwnFolders.Clean(o.Store.Backup());
        var drive = s.DriveId.Length == 0 ? null : o.Store.Drive(s.DriveId);
        if (drive is null) return new CheckResult { Error = MoveWords.ChooseDriveFirst };
        using var held = o.Store.TryLock(MoveStore.BackupLock, tries: 1);
        if (held is null) return new CheckResult { Error = MoveWords.BusyWithBackup };
        if (o.Store.IsLocked(MoveStore.MoveLock)) return new CheckResult { Error = MoveWords.BusyWithMove };
        try
        {
            var res = await o.Drives.OpenKnownAsync(drive, ct).ConfigureAwait(false);
            if (res.Connection is not { } conn)
                return new CheckResult { Error = res.Problem is DriveProblem.NeedsSignIn or DriveProblem.WrongPassword ? MoveWords.ReasonSignIn : MoveWords.ReasonGone };
            await using (conn.Target.ConfigureAwait(false))
            {
                string device = o.Drives.DeviceName;
                var (index, readable) = await DriveFiles.LoadIndexAsync(conn.Target, device, ct).ConfigureAwait(false);
                Func<bool> asked = () => o.AlsoYield?.Invoke() == true || o.Store.IsLocked(MoveStore.MoveLock);
                var found = await BackupCheck.RunAsync(new CheckOptions
                {
                    Target = conn.Target, Index = index, Device = device, Store = o.Store, DriveId = drive.Id, NowS = o.Time.GetUtcNow().ToUnixTimeSeconds(),
                    MaxFiles = maxFiles, MaxBytes = maxBytes, Facts = o.Facts, Progress = progress, Yield = asked, Asked = asked,
                    Folders = s.Folders, Skip = Skips(drive), Kinds = s.Kinds, Added = s.Added, Readable = readable,
                }, ct).ConfigureAwait(false);
                return found with { Text = MoveCore.CheckText(found.Checked, found.Damaged + found.Lost, drive.Label, found.Skipped, found.Copies) };
            }
        }
        catch (Exception ex) when (BackupCheck.AsksSignIn(ex)) { return new CheckResult { Error = MoveWords.ReasonSignIn }; }   // its index could not be read (while a copy is read, it is a drive gone)
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or InvalidOperationException or SecurityException
                                       or OperationCanceledException)
        {
            return new CheckResult { Error = MoveWords.ReasonGone };
        }
    }

    /// <summary>What Make room now would free, and how many files: the drive is opened and its index read. Null when the drive is not there.</summary>
    public async Task<(int Files, long Bytes)?> RoomSizeAsync(CancellationToken ct)
    {
        var s = o.Store.Backup();
        var drive = s.DriveId.Length == 0 ? null : o.Store.Drive(s.DriveId);
        if (drive is null) return null;
        try
        {
            var res = await o.Drives.OpenKnownAsync(drive, ct).ConfigureAwait(false);
            if (res.Connection is not { } conn) return null;
            await using (conn.Target.ConfigureAwait(false))
            {
                var index = await DriveFiles.ReadIndexAsync(conn.Target, o.Drives.DeviceName, ct).ConfigureAwait(false);
                var c = MakeRoom.Candidates(index, s.Folders, Skips(drive), o.Facts, s.Kinds);
                return (c.Count, c.Sum(e => e.Size));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or InvalidOperationException) { return null; }
    }

    /// <summary>
    /// Make room now: every backed-up file that is still here, each removed only after its copy on the drive has been
    /// read again and found the same. In the background; it stops between files when a move asks for the drive.
    /// Null when the drive could not be opened, or a backup or a move is at work; then <paramref name="why"/> is told
    /// why, in the words that follow "Could not make room: " (SPEC.md's busy words when a backup or a move has the
    /// drive), unless it is simply that the drive is not there. Nothing at all while copies a check found damaged wait
    /// for OK (SPEC.md "Not while copies are damaged").
    /// </summary>
    public async Task<RoomResult?> MakeRoomNowAsync(IProgress<RoomProgress>? progress, CancellationToken ct, Action<string>? why = null)
    {
        var policy = o.Drives.Policy;
        var s = o.Store.Backup();
        var drive = s.DriveId.Length == 0 ? null : o.Store.Drive(s.DriveId);
        if (!policy.AllowMakeRoom || !policy.AllowMoveToDrive || policy.ReportOnly) return null;
        if (drive is null) { why?.Invoke(MoveWords.ChooseDriveFirst); return null; }
        if (s.Damaged > 0 || s.Lost > 0) { why?.Invoke(MoveWords.RoomWhileDamaged(drive.Label)); return null; }
        using var held = o.Store.TryLock(MoveStore.BackupLock, tries: 1);
        if (held is null) { why?.Invoke(MoveWords.BusyWithBackup); return null; }
        if (o.Store.IsLocked(MoveStore.MoveLock)) { why?.Invoke(MoveWords.BusyWithMove); return null; }
        try
        {
            var res = await o.Drives.OpenKnownAsync(drive, ct).ConfigureAwait(false);
            if (res.Connection is not { } conn) return null;
            await using (conn.Target.ConfigureAwait(false))
            {
                var index = await DriveFiles.ReadIndexAsync(conn.Target, o.Drives.DeviceName, ct).ConfigureAwait(false);
                bool recycle = !policy.AllowPermanentDelete;
                return await MakeRoom.RunAsync(new RoomOptions
                {
                    Target = conn.Target, Index = index, Drive = drive, Device = o.Drives.DeviceName, Rule = "now", Store = o.Store,
                    Folders = s.Folders, Skip = Skips(drive), Kinds = s.Kinds, Facts = o.Facts, Progress = progress,
                    Remover = o.Drives.Remover(recycle), Recycle = recycle, Space = o.Drives.DeviceSpace(o.Profile), Time = o.Time, Audit = o.Audit,
                    Yield = () => o.Store.IsLocked(MoveStore.MoveLock),
                }, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or InvalidOperationException) { return null; }
    }

    /// <summary>
    /// Should the run stop cleanly now? A move by hand takes over (move.lock); the battery is at 10% or less; or, for a
    /// run nobody asked for, auto_may_run no longer answers "" (asked again at least every 30 s).
    /// </summary>
    private bool Yield(bool byHand, BackupSettings s, DriveRecord drive)
    {
        if (o.AlsoYield?.Invoke() == true) { _why = ""; return true; }
        if (o.Store.IsLocked(MoveStore.MoveLock)) { _why = "busy"; return true; }
        long now = o.Time.GetTimestamp();
        if (_checked && o.Time.GetElapsedTime(_lastConditions, now).TotalSeconds < 30) return false;
        _checked = true;
        _lastConditions = now;
        var (pct, charging) = o.Drives.Power.Read();
        if (MoveCore.ShouldPause(pct, charging)) { _why = "wait_charger"; return true; }
        if (byHand) return false;
        string wait = MoveCore.AutoMayRun(Conditions(s, drive));
        if (wait.Length == 0) return false;
        _why = wait;
        return true;
    }

    /// <summary>
    /// The journal of this batch. A file the last run left unfinished, unchanged since, keeps its place: offset, chunk
    /// hashes, state, and its remote (an added folder given another target since finishes where it began). Every other
    /// file goes where <see cref="OwnFolders.Relative"/> puts it.
    /// </summary>
    private MoveJob Plan(DriveRecord drive, string device, IEnumerable<BackupFile> files, MoveJob? old, BackupSettings s)
    {
        var items = new List<MoveItem>();
        foreach (var f in files)
        {
            var was = Reusable(old, drive, device, f);
            if (was is not null) { items.Add(was); continue; }
            string rel = OwnFolders.Relative(f.Source, s, o.Profile);
            items.Add(new MoveItem { Source = f.Source, Relative = rel, Remote = MoveCore.RemotePath(device, rel), Size = f.Size, Mtime = f.Mtime });
        }
        return new MoveJob
        {
            Id = MoveStore.BackupJobId, DriveId = drive.Id, DriveLabel = drive.Label, Device = device, Started = DriveFiles.Iso(o.Time.GetUtcNow()),
            Keep = true, Files = items,
        };
    }

    private static MoveItem? Reusable(MoveJob? old, DriveRecord drive, string device, BackupFile f)
    {
        if (old is null || !old.Keep || old.DriveId != drive.Id || old.Device != device) return null;
        var was = old.Files.FirstOrDefault(i => string.Equals(i.Source, f.Source, StringComparison.Ordinal));
        return was is { IsFinished: false, Linked: false } && was.Size == f.Size && was.Mtime == f.Mtime && was.State != MoveState.Removed ? was : null;
    }

    /// <summary>Unfinished copies the last run left for files that are no longer picked (changed, gone, or the drive is another one): their part files go.</summary>
    private static async Task DropStaleAsync(IMoveTarget target, MoveJob old, DriveRecord drive, string device, IReadOnlyList<string> pick,
        Dictionary<string, BackupFile> byId, CancellationToken ct)
    {
        if (!old.Keep || old.DriveId != drive.Id) return;
        var picked = new HashSet<string>(pick, StringComparer.Ordinal);
        foreach (var i in old.Files)
        {
            if (i.IsFinished || i.State >= MoveState.Safe || (i.Offset == 0 && !i.Linked)) continue;
            if (picked.Contains(i.Source) && byId.TryGetValue(i.Source, out var f) && Reusable(old, drive, device, f) is not null) continue;
            try { await target.DeleteAsync(MoveEngine.PartOf(i), ct).ConfigureAwait(false); }
            catch (IOException) { }
        }
    }

    /// <summary>The destination itself is never copied: the drive's ARK Cleanup folder, and for a cloud folder the whole of it (what is in a cloud folder is in that cloud already).</summary>
    private List<string> Skips(DriveRecord drive)
    {
        var skip = new List<string>(o.Drives.Policy.ExcludedPaths);
        if (drive.Path is null) return skip;
        if (drive.Kind == DriveKind.Cloud) skip.Add(CloudTarget.FolderOf(drive.Path, o.Drives.Cloud.Find())?.Path ?? drive.Path);
        else if (drive.Kind == DriveKind.Folder) skip.Add(Path.Combine(drive.Path, MoveCore.Root));
        return skip;
    }

    /// <summary>The chosen folders that lie inside the destination cloud folder, and so are not copied (the screen says so).</summary>
    public static IReadOnlyList<string> InsideCloud(BackupSettings s, DriveRecord? drive, ICloudFiles cloud)
    {
        if (drive is not { Kind: DriveKind.Cloud, Path: not null }) return [];
        string root = CloudTarget.FolderOf(drive.Path, cloud.Find())?.Path ?? drive.Path;
        return s.Folders.Where(f => SafeInside(f, root)).ToList();
    }

    private static bool SafeInside(string path, string folder)
    {
        try { return CloudTarget.IsInside(path, folder); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return false; }
    }

    /// <summary>
    /// Is this a file the backup itself would copy today? Inside a chosen folder, with nothing hidden and no link on
    /// the way down from it, not online-only, not on the drive, and of the kinds chosen (<paramref name="kinds"/>
    /// "memories": only what <see cref="MoveCore.IsMemory"/> takes, as <see cref="MoveCore.BackupPick"/>). Make room
    /// removes nothing else, whatever the drive's index says, and Check my backup puts no other copy aside.
    /// </summary>
    public static bool WouldBackUp(string path, IEnumerable<string> folders, IReadOnlyList<string> skip, IFileFacts facts, string kinds)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path)) return false;
            if (kinds == "memories" && !MoveCore.IsMemory(Path.GetFileName(path))) return false;
            string full = Path.GetFullPath(path);
            if (!string.Equals(full, path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar), StringComparison.Ordinal)) return false;
            if (skip.Any(x => SafeInside(full, x))) return false;
            foreach (string folder in folders)
            {
                if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder)) continue;
                string top = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
                if (!full.StartsWith(top + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                var parts = full[(top.Length + 1)..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
                string at = top;
                bool ok = parts.Length > 0;
                for (int i = 0; i < parts.Length && ok; i++)
                {
                    at = Path.Combine(at, parts[i]);
                    bool last = i == parts.Length - 1;
                    FileSystemInfo info = last ? new FileInfo(at) : new DirectoryInfo(at);
                    if (!info.Exists) { ok = false; break; }
                    var a = info.Attributes;
                    if ((a & (FileAttributes.Hidden | FileAttributes.System)) != 0 || parts[i].StartsWith('.')) ok = false;
                    else if ((a & FileAttributes.ReparsePoint) != 0 && facts.GetLinkKind(at, a) is LinkKind.Link or LinkKind.Unknown) ok = false;
                    else if (last && ((a & FileAttributes.Directory) != 0 || facts.IsCloudPlaceholder(a))) ok = false;
                }
                if (ok) return true;
            }
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or SecurityException) { return false; }
    }

    /// <summary>
    /// Every file in the folders. Never followed or copied (SPEC.md): hidden and system files and folders (and names
    /// starting with a dot), links, files a cloud has made online-only, and the destination itself.
    /// <paramref name="denied"/> gets every folder (a chosen one, or one inside it) that is there but that Windows will
    /// not let the app open, so the run says it cannot be backed up instead of finding nothing to copy (SPEC.md "A run"
    /// step 3). A folder that is not there is left out.
    /// </summary>
    internal List<BackupFile> Walk(IEnumerable<string> folders, IReadOnlyList<string> skip, List<string>? denied = null)
    {
        var list = new List<BackupFile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0, RecurseSubdirectories = false, ReturnSpecialDirectories = false };
        var stack = new Stack<string>();
        foreach (string f in folders.Reverse())
            if (!string.IsNullOrWhiteSpace(f) && Path.IsPathFullyQualified(f)) stack.Push(f);
        while (stack.Count > 0)
        {
            string dir = stack.Pop();
            if (!seen.Add(Path.TrimEndingDirectorySeparator(dir)) || skip.Any(x => SafeInside(dir, x))) continue;
            IEnumerable<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(dir).EnumerateFileSystemInfos("*", options).ToList(); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
            {
                if (Directory.Exists(dir)) denied?.Add(dir);         // there, but not to be opened: it cannot be backed up
                continue;
            }
            catch (IOException) { continue; }
            foreach (var e in entries)
            {
                FileAttributes a;
                try { a = e.Attributes; } catch (IOException) { continue; }
                if ((a & (FileAttributes.Hidden | FileAttributes.System)) != 0 || e.Name.StartsWith('.')) continue;
                if ((a & FileAttributes.ReparsePoint) != 0 && o.Facts.GetLinkKind(e.FullName, a) is LinkKind.Link or LinkKind.Unknown) continue;
                if (e is DirectoryInfo) { stack.Push(e.FullName); continue; }
                if (o.Facts.IsCloudPlaceholder(a) || e is not FileInfo fi) continue;
                try { list.Add(new BackupFile(fi.FullName, fi.FullName, fi.Name, fi.Length, DriveFiles.Ms(fi.LastWriteTimeUtc))); }
                catch (IOException) { }
            }
        }
        return list;
    }

    private sealed class Relay(Action<MoveSnapshot> on) : IProgress<MoveSnapshot>
    {
        public void Report(MoveSnapshot value) => on(value);
    }
}

/// <summary>What Make room needs.</summary>
public sealed class RoomOptions
{
    public required IMoveTarget Target { get; init; }
    /// <summary>This device's index on the drive; changed here and written back.</summary>
    public required DriveIndex Index { get; init; }
    public required DriveRecord Drive { get; init; }
    public required string Device { get; init; }
    /// <summary>"age", "tight", "moved", or "now" (Make room now: everything backed up that is still here).</summary>
    public required string Rule { get; init; }
    public required MoveStore Store { get; init; }
    public required ILocalRemover Remover { get; init; }
    /// <summary>Organisation policy: the originals go to the Recycle Bin, so no room is made until it is emptied.</summary>
    public bool Recycle { get; init; }
    /// <summary>Free and total bytes of this PC's own drive.</summary>
    public (long Free, long Total) Space { get; init; } = (-1, -1);
    public TimeProvider Time { get; init; } = TimeProvider.System;
    public Action<AuditRecord>? Audit { get; init; }
    /// <summary>Asked between files: a move asks for the drive, or (an automatic run) auto_may_run no longer answers "".</summary>
    public Func<bool>? Yield { get; init; }
    /// <summary>The folders chosen for the backup: nothing outside them is ever removed, whatever the index names.</summary>
    public required IReadOnlyList<string> Folders { get; init; }
    /// <summary>Places the backup never copies from (the drive itself, folders policy excludes).</summary>
    public IReadOnlyList<string> Skip { get; init; } = [];
    /// <summary>backup.json's kinds: with "memories", nothing but a photo or video is ever removed.</summary>
    public required string Kinds { get; init; }
    public IFileFacts Facts { get; init; } = new PortableFileFacts();
    /// <summary>"Making room: {done} of {n}".</summary>
    public IProgress<RoomProgress>? Progress { get; init; }
}

public sealed record RoomProgress(int Done, int Total);

/// <summary>
/// How Make room ended. <see cref="Dropped"/>: entries whose copy on the drive was gone or not the same (their
/// originals stayed). <see cref="Stopped"/>: it gave way before the end; doing it again simply continues.
/// </summary>
public sealed record RoomResult(int Removed, long Bytes, int Dropped, int Stayed, bool Recycled, bool Stopped = false);

/// <summary>
/// Make room by itself, and Make room now (move-spec/SPEC.md): removes originals that are safely backed up.
/// The index is a file on the drive and does not decide what is removed: a candidate is an entry marked "kept", with a
/// sound "remote" (<see cref="MoveCore.SoundRemote"/>), not marked damaged by a check (<see cref="MoveCore.IsDamaged"/>),
/// whose original is still here with the recorded size and date AND is a file the backup itself would copy today, its
/// kinds included (<see cref="BackupRunner.WouldBackUp"/>). <see cref="MoveCore.FreeUpPick"/> picks from those.
/// Just before each removal the copy is proved equal to the original, now, with nothing recorded trusted: the SHA-256
/// of the original read now against the SHA-256 of the copy read back whole from the drive (the lengths must match).
/// In a cloud folder a copy the sync app has already made online-only is accepted on its size and the sync app's
/// answer (reading it would download it again). Not equal, or gone: the original stays and the entry leaves the
/// index, so the next backup copies the file again.
/// </summary>
public static class MakeRoom
{
    /// <summary>The index entries whose original may be removed (see the class remarks).</summary>
    public static List<DriveIndexEntry> Candidates(DriveIndex index, IReadOnlyList<string> folders, IReadOnlyList<string> skip, IFileFacts facts, string kinds)
    {
        // One entry per original: of a file that was backed up twice, only the version that is here now can match.
        var bySource = new Dictionary<string, DriveIndexEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in index.Files)
        {
            // WouldBackUp first: it decides on the text whether the place is inside a chosen folder before it looks at
            // anything, and only then looks, below that folder. The index is a file on the drive, and looking at its
            // "source" first (SameAsRecorded) would let it name a network path that Windows then signs in to.
            if (e is null || e.Kept != true || !MoveCore.SoundRemote(e.Remote) || BackupCheck.IsDamaged(e)
                || !BackupRunner.WouldBackUp(e.Source, folders, skip, facts, kinds) || !SameAsRecorded(e)) continue;
            bySource[e.Source] = e;
        }
        return [.. bySource.Values];
    }

    private static bool SameAsRecorded(DriveIndexEntry e)
    {
        try
        {
            if (e.Source.Length == 0 || !Path.IsPathFullyQualified(e.Source)) return false;
            var fi = new FileInfo(e.Source);
            return fi.Exists && fi.Length == e.Size && DriveFiles.Ms(fi.LastWriteTimeUtc) == e.Mtime;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or SecurityException) { return false; }
    }

    private static long SafeMs(DriveIndexEntry e, long nowMs) =>
        DateTimeOffset.TryParse(e.Moved, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t)
            ? t.ToUnixTimeMilliseconds() : nowMs;       // no readable date: as if checked just now, so it is not picked yet

    /// <summary>
    /// Is the copy on the drive, right now, the same file as the original? Both are read and compared; nothing recorded
    /// is trusted. The read of the copy stops as soon as it runs longer than the original.
    /// </summary>
    private static async Task<bool> SameCopyAsync(RoomOptions o, string onDrive, DriveIndexEntry e, CancellationToken ct)
    {
        if (await o.Target.SizeAsync(onDrive, ct).ConfigureAwait(false) != e.Size) return false;
        if (FolderTarget.IsOriginal(o.Target, onDrive, e.Source)) return false;   // the original itself: comparing would always agree
        if (o.Target is ILinkTarget cloud)
        {
            // Already online-only: the sync app only does that to a file it has uploaded. Reading it would download it again.
            if (cloud.Cloud.IsOnlineOnly(cloud.LocalPath(onDrive)) == true) return true;
        }
        string mine;
        long length = 0;
        using (var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            var buf = new byte[1 << 20];
            var local = new FileStream(e.Source, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
            await using (local.ConfigureAwait(false))
            {
                int n;
                while ((n = await local.ReadAsync(buf, ct).ConfigureAwait(false)) > 0) { h.AppendData(buf, 0, n); length += n; }
            }
            if (length != e.Size) return false;
            mine = Convert.ToHexStringLower(h.GetHashAndReset());
            long got = 0;
            var copy = await o.Target.OpenReadAsync(onDrive, 0, ct).ConfigureAwait(false);
            await using (copy.ConfigureAwait(false))
            {
                int n;
                while ((n = await copy.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                {
                    got += n;
                    if (got > e.Size) return false;
                    h.AppendData(buf, 0, n);
                }
            }
            return got == e.Size && string.Equals(Convert.ToHexStringLower(h.GetHashAndReset()), mine, StringComparison.Ordinal);
        }
    }

    public static async Task<RoomResult> RunAsync(RoomOptions o, CancellationToken ct)
    {
        long nowMs = o.Time.GetUtcNow().ToUnixTimeMilliseconds();
        var byRemote = new Dictionary<string, DriveIndexEntry>(StringComparer.Ordinal);
        foreach (var e in Candidates(o.Index, o.Folders, o.Skip, o.Facts, o.Kinds)) byRemote[e.Remote] = e;
        var entries = byRemote.Values.Select(e => new RoomEntry(e.Remote, e.Size, SafeMs(e, nowMs))).ToList();
        IReadOnlyList<string> pick = o.Rule == "now"
            ? entries.OrderBy(e => e.Safe).ThenBy(e => e.Id, StringComparer.Ordinal).Select(e => e.Id).ToList()
            : MoveCore.FreeUpPick(entries, o.Rule, nowMs, o.Space.Free, o.Space.Total);

        string folder = MoveCore.Root + "/" + MoveCore.DeviceFolder(o.Device) + "/";
        string run = "room-" + o.Time.GetUtcNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        int removed = 0, dropped = 0, stayed = 0, sinceWrite = 0, done = 0;
        long bytes = 0;
        bool dirty = false, stopped = false;
        try
        {
            foreach (string remote in pick)
            {
                ct.ThrowIfCancellationRequested();
                if (o.Yield?.Invoke() == true) { stopped = true; break; }
                o.Progress?.Report(new RoomProgress(done, pick.Count));
                done++;
                var e = byRemote[remote];
                if (!BackupRunner.WouldBackUp(e.Source, o.Folders, o.Skip, o.Facts, o.Kinds) || !SameAsRecorded(e)) { stayed++; continue; }   // changed since it was picked: it stays (where first, as in Candidates)
                string onDrive = folder + e.Remote;

                // Just before removing: the copy is proved equal to the original, now.
                bool same;
                try { same = await SameCopyAsync(o, onDrive, e, ct).ConfigureAwait(false); }
                catch (FileNotFoundException) { same = false; }
                catch (Exception ex) when (ex is UnauthorizedAccessException or DirectoryNotFoundException) { stayed++; continue; }   // the original cannot be read: it stays, and so does its entry
                if (!same)
                {
                    // Not equal, or gone: the original stays, and without its entry the next run copies it again.
                    o.Index.Files.Remove(e);
                    dirty = true;
                    dropped++;
                    o.Audit?.Invoke(new AuditRecord
                    {
                        Action = "make-room", Path = e.Source, Bytes = e.Size, Outcome = "skipped", Reason = "the copy on the drive is gone or not the same",
                        Destination = o.Drive.Label + ": " + onDrive,
                    });
                    continue;
                }
                // The original's size and date once more, after the comparison and immediately before the removal.
                if (!SameAsRecorded(e)) { stayed++; continue; }
                string? reason = o.Remover.Remove(e.Source);
                if (reason is not null)
                {
                    stayed++;
                    o.Audit?.Invoke(new AuditRecord { Action = "make-room", Path = e.Source, Bytes = e.Size, Outcome = "skipped", Reason = reason, Destination = o.Drive.Label + ": " + onDrive });
                    continue;
                }
                // As steps 5 and 6 of a move: "kept" is dropped, and the file joins the Moved list, where Bring back works on it.
                int at = o.Index.Files.IndexOf(e);
                if (at >= 0) o.Index.Files[at] = e with { Kept = null };
                dirty = true;
                removed++;
                bytes += e.Size;
                o.Store.AddMoved(new MovedRecord
                {
                    Id = run + "/" + removed, Name = Path.GetFileName(e.Source), Source = e.Source, Remote = onDrive, DriveId = o.Drive.Id, DriveLabel = o.Drive.Label,
                    Size = e.Size, Mtime = e.Mtime, Sha256 = e.Sha256, Moved = DriveFiles.Iso(o.Time.GetUtcNow()),
                });
                o.Audit?.Invoke(new AuditRecord
                {
                    Action = "make-room", Path = e.Source, Bytes = e.Size, Mode = o.Recycle ? "recycle" : "permanent", Outcome = "done",
                    Destination = o.Drive.Label + ": " + onDrive,
                });
                // The index may wait: a stale "kept" is harmless, since the original is no longer here to be picked.
                if (++sinceWrite >= 20)
                {
                    await DriveFiles.WriteIndexAsync(o.Target, o.Index with { Device = o.Device }, ct).ConfigureAwait(false);
                    sinceWrite = 0;
                    dirty = false;
                }
            }
            if (!stopped) o.Progress?.Report(new RoomProgress(done, pick.Count));
        }
        finally
        {
            if (dirty)
            {
                try { await DriveFiles.WriteIndexAsync(o.Target, o.Index with { Device = o.Device }, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or InvalidOperationException) { }
            }
            if (removed > 0 || dropped > 0)
                o.Audit?.Invoke(new AuditRecord
                {
                    Action = "make-room-summary", Bytes = o.Recycle ? 0 : bytes, Mode = o.Recycle ? "recycle" : "permanent", Outcome = stopped ? "stopped" : "done", Destination = o.Drive.Label,
                    Reason = $"{removed} removed ({o.Rule}), {dropped} copies gone or not the same, {stayed} stayed",
                });
        }
        return new RoomResult(removed, bytes, dropped, stayed, o.Recycle, stopped);
    }
}
