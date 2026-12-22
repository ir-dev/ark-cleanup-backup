using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

[assembly: SupportedOSPlatform("windows")]

namespace ArkCleanup.Windows;

/// <summary>The Win32 calls ARK Cleanup needs. x64 and ARM64 only (natural struct alignment).</summary>
internal static unsafe partial class Native
{
    // ---------------------------------------------------------------- kernel32: files and volumes
    public const uint InvalidFileSize = 0xFFFFFFFF;
    public const int ErrorInsufficientBuffer = 122;
    public const int AppModelErrorNoPackage = 15700;

    [LibraryImport("kernel32.dll", EntryPoint = "GetCompressedFileSizeW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial uint GetCompressedFileSize(string fileName, out uint fileSizeHigh);

    [StructLayout(LayoutKind.Sequential)]
    public struct FileTime { public uint Low, High; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Win32FindData
    {
        public uint FileAttributes;
        public FileTime CreationTime, LastAccessTime, LastWriteTime;
        public uint FileSizeHigh, FileSizeLow;
        public uint Reserved0;          // the reparse tag when FILE_ATTRIBUTE_REPARSE_POINT is set
        public uint Reserved1;
        public fixed char FileName[260];
        public fixed char AlternateFileName[14];
    }

    [LibraryImport("kernel32.dll", EntryPoint = "FindFirstFileExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial nint FindFirstFileEx(string fileName, int infoLevel, out Win32FindData data, int searchOp, nint filter, int flags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FindClose(nint handle);

    [StructLayout(LayoutKind.Sequential)]
    public struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public FileTime CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial SafeFileHandle CreateFile(string fileName, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation info);

    public const uint FileReadAttributes = 0x80, ShareAll = 0x7, OpenExisting = 3, FlagBackupSemantics = 0x02000000, FlagOpenReparsePoint = 0x00200000;

    // Deleting through a handle (SafeDelete): what is deleted is exactly what was opened and checked.
    public const uint AccessDelete = 0x00010000, FileWriteAttributes = 0x100;
    public const int FileBasicInfoClass = 0, FileDispositionInfoClass = 4, FileAttributeTagInfoClass = 9, FileDispositionInfoExClass = 21;
    public const uint DispositionDelete = 0x1, DispositionIgnoreReadOnly = 0x10;
    public const int ErrorFileNotFound = 2, ErrorPathNotFound = 3, ErrorAccessDenied = 5, ErrorInvalidFunction = 1, ErrorInvalidParameter = 87, ErrorNotSupported = 50;

    [StructLayout(LayoutKind.Sequential)]
    public struct FileAttributeTagInformation { public uint FileAttributes, ReparseTag; }

    [StructLayout(LayoutKind.Sequential)]
    public struct FileDispositionInformationEx { public uint Flags; }

    [StructLayout(LayoutKind.Sequential)]
    public struct FileDispositionInformation { public byte DeleteFile; }

    [StructLayout(LayoutKind.Sequential)]
    public struct FileBasicInformation { public long CreationTime, LastAccessTime, LastWriteTime, ChangeTime; public uint FileAttributes; }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, void* info, uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, void* info, uint size);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    public static partial uint GetFinalPathNameByHandle(SafeFileHandle file, char* path, uint length, uint flags);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileAttributesW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial uint GetFileAttributes(string fileName);

    [LibraryImport("kernel32.dll", EntryPoint = "SetFileAttributesW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetFileAttributes(string fileName, uint attributes);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateHardLinkW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CreateHardLink(string newFileName, string existingFileName, nint security);

    public const uint AttrOffline = 0x1000, AttrPinned = 0x00080000, AttrUnpinned = 0x00100000, AttrRecallOnOpen = 0x00040000,
        AttrRecallOnDataAccess = 0x00400000, AttrNormal = 0x80, AttrDirectory = 0x10, AttrInvalid = 0xFFFFFFFF;

    // ---------------------------------------------------------------- ole32: the network's cost (metered or not)
    public const uint ClsCtxAll = 0x17, CoInitMultiThreaded = 0;

    [LibraryImport("ole32.dll")]
    public static partial int CoInitializeEx(nint reserved, uint coInit);

    [LibraryImport("ole32.dll")]
    public static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    public static partial int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetVolumeNameForVolumeMountPoint(string mountPoint, char* volumeName, uint length);

    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetDiskFreeSpace(string root, out uint sectorsPerCluster, out uint bytesPerSector, out uint freeClusters, out uint totalClusters);

    [LibraryImport("kernel32.dll", EntryPoint = "GetDriveTypeW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint GetDriveType(string root);

    [StructLayout(LayoutKind.Sequential)]
    public struct SystemPowerStatus { public byte AcLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public uint BatteryLifeTime, BatteryFullLifeTime; }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetSystemPowerStatus(out SystemPowerStatus status);

    // ---------------------------------------------------------------- kernel32: who is at the other end of the elevation pipe
    public const uint ProcessQueryLimitedInformation = 0x1000;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetNamedPipeServerProcessId(nint pipe, out uint processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool QueryFullProcessImageName(nint process, uint flags, char* name, ref uint length);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CloseHandle(nint handle);

    // ---------------------------------------------------------------- kernel32: package identity
    [LibraryImport("kernel32.dll")]
    public static partial int GetCurrentPackageFullName(ref uint length, char* name);

    [LibraryImport("kernel32.dll")]
    public static partial int GetCurrentPackageFamilyName(ref uint length, char* name);

    [LibraryImport("kernel32.dll")]
    public static partial int GetCurrentPackagePath(ref uint length, char* path);

    // ---------------------------------------------------------------- shell32: known folders and the Recycle Bin
    [LibraryImport("shell32.dll")]
    public static partial int SHGetKnownFolderPath(in Guid folderId, uint flags, nint token, out nint path);

    [LibraryImport("ole32.dll")]
    public static partial void CoTaskMemFree(nint ptr);

    [StructLayout(LayoutKind.Sequential)]
    public struct ShFileOpStruct
    {
        public nint Hwnd;
        public uint Func;
        public nint From;               // double-NUL-terminated list
        public nint To;
        public ushort Flags;
        public int AnyOperationsAborted;
        public nint NameMappings;
        public nint ProgressTitle;
    }

    public const uint FoDelete = 3;
    public const ushort FofSilent = 0x4, FofNoConfirmation = 0x10, FofAllowUndo = 0x40, FofNoErrorUi = 0x400, FofWantNukeWarning = 0x4000;

    [LibraryImport("shell32.dll", EntryPoint = "SHFileOperationW")]
    public static partial int SHFileOperation(ref ShFileOpStruct op);

    [StructLayout(LayoutKind.Sequential)]
    public struct ShQueryRbInfo { public uint Size; public long Bytes; public long Items; }

    [LibraryImport("shell32.dll", EntryPoint = "SHQueryRecycleBinW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int SHQueryRecycleBin(string? root, ref ShQueryRbInfo info);

    public const uint SherbNoConfirmation = 1, SherbNoProgressUi = 2, SherbNoSound = 4;

    [LibraryImport("shell32.dll", EntryPoint = "SHEmptyRecycleBinW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int SHEmptyRecycleBin(nint hwnd, string? root, uint flags);

    // ---------------------------------------------------------------- advapi32: event log
    [LibraryImport("advapi32.dll", EntryPoint = "RegisterEventSourceW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial nint RegisterEventSource(string? server, string source);

    [LibraryImport("advapi32.dll", EntryPoint = "ReportEventW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ReportEvent(nint log, ushort type, ushort category, uint eventId, nint userSid, ushort numStrings, uint dataSize, nint* strings, nint rawData);

    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeregisterEventSource(nint log);

    // ---------------------------------------------------------------- rstrtmgr: who holds a file
    [StructLayout(LayoutKind.Sequential)]
    public struct RmUniqueProcess { public uint ProcessId; public FileTime ProcessStartTime; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RmProcessInfo
    {
        public RmUniqueProcess Process;
        public fixed char AppName[256];
        public fixed char ServiceShortName[64];
        public int ApplicationType;
        public uint AppStatus;
        public uint TsSessionId;
        public int Restartable;
    }

    [LibraryImport("rstrtmgr.dll")]
    public static partial int RmStartSession(out uint session, uint flags, char* sessionKey);

    [LibraryImport("rstrtmgr.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int RmRegisterResources(uint session, uint nFiles, nint* files, uint nApps, nint apps, uint nServices, nint services);

    [LibraryImport("rstrtmgr.dll")]
    public static partial int RmGetList(uint session, out uint needed, ref uint count, RmProcessInfo* info, out uint rebootReasons);

    [LibraryImport("rstrtmgr.dll")]
    public static partial int RmEndSession(uint session);

    // ---------------------------------------------------------------- helpers
    public static string? KnownFolder(Guid id)
    {
        if (SHGetKnownFolderPath(id, 0, 0, out nint p) != 0 || p == 0) return null;
        try { return Marshal.PtrToStringUni(p); }
        finally { CoTaskMemFree(p); }
    }

    public static string? VolumeGuidPath(string root)
    {
        char* buf = stackalloc char[64];
        if (!GetVolumeNameForVolumeMountPoint(root.EndsWith('\\') ? root : root + "\\", buf, 64)) return null;
        return new string(buf);
    }

    public static long ToLong(FileTime ft) => ((long)ft.High << 32) | ft.Low;
}
