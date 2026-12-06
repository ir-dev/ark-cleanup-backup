namespace ArkCleanup.Platform;

/// <summary>What kind of reparse point (if any) sits at a path. Decides whether the walker goes in.</summary>
public enum LinkKind
{
    /// <summary>A plain file or folder.</summary>
    None,
    /// <summary>Symbolic link, junction, mount point, app execution alias, WSL link: never followed, never measured through.</summary>
    Link,
    /// <summary>A cloud-files reparse point (OneDrive, iCloud…): a real folder or file, walked but flagged.</summary>
    Cloud,
    /// <summary>A transparent storage reparse point (WOF compression, deduplication): treated as a plain entry.</summary>
    Storage,
    /// <summary>A reparse point ARK Cleanup does not know: treated like a link, i.e. left alone.</summary>
    Unknown,
}

/// <summary>Per-file facts the portable .NET API does not give. Windows answers precisely; elsewhere approximations.</summary>
public interface IFileFacts
{
    /// <summary>Bytes the file really occupies on disk (compressed and sparse files are smaller than their length).</summary>
    long AllocatedSize(string path, long length, FileAttributes attributes);

    /// <summary>What kind of reparse point the entry is; only called for entries with the ReparsePoint attribute.</summary>
    LinkKind GetLinkKind(string path, FileAttributes attributes);

    /// <summary>True for a cloud placeholder whose content is not on this PC (reading it would download it).</summary>
    bool IsCloudPlaceholder(FileAttributes attributes);

    /// <summary>True when the file is pinned with "Always keep on this device".</summary>
    bool IsPinned(FileAttributes attributes);

    /// <summary>A volume-unique identity (volume serial + file id) when the file has more than one hard link, else null.</summary>
    string? HardLinkIdentity(string path);
}

/// <summary>Which processes are running, to say "close Chrome first".</summary>
public interface IProcessProbe
{
    bool IsRunning(string processName);
}

/// <summary>The shell operations removal and the screen need.</summary>
public interface IShell
{
    /// <summary>True when Windows would keep this path in the Recycle Bin (drive has one, path not too long, item fits).</summary>
    RecycleCheck CanRecycle(string path, long bytes);
    /// <summary>Moves one path to the Recycle Bin, silently. Throws on failure.</summary>
    void Recycle(string path);
    /// <summary>Empties the current user's Recycle Bin on every drive.</summary>
    void EmptyRecycleBin();
    /// <summary>Shows the item selected in File Explorer.</summary>
    void Reveal(string path);
    /// <summary>Opens a URI (ms-settings:, https:, steam:, …) or a file with its default app.</summary>
    void Open(string uri);
    /// <summary>Starts an uninstaller command line exactly as the app registered it.</summary>
    void RunCommandLine(string commandLine);
    /// <summary>OneDrive: mark a file to be kept online only (the cloud filter frees its local copy).</summary>
    void MakeOnlineOnly(string path);
    /// <summary>Free bytes on the volume holding <paramref name="path"/>.</summary>
    long FreeBytes(string path);
}

public readonly record struct RecycleCheck(bool Ok, string? Reason)
{
    public static readonly RecycleCheck Yes = new(true, null);
    public static RecycleCheck No(string reason) => new(false, reason);
}

/// <summary>A portable, approximate implementation used off Windows and in tests.</summary>
public sealed class PortableFileFacts : IFileFacts
{
    private const int RecallOnDataAccess = 0x00400000, RecallOnOpen = 0x00040000, Offline = 0x00001000, Pinned = 0x00080000;

    public long AllocatedSize(string path, long length, FileAttributes attributes) =>
        length <= 0 ? 0 : (length + 4095) / 4096 * 4096;

    public LinkKind GetLinkKind(string path, FileAttributes attributes)
    {
        if ((attributes & FileAttributes.ReparsePoint) == 0) return LinkKind.None;
        try
        {
            FileSystemInfo info = (attributes & FileAttributes.Directory) != 0 ? new DirectoryInfo(path) : new FileInfo(path);
            return info.LinkTarget is not null ? LinkKind.Link : LinkKind.Unknown;
        }
        catch (Exception) { return LinkKind.Unknown; }
    }

    public bool IsCloudPlaceholder(FileAttributes attributes)
    {
        int a = (int)attributes;
        return (a & (RecallOnDataAccess | RecallOnOpen | Offline)) != 0;
    }

    public bool IsPinned(FileAttributes attributes) => ((int)attributes & Pinned) != 0;

    public string? HardLinkIdentity(string path) => null;
}

public sealed class SystemProcessProbe : IProcessProbe
{
    private readonly HashSet<string> _names;

    public SystemProcessProbe()
    {
        _names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var p in System.Diagnostics.Process.GetProcesses())
            {
                try { _names.Add(p.ProcessName); } catch (InvalidOperationException) { }
                finally { p.Dispose(); }
            }
        }
        catch (Exception) { /* a locked-down machine may refuse the list: then nothing is "running" */ }
    }

    public bool IsRunning(string processName) => _names.Contains(processName);
}

public sealed class NoProcesses : IProcessProbe
{
    public static readonly NoProcesses Instance = new();
    public bool IsRunning(string processName) => false;
}
