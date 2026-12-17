using System.Security;
using System.Security.Cryptography;
using System.Text.Json;
using ArkCleanup.Audit;

namespace ArkCleanup.Moving;

/// <summary>One device folder on the drive that can be brought back: "{device folder} · {n} files · {size}".</summary>
public sealed record RestoreFolder
{
    /// <summary>The folder's name below ARK Cleanup/ on the drive.</summary>
    public required string Folder { get; init; }
    /// <summary>This PC's own folder: the folder's name is this device's, and so is the device its index names.</summary>
    public bool Own { get; init; }
    /// <summary>One version per original (<see cref="MoveCore.RestorePick"/>).</summary>
    public required IReadOnlyList<DriveIndexEntry> Files { get; init; }
    public long Bytes => Files.Sum(f => f.Size);
}

public sealed record RestoreProgress(int Done, int Total);

public sealed record RestoreResult(int Restored, int AlreadyHere, int Failed, long Bytes)
{
    /// <summary>"" or why nothing was brought back: SPEC.md's busy words when a move or a backup keeps the drive (<see cref="RestoreAll.RunHoldingAsync"/>).</summary>
    public string Error { get; init; } = "";
}

/// <summary>What a restore would need: the files not already here, their size, and this PC's free room (fit_check decides).</summary>
public sealed record RestoreCheck(int ToCopy, int AlreadyHere, long Needed, long Free, bool Fits);

/// <summary>
/// Bring everything back (move-spec/SPEC.md): the drive alone is enough to restore every file, on this PC or a new one.
/// The index is a file on a drive and is not trusted to choose any place it likes: a file goes to its recorded place
/// only in this PC's own folder, below the user profile, and only where <see cref="MoveCore.RestoreRelative"/> leaves
/// that place unchanged; everything else goes below the profile at RestoreRelative(remote), which sends hidden places,
/// the system's own folders and anything from outside the profile to "ARK Cleanup restored". Nothing is ever
/// overwritten, the copies on the drive stay, and running it again is the resume.
/// An index entry is used only when it is sound (it names a file inside its own device folder and its size and date
/// are whole numbers), and a copy that turns out longer than the index says is refused, so a drive cannot fill the PC.
/// </summary>
public static class RestoreAll
{
    /// <summary>Every device folder with a readable index, this PC's own first.</summary>
    public static async Task<IReadOnlyList<RestoreFolder>> ListAsync(IMoveTarget target, string device, CancellationToken ct)
    {
        string own = MoveCore.DeviceFolder(device);
        var list = new List<RestoreFolder>();
        foreach (string name in await target.ListFoldersAsync(MoveCore.Root, ct).ConfigureAwait(false))
        {
            if (name.Length == 0 || name is "." or ".." || name.Contains('/') || name.Contains('\\')) continue;
            (string Device, List<DriveIndexEntry> Files)? index;
            try { index = await ReadFolderIndexAsync(target, name, ct).ConfigureAwait(false); }
            catch (IOException) { continue; }
            if (index is not { } read) continue;
            var byRemote = new Dictionary<string, DriveIndexEntry>(StringComparer.Ordinal);
            foreach (var e in read.Files) byRemote[e.Remote] = e;
            var pick = MoveCore.RestorePick(read.Files.Select(e => new RestoreEntry(e.Remote, e.Source, e.Mtime, e.Moved)));
            var files = pick.Where(byRemote.ContainsKey).Select(r => byRemote[r]).ToList();
            if (files.Count == 0) continue;
            bool mine = string.Equals(name, own, StringComparison.Ordinal) && string.Equals(read.Device, device, StringComparison.Ordinal);
            list.Add(new RestoreFolder { Folder = name, Own = mine, Files = files });
        }
        return [.. list.OrderByDescending(f => f.Own).ThenBy(f => f.Folder, StringComparer.Ordinal)];
    }

    /// <summary>
    /// A device folder's index, read entry by entry: it may come from another app, another version, or anyone who had
    /// the drive. Null when there is none or it is not an index at all. Only sound entries are returned
    /// (<see cref="Sound"/>); the others are ignored and never counted.
    /// </summary>
    private static async Task<(string Device, List<DriveIndexEntry> Files)?> ReadFolderIndexAsync(IMoveTarget target, string folder, CancellationToken ct)
    {
        string path = MoveCore.Root + "/" + folder + "/" + MoveCore.Index;
        if (await target.SizeAsync(path, ct).ConfigureAwait(false) < 0) return null;
        var bytes = await DriveFiles.ReadAllAsync(target, path, 256L * 1024 * 1024, ct).ConfigureAwait(false);
        try
        {
            using var doc = JsonDocument.Parse(bytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array) return null;
            string device = Text(doc.RootElement, "device") ?? "";
            var list = new List<DriveIndexEntry>();
            foreach (var e in files.EnumerateArray())
                if (Sound(e) is { } entry) list.Add(entry);
            return (device, list);
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// An entry that may be used (SPEC.md): "remote" is a string naming a file inside the device folder
    /// (<see cref="MoveCore.SoundRemote"/>: not empty, no backslash or NUL, and no empty, "." or ".." segment, so it
    /// cannot start with "/" or climb out), and "size" (0 or more) and "mtime" are whole numbers. Anything else: null.
    /// So is an entry with a name no text can hold (a lone half of a UTF-16 pair): it is skipped and stops nothing. And
    /// an entry Check my backup marked damaged (<see cref="MoveCore.IsDamaged"/>) is no copy to bring back.
    /// </summary>
    internal static DriveIndexEntry? Sound(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || MoveCore.IsDamaged(e)) return null;
        if (!e.TryGetProperty("size", out var s) || s.ValueKind != JsonValueKind.Number || !s.TryGetInt64(out long size) || size < 0) return null;
        if (!e.TryGetProperty("mtime", out var m) || m.ValueKind != JsonValueKind.Number || !m.TryGetInt64(out long mtime)) return null;
        string? remote = Text(e, "remote"), source = Text(e, "source", ""), sha256 = Text(e, "sha256", ""), moved = Text(e, "moved", "");
        if (!MoveCore.SoundRemote(remote) || source is null || sha256 is null || moved is null) return null;
        return new DriveIndexEntry { Remote = remote!, Source = source, Size = size, Mtime = mtime, Sha256 = sha256, Moved = moved };
    }

    /// <summary>
    /// A text member: its text; <paramref name="missing"/> when it is not there or not text; null when it cannot be
    /// read as text at all (a lone half of a UTF-16 pair).
    /// </summary>
    private static string? Text(JsonElement o, string name, string? missing = null)
    {
        if (!o.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String) return missing;
        try { return v.GetString(); }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>
    /// Where a file goes, or null when no safe place can be made for it. Always below <paramref name="profile"/>.
    /// </summary>
    public static string? PlaceOf(DriveIndexEntry e, bool own, string profile)
    {
        try
        {
            string prof = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile));
            string? rel = null;
            // To "source" only when all three hold: this PC's own folder (and a path of this platform), below the user
            // profile, and restore_relative leaves the path below the profile unchanged.
            if (own && e.Source.Length > 0 && Path.IsPathFullyQualified(e.Source))
            {
                string full = Path.GetFullPath(e.Source);
                if (full.StartsWith(prof + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(full, e.Source.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar), StringComparison.Ordinal))
                {
                    string below = full[(prof.Length + 1)..].Replace('\\', '/');
                    if (MoveCore.RestoreRelative(below) == below && Segments(below).All(s => MoveCore.SafeName(s) == s)) rel = below;
                }
            }
            // Otherwise below the profile at restore_relative(remote), every name made safe for this file system.
            rel ??= string.Join('/', Segments(MoveCore.RestoreRelative(e.Remote)).Select(MoveCore.SafeName));
            string target = Path.GetFullPath(Path.Combine(prof, rel.Replace('/', Path.DirectorySeparatorChar)));
            return target.StartsWith(prof + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? target : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or SecurityException) { return null; }
    }

    private static string[] Segments(string path) => path.Split('/', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The name a file would get, or null when it is already here (same size and date).</summary>
    private static string? FreeName(string target, DriveIndexEntry e, out bool already)
    {
        already = false;
        string dir = Path.GetDirectoryName(target)!, name = Path.GetFileName(target);
        for (int n = 1; n < 1000; n++)
        {
            string candidate = Path.Combine(dir, n == 1 ? name : MoveCore.CollisionName(name, n));
            var fi = new FileInfo(candidate);
            if (fi.Exists)
            {
                if (fi.Length == e.Size && DriveFiles.Ms(fi.LastWriteTimeUtc) == e.Mtime) { already = true; return null; }
                continue;
            }
            if (Directory.Exists(candidate)) continue;
            return candidate;
        }
        return null;
    }

    /// <summary>Room first (SPEC.md): this PC's free space against the sizes of the files that are not here yet.</summary>
    public static RestoreCheck Check(RestoreFolder folder, string profile, long free)
    {
        int copy = 0, here = 0;
        long needed = 0;
        var items = new List<(string, long)>();
        foreach (var e in folder.Files)
        {
            string? target = PlaceOf(e, folder.Own, profile);
            if (target is null) continue;
            try
            {
                FreeName(target, e, out bool already);
                if (already) { here++; continue; }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            copy++;
            needed += e.Size;
            items.Add((e.Remote, e.Size));
        }
        var fit = MoveCore.FitCheck(free, items, null);
        return new RestoreCheck(copy, here, needed, free, fit.Fits || fit.Unknown || items.Count == 0);
    }

    public static async Task<RestoreResult> RunAsync(IMoveTarget target, RestoreFolder folder, string profile, string driveId, string driveLabel, MoveStore? store,
        IProgress<RestoreProgress>? progress, Action<AuditRecord>? audit, CancellationToken ct)
    {
        int restored = 0, here = 0, failed = 0, done = 0;
        long bytes = 0;
        var moved = store?.Moved() ?? [];
        try
        {
            foreach (var e in folder.Files)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(new RestoreProgress(done, folder.Files.Count));
                done++;
                string remote = MoveCore.Root + "/" + folder.Folder + "/" + e.Remote;
                string? place = PlaceOf(e, folder.Own, profile);
                if (place is null) { failed++; continue; }
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(place)!);
                    string? dest = FreeName(place, e, out bool already);
                    if (already) { here++; continue; }
                    if (dest is null) { failed++; continue; }
                    // A wrong hash deletes the part file and starts that file once more.
                    bool ok = await CopyAsync(target, remote, dest, e, ct).ConfigureAwait(false) || await CopyAsync(target, remote, dest, e, ct).ConfigureAwait(false);
                    if (!ok) { failed++; continue; }
                    restored++;
                    bytes += e.Size;
                    if (folder.Own && store is not null)
                        foreach (var m in moved.Where(m => !m.BroughtBack && m.DriveId == driveId && m.Remote == remote)) store.MarkBroughtBack(m.Id);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or InvalidOperationException or SecurityException
                                               or ArgumentException or NotSupportedException)
                {
                    if (ex is DriveGoneException) throw;
                    failed++;               // one entry the index got wrong stops nothing
                }
            }
            progress?.Report(new RestoreProgress(done, folder.Files.Count));
        }
        finally
        {
            audit?.Invoke(new AuditRecord
            {
                Action = "bring-back-all", Bytes = bytes, Outcome = failed > 0 ? "some-failed" : "done", Destination = driveLabel + ": " + MoveCore.Root + "/" + folder.Folder,
                Reason = $"{restored} brought back, {here} already here, {failed} failed",
            });
        }
        return new RestoreResult(restored, here, failed, bytes);
    }

    /// <summary>
    /// Bring everything back as the screen starts it: it holds the drive like any other work (SPEC.md "Bring everything
    /// back"), then <see cref="RunAsync"/>. While it runs no backup run, Check my backup or Make room works on the drive
    /// (they find backup.lock held: a check and Make room now say SPEC.md's busy words, a backup run waits for its next
    /// turn). A backup already at work gives way after its current chunk, as it does to a move by hand, and is waited
    /// for up to <paramref name="wait"/> (60 s when left out). When a move or a backup keeps the drive, nothing is
    /// brought back and <see cref="RestoreResult.Error"/> has the busy words.
    /// </summary>
    public static async Task<RestoreResult> RunHoldingAsync(IMoveTarget target, RestoreFolder folder, string profile, DriveRecord drive, MoveStore store,
        IProgress<RestoreProgress>? progress, Action<AuditRecord>? audit, CancellationToken ct, TimeSpan? wait = null)
    {
        string why = "";
        using var held = await HoldAsync(store, wait ?? TimeSpan.FromSeconds(60), w => why = w, ct).ConfigureAwait(false);
        if (held is null) return new RestoreResult(0, 0, 0, 0) { Error = why };
        return await RunAsync(target, folder, profile, drive.Id, drive.Label, store, progress, audit, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Holds the drive for Bring everything back: move.lock first, as a move by hand takes it, so a backup at work (in
    /// this app or the scheduled task) stops after its current chunk; then backup.lock, which a backup run, a check and
    /// Make room now all take, waited for up to <paramref name="wait"/>. Null, with the busy words told to
    /// <paramref name="why"/>, when a move holds the drive or the backup does not let go in time.
    /// </summary>
    public static async Task<IDisposable?> HoldAsync(MoveStore store, TimeSpan wait, Action<string>? why, CancellationToken ct)
    {
        var move = store.TryLock(MoveStore.MoveLock, tries: 1);
        if (move is null) { why?.Invoke(MoveWords.BusyWithMove); return null; }
        try
        {
            var waited = System.Diagnostics.Stopwatch.StartNew();
            IDisposable? backup;
            while ((backup = store.TryLock(MoveStore.BackupLock, tries: 1)) is null)
            {
                if (waited.Elapsed >= wait)
                {
                    move.Dispose();
                    why?.Invoke(MoveWords.BusyWithBackup);
                    return null;
                }
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
            return new Both(move, backup);
        }
        catch
        {
            move.Dispose();
            throw;
        }
    }

    private sealed class Both(IDisposable first, IDisposable second) : IDisposable
    {
        public void Dispose()
        {
            second.Dispose();
            first.Dispose();
        }
    }

    /// <summary>
    /// Copies one file to part_name next to its place, in chunks, carrying on from a part file an earlier try left
    /// (resume_from(its size, its size), after hashing what it holds); checks the SHA-256 against the index; renames it;
    /// sets its date. False when the hash is wrong, or when more bytes arrive than the index says (the copy stops at
    /// once, so a drive cannot fill the PC); the part file is then deleted.
    /// </summary>
    private static async Task<bool> CopyAsync(IMoveTarget target, string remote, string dest, DriveIndexEntry e, CancellationToken ct)
    {
        string part = Path.Combine(Path.GetDirectoryName(dest)!, MoveCore.PartName(Path.GetFileName(dest)));
        if (await target.SizeAsync(remote, ct).ConfigureAwait(false) < 0) return false;
        bool longer = false;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[1 << 20];
        long from = 0;
        var partInfo = new FileInfo(part);
        if (partInfo.Exists)
        {
            if ((partInfo.Attributes & FileAttributes.ReparsePoint) != 0 || partInfo.Length > e.Size) File.Delete(part);
            else from = MoveCore.ResumeFrom(partInfo.Length, partInfo.Length);
        }
        var file = new FileStream(part, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1 << 20);
        await using (file.ConfigureAwait(false))
        {
            file.SetLength(from);
            long read = 0;
            while (read < from)
            {
                int n = await file.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, from - read)), ct).ConfigureAwait(false);
                if (n == 0) break;
                hash.AppendData(buf, 0, n);
                read += n;
            }
            file.Seek(from, SeekOrigin.Begin);
            var src = await target.OpenReadAsync(remote, from, ct).ConfigureAwait(false);
            await using (src.ConfigureAwait(false))
            {
                long written = from;
                int n;
                while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                {
                    written += n;
                    if (written > e.Size) { longer = true; break; }       // longer than the index says: not the file it describes
                    hash.AppendData(buf, 0, n);
                    await file.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                }
            }
            file.Flush(flushToDisk: true);
        }
        string got = Convert.ToHexStringLower(hash.GetHashAndReset());
        bool sized = !longer && new FileInfo(part).Length == e.Size;
        if (!sized || (e.Sha256.Length > 0 && !string.Equals(got, e.Sha256, StringComparison.OrdinalIgnoreCase)))
        {
            File.Delete(part);
            return false;
        }
        File.Move(part, dest, overwrite: false);
        try { File.SetLastWriteTimeUtc(dest, DriveFiles.FromMs(e.Mtime)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException) { }
        return true;
    }
}
