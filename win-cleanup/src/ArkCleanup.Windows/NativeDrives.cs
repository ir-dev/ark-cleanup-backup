using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ArkCleanup.Windows;

/// <summary>The Win32 calls "Move to a drive" needs: shares, connecting them, Credential Manager, power and volumes.</summary>
internal static unsafe partial class Native
{
    // ---------------------------------------------------------------- mpr: connecting a share (Windows keeps the password)
    public const int ResourceTypeDisk = 1;
    public const int ConnectTemporary = 0x4, ConnectInteractive = 0x8, ConnectPrompt = 0x10, ConnectCmdSaveCred = 0x1000;

    [StructLayout(LayoutKind.Sequential)]
    public struct NetResource
    {
        public int Scope, Type, DisplayType, Usage;
        public char* LocalName, RemoteName, Comment, Provider;
    }

    [LibraryImport("mpr.dll", EntryPoint = "WNetAddConnection2W", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int WNetAddConnection2(in NetResource resource, string? password, string? user, int flags);

    [LibraryImport("mpr.dll", EntryPoint = "WNetAddConnection3W", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int WNetAddConnection3(nint owner, in NetResource resource, string? password, string? user, int flags);

    [LibraryImport("mpr.dll", EntryPoint = "WNetGetConnectionW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int WNetGetConnection(string localName, char* remoteName, ref int length);

    // ---------------------------------------------------------------- netapi32: the shares a router offers
    public const uint ShareTypeDisk = 0, ShareSpecial = 0x80000000;

    [StructLayout(LayoutKind.Sequential)]
    public struct ShareInfo1 { public char* NetName; public uint Type; public char* Remark; }

    [LibraryImport("netapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int NetShareEnum(string serverName, int level, out nint buffer, int preferredMax, out int entriesRead, out int totalEntries, ref int resume);

    [LibraryImport("netapi32.dll")]
    public static partial int NetApiBufferFree(nint buffer);

    // ---------------------------------------------------------------- advapi32: Credential Manager (FTP passwords)
    public const int CredTypeGeneric = 1, CredPersistLocalMachine = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct Credential
    {
        public uint Flags, Type;
        public char* TargetName, Comment;
        public FileTime LastWritten;
        public uint CredentialBlobSize;
        public byte* CredentialBlob;
        public uint Persist, AttributeCount;
        public nint Attributes;
        public char* TargetAlias, UserName;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CredWrite(in Credential credential, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CredReadW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CredRead(string target, int type, int flags, out Credential* credential);

    [LibraryImport("advapi32.dll", EntryPoint = "CredDeleteW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CredDelete(string target, int type, int flags);

    [LibraryImport("advapi32.dll")]
    public static partial void CredFree(void* buffer);

    // ---------------------------------------------------------------- kernel32: staying awake, volumes, USB disks
    public const uint EsContinuous = 0x80000000, EsSystemRequired = 0x1;

    [LibraryImport("kernel32.dll")]
    public static partial uint SetThreadExecutionState(uint flags);

    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetDiskFreeSpaceEx(string directory, out ulong freeToCaller, out ulong total, out ulong totalFree);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeInformationW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetVolumeInformation(string root, char* volumeName, int volumeNameSize, out uint serial, out uint maxComponent, out uint flags, char* fileSystem, int fileSystemSize);

    public const uint IoctlStorageQueryProperty = 0x2D1400;
    public const int BusTypeUsb = 7, BusTypeSd = 0xC, BusTypeMmc = 0xD;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeviceIoControl(SafeFileHandle device, uint code, void* input, int inputSize, void* output, int outputSize, out int returned, nint overlapped);

    // ---------------------------------------------------------------- user32: Windows' "Animation effects" setting
    public const uint SpiGetClientAreaAnimation = 0x1042;

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SystemParametersInfo(uint action, uint param, void* value, uint winIni);
}
