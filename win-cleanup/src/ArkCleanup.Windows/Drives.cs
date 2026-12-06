using System.Runtime.InteropServices;
using System.Text;
using ArkCleanup.Moving;
using ArkCleanup.Policy;

namespace ArkCleanup.Windows;

/// <summary>
/// "Move to a drive" on Windows (NETWORK-STORAGE.md, "Windows"): plugged-in USB drives and disks, drives Windows has
/// already mapped, the router's shares (NetShareEnum), connecting a share with WNetAddConnection2/3 and the system's
/// own credential prompt (so Windows keeps that password), FTP passwords in Credential Manager, keep-awake, the battery,
/// and Windows 11 24H2's SMB refusals turned into plain advice. It never changes a Windows setting.
/// </summary>
public sealed class WindowsDriveService(ArkCleanupPolicy policy, WindowsShell shell) : DriveService(policy, new WindowsCredentialStore())
{
    private const int ErrorAccessDenied = 5, ErrorBadNetPath = 53, ErrorBadNetName = 67, ErrorAlreadyAssigned = 85, ErrorInvalidPassword = 86,
        ErrorCancelled = 1223, ErrorSessionCredentialConflict = 1219, ErrorLogonFailure = 1326, ErrorLogonTypeNotGranted = 1385,
        ErrorNoNetOrBadPath = 1203, ErrorNetworkUnreachable = 1231, ErrorSmbGuestLogonBlocked = 1272, ErrorBadUsername = 2202;
    /// <summary>STATUS_INVALID_SIGNATURE (24H2 requires signing, the router cannot sign) and its HRESULT forms.</summary>
    private static readonly int[] SigningCodes = [unchecked((int)0xC000A000), unchecked((int)0x8009000F), unchecked((int)0x80090006)];
    /// <summary>A guest session meeting required signing (reported as "System error 3227320323").</summary>
    private static readonly int[] GuestCodes = [ErrorSmbGuestLogonBlocked, unchecked((int)0xC05D0003), unchecked((int)0xC05D0002)];

    private readonly WindowsVolumeInfo _volumes = new();

    public override IVolumeInfo Volumes => _volumes;
    public override IPowerStatus Power { get; } = new WindowsPower();
    public override IKeepAwake KeepAwake { get; } = new WindowsKeepAwake();
    public override ICloudFiles Cloud { get; } = new WindowsCloudFiles();
    public override IBackupConditions Conditions { get; } = new WindowsBackupConditions();

    public override bool MotionEnabled
    {
        get
        {
            unsafe
            {
                int on = 1;
                return !Native.SystemParametersInfo(Native.SpiGetClientAreaAnimation, 0, &on, 0) || on != 0;
            }
        }
    }

    public override ILocalRemover Remover(bool recycle) => recycle ? new FileRemover(shell.Recycle) : new FileRemover();

    public override IReadOnlyList<DriveChoice> PluggedIn()
    {
        var list = new List<DriveChoice>();
        string system = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        foreach (var d in SafeDrives())
        {
            try
            {
                if (!d.IsReady || string.Equals(d.Name, system, StringComparison.OrdinalIgnoreCase)) continue;
                bool usb = d.DriveType == DriveType.Removable || (d.DriveType == DriveType.Fixed && IsUsb(d.Name));
                if (!usb) continue;
                string letter = d.Name.TrimEnd('\\');
                string name = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "USB drive" : d.VolumeLabel;
                list.Add(new DriveChoice { Label = $"{name} ({letter})", Kind = DriveKind.Folder, Path = d.Name, PluggedIn = true, Free = d.AvailableFreeSpace });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return list;
    }

    protected override IReadOnlyList<DriveChoice> SystemNetworkDrives()
    {
        var list = new List<DriveChoice>();
        foreach (var d in SafeDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Network || !d.IsReady) continue;
                string letter = d.Name.TrimEnd('\\');
                string? unc = MappedTo(letter);
                var a = unc is null ? null : DriveAddress.Parse(unc);
                string label = a?.Share is not null ? $"{a.Share} on {a.Host} ({letter})" : $"{d.VolumeLabel} ({letter})";
                list.Add(new DriveChoice { Label = label, Kind = DriveKind.Folder, Path = d.Name, Host = a?.Host, Free = d.AvailableFreeSpace });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return list;
    }

    private static DriveInfo[] SafeDrives()
    {
        try { return DriveInfo.GetDrives(); }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    /// <summary>Z: → \\router\usb (WNetGetConnection).</summary>
    internal static unsafe string? MappedTo(string letter)
    {
        int length = 512;
        char* buffer = stackalloc char[length];
        return Native.WNetGetConnection(letter, buffer, ref length) == 0 ? new string(buffer) : null;
    }

    /// <summary>A "fixed" disk that is really on USB (external hard disks report as fixed): IOCTL_STORAGE_QUERY_PROPERTY's bus type.</summary>
    internal static unsafe bool IsUsb(string root)
    {
        string device = @"\\.\" + root.TrimEnd('\\');
        using var h = Native.CreateFile(device, 0, Native.ShareAll, 0, Native.OpenExisting, 0, 0);
        if (h.IsInvalid) return false;
        int* query = stackalloc int[3];                       // STORAGE_PROPERTY_QUERY: StorageDeviceProperty, PropertyStandardQuery
        query[0] = 0; query[1] = 0; query[2] = 0;
        byte* desc = stackalloc byte[1024];
        if (!Native.DeviceIoControl(h, Native.IoctlStorageQueryProperty, query, 12, desc, 1024, out int got, 0) || got < 32) return false;
        int bus = *(int*)(desc + 28);                         // STORAGE_DEVICE_DESCRIPTOR.BusType
        return bus is Native.BusTypeUsb or Native.BusTypeSd or Native.BusTypeMmc;
    }

    protected override Task<IReadOnlyList<string>> ListSharesAsync(string host, CancellationToken ct) => Task.Run(() => ListShares(host), ct);

    internal static unsafe IReadOnlyList<string> ListShares(string host)
    {
        var names = new List<string>();
        int resume = 0;
        int rc = Native.NetShareEnum(@"\\" + host, 1, out nint buffer, -1, out int read, out _, ref resume);
        try
        {
            if (rc != 0 || buffer == 0) return names;
            var items = (Native.ShareInfo1*)buffer;
            for (int i = 0; i < read; i++)
            {
                if ((items[i].Type & ~Native.ShareSpecial) != Native.ShareTypeDisk || (items[i].Type & Native.ShareSpecial) != 0) continue;
                string name = new(items[i].NetName);
                if (!name.EndsWith('$')) names.Add(name);
            }
        }
        finally { if (buffer != 0) Native.NetApiBufferFree(buffer); }
        return names;
    }

    /// <summary>
    /// Windows connects the share. First with what Windows already has (a saved password, or guest where the share and
    /// Windows allow it); "Sign in" opens Windows' own credential prompt, which keeps the password if the person ticks
    /// "Remember my credentials". The guard has already checked the host.
    /// </summary>
    protected override Task<(string? Path, DriveProblem Problem)> ConnectShareAsync(string host, string share, DriveSignIn? signIn, CancellationToken ct) =>
        Task.Run(() =>
        {
            string unc = $@"\\{host}\{share}";
            int rc = Connect(unc, signIn, OwnerWindow);
            return rc is 0 or ErrorAlreadyAssigned or ErrorSessionCredentialConflict ? (unc, DriveProblem.None) : ((string?)null, Explain(rc, signIn));
        }, ct);

    private static unsafe int Connect(string unc, DriveSignIn? signIn, nint owner)
    {
        fixed (char* remote = unc)
        {
            var nr = new Native.NetResource { Type = Native.ResourceTypeDisk, RemoteName = remote };
            if (signIn is null) return Native.WNetAddConnection2(nr, null, null, Native.ConnectTemporary);
            if (signIn.Guest) return Native.WNetAddConnection2(nr, "", "guest", Native.ConnectTemporary);
            return Native.WNetAddConnection3(owner, nr, null, null, Native.ConnectInteractive | Native.ConnectPrompt | Native.ConnectCmdSaveCred | Native.ConnectTemporary);
        }
    }

    /// <summary>What a WNet error means for the person (Windows 11 24H2 included).</summary>
    internal static DriveProblem Explain(int rc, DriveSignIn? signIn)
    {
        if (Array.IndexOf(GuestCodes, rc) >= 0) return DriveProblem.GuestBlocked;
        if (Array.IndexOf(SigningCodes, rc) >= 0) return DriveProblem.Signing;
        return rc switch
        {
            ErrorCancelled => DriveProblem.NeedsSignIn,
            ErrorAccessDenied or ErrorLogonFailure or ErrorInvalidPassword or ErrorBadUsername or ErrorLogonTypeNotGranted =>
                signIn is { Guest: false } ? DriveProblem.WrongPassword : DriveProblem.NeedsSignIn,
            ErrorBadNetPath or ErrorBadNetName or ErrorNoNetOrBadPath or ErrorNetworkUnreachable => DriveProblem.NotFound,
            _ => DriveProblem.NotFound,
        };
    }
}

/// <summary>GetDiskFreeSpaceEx and GetVolumeInformation: right for drive letters and for \\host\share alike.</summary>
public sealed class WindowsVolumeInfo : IVolumeInfo
{
    public unsafe (long Free, long Total, string? FileSystem) Query(string path)
    {
        long free = -1, total = -1;
        string? fs = null;
        string dir = path.EndsWith('\\') ? path : path + "\\";
        if (Native.GetDiskFreeSpaceEx(dir, out ulong toCaller, out ulong all, out _)) { free = (long)toCaller; total = (long)all; }
        string root = Path.GetPathRoot(dir) ?? dir;
        if (!root.EndsWith('\\')) root += "\\";
        char* name = stackalloc char[64];
        if (Native.GetVolumeInformation(root, null, 0, out _, out _, out _, name, 64)) fs = new string(name);
        return (free, total, fs);
    }
}

/// <summary>The battery (GetSystemPowerStatus); nothing on a desktop PC.</summary>
public sealed class WindowsPower : IPowerStatus
{
    public (int? Percent, bool? Charging) Read()
    {
        if (!Native.GetSystemPowerStatus(out var s) || (s.BatteryFlag & 128) != 0 || s.BatteryLifePercent == 255) return (null, null);
        return (s.BatteryLifePercent, s.AcLineStatus == 1 ? true : s.AcLineStatus == 0 ? false : null);
    }
}

/// <summary>
/// Keeps the PC awake while a move runs: SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED) on a thread of its
/// own (the state belongs to the thread that set it, and async code hops threads). The screen may still turn off.
/// </summary>
public sealed class WindowsKeepAwake : IKeepAwake
{
    public IDisposable Begin() => new Holder();

    private sealed class Holder : IDisposable
    {
        private readonly ManualResetEventSlim _done = new();
        private readonly Thread _thread;

        public Holder()
        {
            _thread = new Thread(() =>
            {
                Native.SetThreadExecutionState(Native.EsContinuous | Native.EsSystemRequired);
                _done.Wait();
                Native.SetThreadExecutionState(Native.EsContinuous);
            }) { IsBackground = true, Name = "ARK Cleanup keep-awake" };
            _thread.Start();
        }

        public void Dispose()
        {
            _done.Set();
            _thread.Join(TimeSpan.FromSeconds(2));
            _done.Dispose();
        }
    }
}

/// <summary>FTP passwords in Credential Manager (generic credentials, this user, this PC). Sent only to that drive.</summary>
public sealed class WindowsCredentialStore : ICredentialStore
{
    public unsafe void Save(string driveKey, string user, string password)
    {
        byte[] blob = Encoding.Unicode.GetBytes(password);
        fixed (char* target = driveKey)
        fixed (char* name = user)
        fixed (byte* secret = blob)
        {
            var c = new Native.Credential
            {
                Type = Native.CredTypeGeneric, TargetName = target, UserName = name, CredentialBlob = secret,
                CredentialBlobSize = (uint)blob.Length, Persist = Native.CredPersistLocalMachine,
            };
            if (!Native.CredWrite(c, 0)) throw new IOException("Credential Manager did not keep the password (" + Marshal.GetLastPInvokeError() + ").");
        }
        Array.Clear(blob);
    }

    public unsafe (string User, string Password)? Read(string driveKey)
    {
        if (!Native.CredRead(driveKey, Native.CredTypeGeneric, 0, out var c)) return null;
        try
        {
            string user = c->UserName == null ? "" : new string(c->UserName);
            string password = c->CredentialBlobSize == 0 ? "" : new string((char*)c->CredentialBlob, 0, (int)(c->CredentialBlobSize / 2));
            return (user, password);
        }
        finally { Native.CredFree(c); }
    }

    public void Delete(string driveKey) => Native.CredDelete(driveKey, Native.CredTypeGeneric, 0);
}
