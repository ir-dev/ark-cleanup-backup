using System.Collections.Concurrent;
using ArkCleanup.Platform;

namespace ArkCleanup.Moving;

/// <summary>The drive filled up while writing.</summary>
public sealed class DriveFullException : IOException
{
    public DriveFullException() : base(MoveWords.ReasonFull) { }
    public DriveFullException(string message) : base(message) { }
    public DriveFullException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// A link (symbolic link, junction, mount point) below the drive's top folder. It is never followed (SPEC.md "On the
/// drive", Links): one that pointed back into this PC would make the original its own "copy", and removing the
/// original would then remove the only one.
/// </summary>
public sealed class LinkOnDriveException : IOException
{
    public LinkOnDriveException() : base(MoveWords.ReasonRejected) { }
    public LinkOnDriveException(string message) : base(message) { }
    public LinkOnDriveException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// Signing in again to the backup's drive found another drive at its address, or one with no marker (SPEC.md
/// "Signing in again proves the drive"): nothing was written there, and the backup keeps its drive.
/// </summary>
public sealed class NotTheDriveException : IOException
{
    public NotTheDriveException() : base(MoveWords.NotTheDriveText("")) { }
    public NotTheDriveException(string message) : base(message) { }
    public NotTheDriveException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>The drive stopped answering (unplugged, Wi-Fi gone, router restarted).</summary>
public sealed class DriveGoneException : IOException
{
    public DriveGoneException() : base(MoveWords.ReasonGone) { }
    public DriveGoneException(string message) : base(message) { }
    public DriveGoneException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// The drive asks to be signed in again: an FTP server that now refuses the stored password. It is an
/// <see cref="UnauthorizedAccessException"/>, so everything that took a refused sign-in as one still does; Check my
/// backup takes it, as a certificate question (<see cref="ServerTrustException"/>), for a drive that went away.
/// </summary>
public sealed class DriveSignInException : UnauthorizedAccessException
{
    public DriveSignInException() : base(MoveWords.WrongPassword) { }
    public DriveSignInException(string message) : base(message) { }
    public DriveSignInException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>An address that is not on the home network: refused before any packet is sent.</summary>
public sealed class NotHomeNetworkException : Exception
{
    public NotHomeNetworkException() : base("Not on the home network.") { }
    public NotHomeNetworkException(string address) : base(MoveWords.NotHome(address)) { Address = address; }
    public NotHomeNetworkException(string message, Exception inner) : base(message, inner) { }
    public string? Address { get; }
}

/// <summary>
/// Writes one file on the drive from an offset. <see cref="CommitAsync"/> after each chunk returns once the drive has
/// it (a folder flushes to disk; FTP cannot tell, so resuming asks the server for the size instead).
/// Disposing without <see cref="CompleteAsync"/> abandons the write, keeping what the drive already has.
/// </summary>
public abstract class TargetWriter : IAsyncDisposable
{
    public abstract ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct);
    public abstract ValueTask CommitAsync(CancellationToken ct);
    /// <summary>Finishes the file at <paramref name="length"/> bytes (a folder cuts off anything longer).</summary>
    public abstract ValueTask CompleteAsync(long length, CancellationToken ct);
    public abstract ValueTask DisposeAsync();
}

/// <summary>
/// A drive, as the move engine sees it. Paths are "/"-separated and relative to the folder ARK Cleanup/ lives in.
/// Implementations turn their own errors into <see cref="DriveFullException"/> and <see cref="DriveGoneException"/>
/// where they can tell; any other IOException makes the engine ask <see cref="IsReachableAsync"/>.
/// </summary>
public interface IMoveTarget : IAsyncDisposable
{
    /// <summary>"NTFS", "exFAT", "FAT32"…; null when the drive does not say (FTP).</summary>
    string? FileSystem { get; }
    /// <summary>True when single chunks can be rewritten in place (a folder). FTP re-sends from the first bad chunk.</summary>
    bool CanRewriteInPlace { get; }
    /// <summary>True for plain (unencrypted) FTP.</summary>
    bool IsPlain { get; }
    Task EnsureFolderAsync(string path, CancellationToken ct);
    /// <summary>The file's size, or -1 when it is not there.</summary>
    Task<long> SizeAsync(string path, CancellationToken ct);
    Task<TargetWriter> OpenWriteAsync(string path, long offset, CancellationToken ct);
    Task<Stream> OpenReadAsync(string path, long offset, CancellationToken ct);
    /// <summary>Renames a file; false (and nothing changed) when <paramref name="to"/> already exists.</summary>
    Task<bool> RenameAsync(string from, string to, CancellationToken ct);
    /// <summary>Deletes a file; a file that is not there is not an error.</summary>
    Task DeleteAsync(string path, CancellationToken ct);
    /// <summary>Sets the file's date if the drive allows it; false when it does not.</summary>
    Task<bool> SetModifiedAsync(string path, DateTime utc, CancellationToken ct);
    /// <summary>Free bytes, or -1 when the drive does not say.</summary>
    Task<long> FreeBytesAsync(CancellationToken ct);
    Task<bool> IsReachableAsync(CancellationToken ct);
    /// <summary>The names of the folders directly inside <paramref name="path"/> (Bring everything back lists the device folders); empty when it is not there.</summary>
    Task<IReadOnlyList<string>> ListFoldersAsync(string path, CancellationToken ct);
}

/// <summary>Opens a connection to a drive, again after it was lost (the engine reconnects through this).</summary>
public interface IMoveTargetSource
{
    Task<IMoveTarget> OpenAsync(CancellationToken ct);
}

/// <summary>Volume facts for a folder: Windows asks GetDiskFreeSpaceEx/GetVolumeInformation, which also answer for \\host\share.</summary>
public interface IVolumeInfo
{
    /// <summary>Free and total bytes (-1 when unknown) and the file system name (null when unknown).</summary>
    (long Free, long Total, string? FileSystem) Query(string path);
}

/// <summary>DriveInfo: right for drive letters and mount points; unknown for anything else.</summary>
public sealed class PortableVolumeInfo : IVolumeInfo
{
    public static readonly PortableVolumeInfo Instance = new();

    public (long Free, long Total, string? FileSystem) Query(string path)
    {
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return (-1, -1, null);
            var d = new DriveInfo(OperatingSystem.IsWindows() ? root : path);
            return (d.AvailableFreeSpace, d.TotalSize, d.DriveFormat);
        }
        catch (Exception) { return (-1, -1, null); }
    }
}

/// <summary>A folder destination: a plugged-in drive, a mapped drive or a \\host\share Windows has connected.</summary>
public sealed class FolderTarget(string root, IVolumeInfo? volume = null) : IMoveTarget, IMoveTargetSource
{
    private const int ErrorHandleDiskFull = 0x27, ErrorDiskFull = 0x70, Enospc = 28;
    // ERROR_NOT_READY, ERROR_BAD_NETPATH, ERROR_DEV_NOT_EXIST, ERROR_UNEXP_NET_ERR, ERROR_NETNAME_DELETED, ERROR_SEM_TIMEOUT, ERROR_NETWORK_UNREACHABLE…
    private static readonly int[] GoneCodes = [0x15, 0x35, 0x37, 0x3B, 0x40, 0x79, 0x4CF, 0x4D4, 0x43, 0x33];
    private readonly IVolumeInfo _volume = volume ?? PortableVolumeInfo.Instance;
    private string? _fs;
    private bool _fsRead;

    public string Root { get; } = root;
    public string? FileSystem
    {
        get
        {
            if (!_fsRead) { _fs = _volume.Query(Root).FileSystem; _fsRead = true; }
            return _fs;
        }
    }
    public bool CanRewriteInPlace => true;
    public bool IsPlain => false;

    public Task<IMoveTarget> OpenAsync(CancellationToken ct)
    {
        if (!Directory.Exists(Root)) throw new DriveGoneException();
        return Task.FromResult<IMoveTarget>(new FolderTarget(Root, _volume));
    }

    /// <summary>
    /// Where <paramref name="path"/> is on this PC. Throws <see cref="LinkOnDriveException"/> when any part of it below
    /// <see cref="Root"/> is a link (SPEC.md "On the drive", Links); the top folder itself may be one. A cloud-files
    /// reparse point (a OneDrive folder or file) is not a link and passes.
    /// </summary>
    public string Full(string path)
    {
        string at = Root;
        foreach (var part in path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
        {
            at = Path.Combine(at, part);
            if (!_realFolders.ContainsKey(at) && !ThereAndNotALink(at)) break;
        }
        return Path.Combine(Root, path.Replace('/', Path.DirectorySeparatorChar));
    }

    /// <summary>
    /// True when the drive's <paramref name="path"/> is, on this PC, the original file's own path: then there is no
    /// copy, and the original must stay. Asked just before every removal, whatever the earlier checks said.
    /// </summary>
    public static bool IsOriginal(IMoveTarget target, string path, string source)
    {
        string? copy = target switch { ILinkTarget linked => linked.LocalPath(path), FolderTarget folder => folder.Full(path), _ => null };
        return copy is not null && PathUtil.Same(Path.GetFullPath(copy), Path.GetFullPath(source));
    }

    // Folders already seen to be real folders, so a share is not asked again for every file below them.
    private readonly ConcurrentDictionary<string, bool> _realFolders = new(PathUtil.Comparer);

    /// <summary>True: there, and not a link (a folder is remembered). False: not there yet. A link throws.</summary>
    private bool ThereAndNotALink(string at)
    {
        FileAttributes a;
        try { a = File.GetAttributes(at); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
        bool folder = (a & FileAttributes.Directory) != 0;
        if ((a & FileAttributes.ReparsePoint) != 0)
        {
            FileSystemInfo info = folder ? new DirectoryInfo(at) : new FileInfo(at);
            string? target;
            try { target = info.LinkTarget; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { target = at; }   // unreadable: treated as a link
            if (target is not null) throw new LinkOnDriveException();
        }
        if (folder) _realFolders.TryAdd(at, true);
        return true;
    }

    public Task EnsureFolderAsync(string path, CancellationToken ct) => Run(() => { Directory.CreateDirectory(Full(path)); return true; });

    public Task<long> SizeAsync(string path, CancellationToken ct) => Run(() =>
    {
        var fi = new FileInfo(Full(path));
        if (fi.Exists) return fi.Length;
        if (!Directory.Exists(Root)) throw new DriveGoneException();
        return -1L;
    });

    public Task<TargetWriter> OpenWriteAsync(string path, long offset, CancellationToken ct) => Run<TargetWriter>(() =>
    {
        var fs = new FileStream(Full(path), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 1, FileOptions.None);
        try
        {
            if (offset > fs.Length) throw new IOException("The unfinished copy on the drive is shorter than expected.");
            fs.Seek(offset, SeekOrigin.Begin);
            return new Writer(fs);
        }
        catch { fs.Dispose(); throw; }
    });

    public Task<Stream> OpenReadAsync(string path, long offset, CancellationToken ct) => Run<Stream>(() =>
    {
        var fs = new FileStream(Full(path), FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
        fs.Seek(offset, SeekOrigin.Begin);
        return fs;
    });

    public Task<bool> RenameAsync(string from, string to, CancellationToken ct) => Run(() =>
    {
        string dest = Full(to);
        if (File.Exists(dest) || Directory.Exists(dest)) return false;
        try { File.Move(Full(from), dest, overwrite: false); return true; }
        catch (IOException) when (File.Exists(dest)) { return false; }
    });

    public Task DeleteAsync(string path, CancellationToken ct) => Run(() =>
    {
        string full = Full(path);
        if (File.Exists(full))
        {
            var a = File.GetAttributes(full);
            if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(full, a & ~FileAttributes.ReadOnly);
            File.Delete(full);
        }
        return true;
    });

    public Task<bool> SetModifiedAsync(string path, DateTime utc, CancellationToken ct)
    {
        try { File.SetLastWriteTimeUtc(Full(path), utc); return Task.FromResult(true); }
        catch (Exception) { return Task.FromResult(false); }
    }

    public Task<long> FreeBytesAsync(CancellationToken ct) => Task.FromResult(_volume.Query(Root).Free);

    public Task<IReadOnlyList<string>> ListFoldersAsync(string path, CancellationToken ct) => Run<IReadOnlyList<string>>(() =>
    {
        string full = Full(path);
        if (!Directory.Exists(full)) return [];
        // A link that looks like a folder is not listed: nothing below the drive's top folder is ever read through one.
        return Directory.EnumerateDirectories(full).Where(d => !IsLink(d)).Select(d => Path.GetFileName(d)!).Order(StringComparer.Ordinal).ToList();
    });

    private static bool IsLink(string folder)
    {
        try { return new DirectoryInfo(folder).LinkTarget is not null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }     // unreadable: treated as a link
    }

    public Task<bool> IsReachableAsync(CancellationToken ct)
    {
        try { return Task.FromResult(Directory.Exists(Root)); }
        catch (Exception) { return Task.FromResult(false); }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>Turns the OS's "disk full" and "network name gone" into the engine's two exceptions.</summary>
    internal static Exception Translate(IOException ex)
    {
        if (ex is DriveFullException or DriveGoneException) return ex;
        int code = ex.HResult & 0xFFFF;
        bool win32 = (ex.HResult & unchecked((int)0xFFFF0000)) == unchecked((int)0x80070000);
        if ((win32 && code is ErrorDiskFull or ErrorHandleDiskFull) || (!OperatingSystem.IsWindows() && ex.HResult == Enospc))
            return new DriveFullException(MoveWords.ReasonFull, ex);
        if (win32 && Array.IndexOf(GoneCodes, code) >= 0) return new DriveGoneException(MoveWords.ReasonGone, ex);
        return ex;
    }

    private static Task<T> Run<T>(Func<T> work)
    {
        try { return Task.FromResult(work()); }
        catch (IOException ex) { return Task.FromException<T>(Translate(ex)); }
        catch (Exception ex) { return Task.FromException<T>(ex); }
    }

    private sealed class Writer(FileStream fs) : TargetWriter
    {
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
        {
            try { await fs.WriteAsync(data, ct).ConfigureAwait(false); }
            catch (IOException ex) { throw Translate(ex); }
        }

        public override ValueTask CommitAsync(CancellationToken ct)
        {
            try { fs.Flush(flushToDisk: true); return ValueTask.CompletedTask; }
            catch (IOException ex) { return ValueTask.FromException(Translate(ex)); }
        }

        public override ValueTask CompleteAsync(long length, CancellationToken ct)
        {
            try
            {
                if (fs.Length > length) fs.SetLength(length);
                fs.Flush(flushToDisk: true);
                return ValueTask.CompletedTask;
            }
            catch (IOException ex) { return ValueTask.FromException(Translate(ex)); }
        }

        public override ValueTask DisposeAsync() => fs.DisposeAsync();
    }
}
