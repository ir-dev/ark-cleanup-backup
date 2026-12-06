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
}
