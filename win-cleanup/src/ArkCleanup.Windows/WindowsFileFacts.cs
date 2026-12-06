using System.Collections.Concurrent;
using ArkCleanup.Platform;

namespace ArkCleanup.Windows;

/// <summary>
/// Precise file facts on NTFS/ReFS: the bytes a file really occupies (compressed, sparse, tiny files living
/// in the MFT), what kind of reparse point an entry is, and hard-link identity. Lengths are rounded to the
/// volume's cluster size; only compressed or sparse files cost an extra call.
/// </summary>
public sealed class WindowsFileFacts : IFileFacts
{
    private const int Compressed = 0x800, Sparse = 0x200, RecallOnDataAccess = 0x00400000, RecallOnOpen = 0x00040000, Offline = 0x1000, Pinned = 0x00080000;
    private readonly ConcurrentDictionary<char, long> _cluster = new();

    public long AllocatedSize(string path, long length, FileAttributes attributes)
    {
        if (length <= 0) return 0;
        int a = (int)attributes;
        if ((a & (Compressed | Sparse)) != 0 || ((a & (int)FileAttributes.ReparsePoint) != 0))
        {
            uint low = Native.GetCompressedFileSize(path, out uint high);
            if (low != Native.InvalidFileSize || System.Runtime.InteropServices.Marshal.GetLastPInvokeError() == 0)
                return ((long)high << 32) | low;
        }
        long cluster = ClusterSize(path);
        return (length + cluster - 1) / cluster * cluster;
    }

    private long ClusterSize(string path)
    {
        char drive = path.Length > 1 && path[1] == ':' ? char.ToUpperInvariant(path[0]) : '?';
        return _cluster.GetOrAdd(drive, d =>
        {
            if (d == '?') return 4096;
            return Native.GetDiskFreeSpace($"{d}:\\", out uint spc, out uint bps, out _, out _) && spc > 0 && bps > 0 ? (long)spc * bps : 4096;
        });
    }

    public LinkKind GetLinkKind(string path, FileAttributes attributes)
    {
        if ((attributes & FileAttributes.ReparsePoint) == 0) return LinkKind.None;
        nint h = Native.FindFirstFileEx(path.TrimEnd('\\'), 1 /* FindExInfoBasic */, out var data, 0, 0, 0);
        if (h == -1 || h == 0) return LinkKind.Unknown;
        Native.FindClose(h);
        return Classify(data.Reserved0);
    }

    /// <summary>Reparse tag → how the walker treats the entry.</summary>
    internal static LinkKind Classify(uint tag)
    {
        if ((tag & 0xFFFF0FFF) == 0x9000001A) return LinkKind.Cloud;           // IO_REPARSE_TAG_CLOUD and CLOUD_1..F
        return tag switch
        {
            0xA0000003 => LinkKind.Link,                                        // MOUNT_POINT (junctions, mounted volumes)
            0xA000000C => LinkKind.Link,                                        // SYMLINK
            0x8000001B => LinkKind.Link,                                        // APPEXECLINK (app execution aliases)
            0xA000001D or 0x80000023 or 0x80000024 or 0x80000025 or 0x80000026 => LinkKind.Link,   // LX_SYMLINK, AF_UNIX, LX_FIFO/CHR/BLK
            0x80000017 => LinkKind.Storage,                                     // WOF (CompactOS / compact /exe)
            0x80000013 => LinkKind.Storage,                                     // DEDUP
            0x80000014 => LinkKind.Storage,                                     // NFS
            0x80000021 => LinkKind.Cloud,                                       // ONEDRIVE (older)
            0x9000001C => LinkKind.Unknown,                                     // PROJFS (VFS for Git: enumerating would hydrate)
            0x80000018 => LinkKind.Unknown,                                     // WCI (container layers)
            _ => LinkKind.Unknown,
        };
    }

    public bool IsCloudPlaceholder(FileAttributes attributes) => ((int)attributes & (RecallOnDataAccess | RecallOnOpen | Offline)) != 0;

    public bool IsPinned(FileAttributes attributes) => ((int)attributes & Pinned) != 0;

    public string? HardLinkIdentity(string path)
    {
        using var h = Native.CreateFile(path, Native.FileReadAttributes, Native.ShareAll, 0, Native.OpenExisting, Native.FlagBackupSemantics | Native.FlagOpenReparsePoint, 0);
        if (h.IsInvalid || !Native.GetFileInformationByHandle(h, out var info) || info.NumberOfLinks < 2) return null;
        return $"{info.VolumeSerialNumber:X8}:{info.FileIndexHigh:X8}{info.FileIndexLow:X8}";
    }

    // ------------------------------------------------------------------ deleting through a handle (SafeDelete)
    private const uint AttrReadOnly = 0x1, AttrReparsePoint = 0x400, SettableAttributes = 0x3127;   // R, H, S, A, normal, temporary, offline, not indexed

    public string? RealFolder(string path, bool followLink)
    {
        uint flags = Native.FlagBackupSemantics | (followLink ? 0 : Native.FlagOpenReparsePoint);
        using var h = Native.CreateFile(path, Native.FileReadAttributes, Native.ShareAll, 0, Native.OpenExisting, flags, 0);
        if (h.IsInvalid || !TagInfo(h, out uint attrs, out uint tag) || (attrs & Native.AttrDirectory) == 0) return null;
        if ((attrs & AttrReparsePoint) != 0 && Classify(tag) is LinkKind.Link or LinkKind.Unknown) return null;
        return FinalPath(h);
    }

    /// <summary>
    /// Opens the entry once, without following a link at its end, and deletes through that same handle only when the
    /// handle's own final path (every junction on the way resolved by Windows) is inside <paramref name="realRoot"/>.
    /// So no switch made after the check can redirect the delete: the object checked is the object deleted.
    /// </summary>
    public unsafe bool DeleteInside(string path, string realRoot, bool folder)
    {
        const uint flags = Native.FlagBackupSemantics | Native.FlagOpenReparsePoint;
        var h = Native.CreateFile(path, Native.AccessDelete | Native.FileReadAttributes | Native.FileWriteAttributes, Native.ShareAll, 0, Native.OpenExisting, flags, 0);
        if (h.IsInvalid && System.Runtime.InteropServices.Marshal.GetLastPInvokeError() == Native.ErrorAccessDenied)
        {
            h.Dispose();     // allowed to delete it but not to change its attributes: fine unless it is read-only
            h = Native.CreateFile(path, Native.AccessDelete | Native.FileReadAttributes, Native.ShareAll, 0, Native.OpenExisting, flags, 0);
        }
        using (h)
        {
            if (h.IsInvalid) throw Error(System.Runtime.InteropServices.Marshal.GetLastPInvokeError(), path);
            string? final = FinalPath(h);
            if (final is null || !PathUtil.IsUnder(final, realRoot, allowSame: folder)) return false;
            var ex = new Native.FileDispositionInformationEx { Flags = Native.DispositionDelete | Native.DispositionIgnoreReadOnly };
            if (Native.SetFileInformationByHandle(h, Native.FileDispositionInfoExClass, &ex, (uint)sizeof(Native.FileDispositionInformationEx))) return true;
            int err = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
            if (err is not (Native.ErrorInvalidParameter or Native.ErrorNotSupported or Native.ErrorInvalidFunction)) throw Error(err, path);
            // Windows before 1809, or a file system without the Ex form (FAT): clear read-only through the handle, then
            // the plain form.
            if (TagInfo(h, out uint attrs, out _) && (attrs & AttrReadOnly) != 0)
            {
                uint keep = attrs & SettableAttributes & ~AttrReadOnly;
                var basic = new Native.FileBasicInformation { FileAttributes = keep == 0 ? Native.AttrNormal : keep };
                Native.SetFileInformationByHandle(h, Native.FileBasicInfoClass, &basic, (uint)sizeof(Native.FileBasicInformation));
            }
            var plain = new Native.FileDispositionInformation { DeleteFile = 1 };
            if (!Native.SetFileInformationByHandle(h, Native.FileDispositionInfoClass, &plain, (uint)sizeof(Native.FileDispositionInformation)))
                throw Error(System.Runtime.InteropServices.Marshal.GetLastPInvokeError(), path);
            return true;
        }
    }

    private static unsafe bool TagInfo(Microsoft.Win32.SafeHandles.SafeFileHandle h, out uint attributes, out uint tag)
    {
        var info = default(Native.FileAttributeTagInformation);
        bool ok = Native.GetFileInformationByHandleEx(h, Native.FileAttributeTagInfoClass, &info, (uint)sizeof(Native.FileAttributeTagInformation));
        attributes = info.FileAttributes;
        tag = info.ReparseTag;
        return ok;
    }

    /// <summary>The handle's path as Windows resolved it, without the \\?\ prefix; null when Windows will not say.</summary>
    private static unsafe string? FinalPath(Microsoft.Win32.SafeHandles.SafeFileHandle h)
    {
        var buf = new char[1024];
        uint n;
        fixed (char* p = buf) n = Native.GetFinalPathNameByHandle(h, p, (uint)buf.Length, 0);
        if (n >= buf.Length)
        {
            buf = new char[n + 1];
            fixed (char* p = buf) n = Native.GetFinalPathNameByHandle(h, p, (uint)buf.Length, 0);
        }
        if (n == 0 || n >= buf.Length) return null;
        string s = new(buf, 0, (int)n);
        if (s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + s[8..];
        return s.StartsWith(@"\\?\", StringComparison.Ordinal) ? s[4..] : s;
    }

    private static Exception Error(int err, string path) => err switch
    {
        Native.ErrorFileNotFound => new FileNotFoundException(null, path),
        Native.ErrorPathNotFound => new DirectoryNotFoundException(path),
        Native.ErrorAccessDenied => new UnauthorizedAccessException(path),
        _ => new IOException(new System.ComponentModel.Win32Exception(err).Message, unchecked((int)0x80070000) | err),
    };
}
