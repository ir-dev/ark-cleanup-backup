using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using ArkCleanup.Json;

namespace ArkCleanup.Moving;

/// <summary>
/// What "Move to a drive" keeps on this PC, in the app's data folder (%LOCALAPPDATA%\ARK Cleanup\): drives.json
/// (remembered drives, no passwords), moves\&lt;id&gt;.json (journals), moved.json (the Moved list), backup.json (Back up
/// by itself: its settings and last result), family.json (everyone who backs up to the drive, as the last run found them)
/// and release.json (files waiting for a cloud's sync app to free their space).
/// Every write goes to a temporary file of its own first and replaces the old one, so a crash never leaves half a file.
/// Two lock files, move.lock and backup.lock, keep the app and its background backup (another process) apart, and a
/// third, state.lock, is held for the moment a list is read, changed and written again, so that two processes never
/// write over each other's change. A list that exists but cannot be read right now is never replaced by an empty one.
/// </summary>
public sealed class MoveStore(string? dataDir)
{
    private readonly object _gate = new();
    private int _stateDepth;
    private FileStream? _stateLock;

    public string? DataDir => dataDir;

    private string? PathOf(string name) => dataDir is null ? null : Path.Combine(dataDir, name);

    public IReadOnlyList<DriveRecord> Drives() => Read(PathOf("drives.json"), ArkCleanupJson.Default.DriveList)?.Drives ?? [];

    public DriveRecord? Drive(string id) => Drives().FirstOrDefault(d => d.Id == id);

    public void SaveDrive(DriveRecord drive) => Change(() =>
    {
        var list = ReadForChange(PathOf("drives.json"), ArkCleanupJson.Default.DriveList)?.Drives.Where(d => d.Id != drive.Id).ToList() ?? [];
        list.Insert(0, drive);
        Write(PathOf("drives.json"), new DriveList { Drives = list }, ArkCleanupJson.Default.DriveList);
    });

    public void ForgetDrive(string id) => Change(() =>
    {
        var list = ReadForChange(PathOf("drives.json"), ArkCleanupJson.Default.DriveList)?.Drives ?? [];
        Write(PathOf("drives.json"), new DriveList { Drives = list.Where(d => d.Id != id).ToList() }, ArkCleanupJson.Default.DriveList);
    });

    public void SaveJob(MoveJob job)
    {
        lock (_gate) Write(PathOf(Path.Combine("moves", job.Id + ".json")), job, ArkCleanupJson.Default.MoveJob);
    }

    public MoveJob? Job(string id) => Read(PathOf(Path.Combine("moves", id + ".json")), ArkCleanupJson.Default.MoveJob);

    /// <summary>The journal id of Back up by itself: one journal, reused by every run.</summary>
    public const string BackupJobId = "backup";

    /// <summary>A move that did not finish (the app closed, the PC restarted): it carries on from its journal. Never the backup's journal: that carries on by itself.</summary>
    public MoveJob? Unfinished()
    {
        string? dir = PathOf("moves");
        if (dir is null || !Directory.Exists(dir)) return null;
        try
        {
            return Directory.EnumerateFiles(dir, "*.json")
                .Select(f => Read(f, ArkCleanupJson.Default.MoveJob))
                .Where(j => j is { IsOpen: true, Keep: false })
                .OrderByDescending(j => j!.Started, StringComparer.Ordinal)
                .FirstOrDefault();
        }
        catch (IOException) { return null; }
    }

    // ------------------------------------------------------------------------------------------ back up by itself

    private BackupSettings? _backupMemory;
    private ReleaseList? _releaseMemory;

    /// <summary>backup.json; the defaults (off) when there is none.</summary>
    public BackupSettings Backup() => (dataDir is null ? _backupMemory : Read(PathOf("backup.json"), ArkCleanupJson.Default.BackupSettings)) ?? new BackupSettings();

    public void SaveBackup(BackupSettings settings) => Change(() =>
    {
        if (dataDir is null) _backupMemory = settings;
        else Write(PathOf("backup.json"), settings, ArkCleanupJson.Default.BackupSettings);
    });

    /// <summary>
    /// Reads backup.json, changes it and writes it, in one step, also against the other process (the app and its
    /// background run both write results). Throws IOException, and changes nothing, when backup.json is there but cannot
    /// be read: writing the defaults over it would switch the backup off.
    /// </summary>
    public BackupSettings UpdateBackup(Func<BackupSettings, BackupSettings> change)
    {
        BackupSettings next = new();
        Change(() =>
        {
            var now = dataDir is null ? _backupMemory : ReadForChange(PathOf("backup.json"), ArkCleanupJson.Default.BackupSettings);
            next = change(now ?? new BackupSettings());
            if (dataDir is null) _backupMemory = next;
            else Write(PathOf("backup.json"), next, ArkCleanupJson.Default.BackupSettings);
        });
        return next;
    }

    private string? _familyMemory;

    /// <summary>The most family.json may hold: 51 status files of 64 KiB each, and room to spare. A longer one is not read.</summary>
    private const long FamilyMaxBytes = 8L * 1024 * 1024;

    /// <summary>
    /// family.json as text: who backs up to the drive, as the last run that reached it found them (SPEC.md "Everyone on
    /// the drive"). Null when there is none, or it cannot be read. What it holds came from files on a drive: it is only
    /// ever shown (<see cref="BackupFamily"/>), never acted on.
    /// </summary>
    public string? FamilyNote()
    {
        string? file = PathOf("family.json");
        if (file is null) return _familyMemory;
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists || info.Length > FamilyMaxBytes) return null;
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs, System.Text.Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public void SaveFamilyNote(string json)
    {
        lock (_gate)
        {
            if (dataDir is null) _familyMemory = json;
            else WriteText(PathOf("family.json"), json);
        }
    }

    private string? _taskMemory;

    /// <summary>backup-task.txt: what the background job was last registered with (null: no job). Saves asking Task Scheduler at every start.</summary>
    public string? TaskNote()
    {
        string? file = PathOf("backup-task.txt");
        if (file is null) return _taskMemory;
        try { return File.Exists(file) ? File.ReadAllText(file).Trim() : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public void SaveTaskNote(string? note)
    {
        lock (_gate)
        {
            string? file = PathOf("backup-task.txt");
            if (file is null) { _taskMemory = note; return; }
            try
            {
                if (note is null) File.Delete(file);
                else { Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllText(file, note); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>release.json: files that are now only in a cloud folder and still take room here until the sync app has uploaded them.</summary>
    public ReleaseList Release() => (dataDir is null ? _releaseMemory : Read(PathOf("release.json"), ArkCleanupJson.Default.ReleaseList)) ?? new ReleaseList();

    public void SaveRelease(ReleaseList list) => Change(() =>
    {
        if (dataDir is null) _releaseMemory = list;
        else Write(PathOf("release.json"), list, ArkCleanupJson.Default.ReleaseList);
    });

    /// <summary>Changes release.json in one step, also against the other process.</summary>
    public void UpdateRelease(Func<ReleaseList, ReleaseList> change) => Change(() =>
    {
        var old = (dataDir is null ? _releaseMemory : ReadForChange(PathOf("release.json"), ArkCleanupJson.Default.ReleaseList)) ?? new ReleaseList();
        SaveRelease(change(old));
    });

    public void AddRelease(ReleaseEntry entry) => UpdateRelease(old =>
    {
        var files = old.Files.Where(f => !string.Equals(f.Path, entry.Path, StringComparison.OrdinalIgnoreCase)).ToList();
        files.Add(entry);
        return old with { Files = files };
    });

    // ------------------------------------------------------------------------------------------ one at a time

    public const string MoveLock = "move";
    public const string BackupLock = "backup";

    /// <summary>
    /// Takes move.lock or backup.lock; null when another process (or another part of this one) holds it. The lock is a
    /// file held open without sharing, so it is gone the moment its holder ends, however it ends.
    /// </summary>
    public IDisposable? TryLock(string name, int tries = 5)
    {
        string? file = PathOf(name + ".lock");
        if (file is null) return MemoryLock.TryTake(this, name);
        for (int i = 0; i < tries; i++)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.None);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (i + 1 < tries) Thread.Sleep(100);
        }
        return null;
    }

    /// <summary>Does anyone hold move.lock or backup.lock right now?</summary>
    public bool IsLocked(string name)
    {
        string? file = PathOf(name + ".lock");
        if (file is null) return MemoryLock.IsHeld(this, name);
        if (!File.Exists(file)) return false;
        try
        {
            using var probe = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.None);
            return false;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    /// <summary>Locks for a store without a folder (tests of the screens).</summary>
    private sealed class MemoryLock(MoveStore store, string name) : IDisposable
    {
        private static readonly HashSet<(MoveStore, string)> Held = [];
        public static IDisposable? TryTake(MoveStore store, string name)
        {
            lock (Held) return Held.Add((store, name)) ? new MemoryLock(store, name) : null;
        }
        public static bool IsHeld(MoveStore store, string name)
        {
            lock (Held) return Held.Contains((store, name));
        }
        public void Dispose()
        {
            lock (Held) Held.Remove((store, name));
        }
    }

    public IReadOnlyList<MovedRecord> Moved() => Read(PathOf("moved.json"), ArkCleanupJson.Default.MovedList)?.Files ?? [];

    public void AddMoved(MovedRecord record) => Change(() =>
    {
        var list = ReadForChange(PathOf("moved.json"), ArkCleanupJson.Default.MovedList)?.Files.Where(m => m.Id != record.Id).ToList() ?? [];
        list.Insert(0, record);
        Write(PathOf("moved.json"), new MovedList { Files = list }, ArkCleanupJson.Default.MovedList);
    });

    public void MarkBroughtBack(string id) => Change(() =>
    {
        var list = (ReadForChange(PathOf("moved.json"), ArkCleanupJson.Default.MovedList)?.Files ?? []).Select(m => m.Id == id ? m with { BroughtBack = true } : m).ToList();
        Write(PathOf("moved.json"), new MovedList { Files = list }, ArkCleanupJson.Default.MovedList);
    });

    /// <summary>How long a change waits for the other process to finish its own (it holds state.lock only for a read and a write).</summary>
    internal static TimeSpan StateWait { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Runs one read-change-write while holding the in-process gate and state.lock (another process: the background
    /// backup, or a second window). Re-entrant within this thread. If the other process holds state.lock for longer
    /// than <see cref="StateWait"/> it is stuck, and the change goes ahead (the lock is gone when a process ends).
    /// </summary>
    private void Change(Action change)
    {
        lock (_gate)
        {
            if (_stateDepth++ == 0 && dataDir is not null) _stateLock = TakeStateLock();
            try { change(); }
            finally
            {
                if (--_stateDepth == 0)
                {
                    _stateLock?.Dispose();
                    _stateLock = null;
                }
            }
        }
    }

    private FileStream? TakeStateLock()
    {
        string file = PathOf("state.lock")!;
        long start = Environment.TickCount64;
        while (true)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.None);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (Environment.TickCount64 - start > StateWait.TotalMilliseconds) return null;
                Thread.Sleep(25);
            }
        }
    }

    /// <summary>A list as it is now; null when it is not there or not readable (a damaged file reads as none).</summary>
    private static T? Read<T>(string? file, JsonTypeInfo<T> info) where T : class
    {
        try { return ReadForChange(file, info); }
        catch (IOException) { return null; }
    }

    /// <summary>
    /// A list about to be changed: null when it is not there or damaged (not JSON); IOException when it is there but
    /// cannot be read even after a few tries (another program has it open), so the change is not written over it.
    /// </summary>
    private static T? ReadForChange<T>(string? file, JsonTypeInfo<T> info) where T : class
    {
        if (file is null) return null;
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                if (!File.Exists(file)) return null;
                // Shared for writing and deleting too, so a writer can replace the file while it is being read.
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return JsonSerializer.Deserialize(fs, info);
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            catch (JsonException) { return null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= 4) throw new IOException($"{Path.GetFileName(file)} cannot be read right now.", ex);
                Thread.Sleep(20 * (attempt + 1));
            }
        }
    }

    /// <summary>Writes a temporary file of its own (two writers never share one) and moves it over the list, trying again for a moment while a reader has the list open.</summary>
    private static void Write<T>(string? file, T value, JsonTypeInfo<T> info) => WriteText(file, JsonSerializer.Serialize(value, info));

    private static void WriteText(string? file, string text)
    {
        if (file is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string tmp = file + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        File.WriteAllText(tmp, text);
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(tmp, file, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= 9)
                {
                    try { File.Delete(tmp); } catch (Exception) { }
                    throw;
                }
                Thread.Sleep(20 * (attempt + 1));
            }
        }
    }
}
