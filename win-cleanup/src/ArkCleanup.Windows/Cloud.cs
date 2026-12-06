using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Security.Principal;
using System.Text;
using ArkCleanup.Moving;
using ArkCleanup.Platform;

namespace ArkCleanup.Windows;

/// <summary>
/// Cloud folders on this PC (move-spec/SPEC.md, "A cloud folder on a computer"): found from what the sync apps
/// themselves registered, never typed. ARK Cleanup signs in to none of them, holds no token and opens no connection:
/// it writes files into the folder and the sync app uploads them.
/// <list type="bullet">
/// <item>OneDrive: the OneDrive, OneDriveConsumer and OneDriveCommercial environment variables and the accounts under
/// HKCU\Software\Microsoft\OneDrive\Accounts.</item>
/// <item>Dropbox: its own info.json in %APPDATA%\Dropbox or %LOCALAPPDATA%\Dropbox.</item>
/// <item>Google Drive: the drive it mounts (volume label "Google Drive"), where files go under "My Drive".</item>
/// </list>
/// </summary>
public sealed class WindowsCloudFiles : ICloudFiles
{
    public IReadOnlyList<CloudFolder> Find()
    {
        var list = new List<CloudFolder>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string label, string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                if (!Directory.Exists(full) || !seen.Add(full)) return;
                string shown = label;
                for (int n = 2; list.Any(f => f.Label == shown); n++) shown = $"{label} ({n})";
                list.Add(new CloudFolder(shown, full));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }

        foreach (string root in WindowsFolders.OneDriveRoots()) Add(CloudNames.OneDrive(root), root);
        foreach (string dir in new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData }.Select(Environment.GetFolderPath))
        {
            if (dir.Length == 0) continue;
            try
            {
                string info = Path.Combine(dir, "Dropbox", "info.json");
                if (File.Exists(info))
                    foreach (var f in DropboxInfo.Parse(File.ReadAllText(info))) Add(f.Label, f.Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        foreach (string mine in GoogleDrives()) Add("Google Drive", mine);
        return list;
    }

    /// <summary>Google Drive for desktop mounts a drive of its own; files a person keeps are under "My Drive".</summary>
    private static IEnumerable<string> GoogleDrives()
    {
        DriveInfo[] drives;
        try { drives = DriveInfo.GetDrives(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
        foreach (var d in drives)
        {
            string? mine = null;
            try
            {
                if (d.DriveType is not (DriveType.Fixed or DriveType.Network or DriveType.Unknown) || !d.IsReady) continue;
                if (!string.Equals(d.VolumeLabel, "Google Drive", StringComparison.OrdinalIgnoreCase)) continue;
                string candidate = Path.Combine(d.Name, "My Drive");
                if (Directory.Exists(candidate)) mine = candidate;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            if (mine is not null) yield return mine;
        }
    }

    /// <summary>CreateHardLinkW: works only on the same NTFS volume, which is exactly when the copy should take no extra room.</summary>
    public bool TryHardLink(string existing, string link)
    {
        try { return Native.CreateHardLink(link, existing, 0); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    /// <summary>
    /// "Free up space" for one file: the unpinned attribute asks the sync app (the Windows cloud files filter) to drop
    /// the local content once it is uploaded. A folder that does not know the attribute ignores it.
    /// </summary>
    public void MakeOnlineOnly(string path)
    {
        try
        {
            uint attrs = Native.GetFileAttributes(path);
            if (attrs == Native.AttrInvalid || (attrs & Native.AttrDirectory) != 0) return;
            if ((attrs & Native.AttrUnpinned) != 0 && (attrs & Native.AttrPinned) == 0) return;
            Native.SetFileAttributes(path, (attrs | Native.AttrUnpinned) & ~Native.AttrPinned & ~Native.AttrNormal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    /// <summary>True once Windows reports the content as no longer on this PC; null when the attributes cannot be read.</summary>
    public bool? IsOnlineOnly(string path)
    {
        try
        {
            uint attrs = Native.GetFileAttributes(path);
            if (attrs == Native.AttrInvalid) return null;
            return (attrs & (Native.AttrRecallOnDataAccess | Native.AttrOffline)) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }
}

/// <summary>
/// What Back up by itself reads besides the battery: battery saver (GetSystemPowerStatus), whether there is a network
/// at all, and whether Windows counts the connection as metered (INetworkCostManager). Reading these sends nothing.
/// An answer Windows will not give is "unknown" (null), which auto_may_run treats as no reason to wait.
/// </summary>
public sealed partial class WindowsBackupConditions : IBackupConditions
{
    private static readonly Guid NetworkListManager = new("DCB00C01-570F-4A9B-8D69-199FDBA5723B");
    private const uint CostFixed = 0x2, CostVariable = 0x4, CostOverDataLimit = 0x10000, CostRoaming = 0x40000;

    public bool? BatterySaver() => Native.GetSystemPowerStatus(out var s) ? s.SystemStatusFlag == 1 : null;

    public bool? Online()
    {
        try { return NetworkInterface.GetIsNetworkAvailable(); }
        catch (Exception) { return null; }
    }

    public bool? Metered()
    {
        // COM belongs to the thread that set it up, so the question is asked on a thread of its own.
        bool? answer = null;
        var t = new Thread(() => { try { answer = AskCost(); } catch (Exception) { answer = null; } }) { IsBackground = true, Name = "ARK Cleanup network cost" };
        t.Start();
        return t.Join(TimeSpan.FromSeconds(5)) ? answer : null;
    }

    private static unsafe bool? AskCost()
    {
        int init = Native.CoInitializeEx(0, Native.CoInitMultiThreaded);
        if (init < 0) return null;
        try
        {
            if (Native.CoCreateInstance(NetworkListManager, 0, Native.ClsCtxAll, typeof(INetworkCostManager).GUID, out nint p) < 0 || p == 0) return null;
            try
            {
                var wrappers = new StrategyBasedComWrappers();
                var manager = (INetworkCostManager)wrappers.GetOrCreateObjectForComInstance(p, CreateObjectFlags.None);
                if (manager.GetCost(out uint cost, 0) < 0) return null;
                return (cost & (CostFixed | CostVariable | CostOverDataLimit | CostRoaming)) != 0;
            }
            finally { Marshal.Release(p); }
        }
        finally { Native.CoUninitialize(); }
    }

    /// <summary>INetworkCostManager, first method only (the others are never called).</summary>
    [GeneratedComInterface]
    [Guid("DCB00008-570F-4A9B-8D69-199FDBA5723B")]
    internal partial interface INetworkCostManager
    {
        [PreserveSig]
        int GetCost(out uint cost, nint destinationAddress);
    }
}

/// <summary>
/// The scheduled task that wakes Back up by itself (<see cref="BackupTask"/>), registered with Windows' own
/// schtasks.exe as the signed-in person: no administrator rights, no service, nothing in the registry's Run keys.
/// Only the installed (MSI) and portable editions keep one. An MSIX package cannot register a scheduled task for its
/// own executable in a supported way, so the Store and organisation MSIX editions back up while the app is open.
/// </summary>
public sealed class WindowsBackupSchedule(EditionInfo edition, string? exe) : IBackupSchedule
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    public bool Supported => exe is not null && edition.Kind is EditionKind.Installer or EditionKind.Portable;

    public static string UserSid()
    {
        using var id = WindowsIdentity.GetCurrent();
        return id.User?.Value ?? "";
    }

    public bool Apply(bool on, bool onBattery, bool needsNetwork)
    {
        if (!Supported || exe is null) return false;
        try
        {
            string sid = UserSid();
            if (sid.Length == 0) return false;
            string name = BackupTask.NameFor(sid);
            string tool = ProcessRunner.System32("schtasks.exe");
            if (!on)
            {
                var gone = ProcessRunner.RunAsync(tool, ["/Delete", "/TN", name, "/F"], Limit, CancellationToken.None).GetAwaiter().GetResult();
                // "The system cannot find the file specified": there was no task, which is what was asked for.
                return gone.ExitCode == 0 || !Exists(tool, name);
            }
            return Create(tool, name, BackupTask.Xml(exe, sid, onBattery, needsNetwork))
                // Some PCs do not let a person without administrator rights add a sign-in trigger: the 15-minute one is enough.
                || Create(tool, name, BackupTask.Xml(exe, sid, onBattery, needsNetwork, atSignIn: false));
        }
        catch (Exception) { return false; }
    }

    private static bool Exists(string tool, string name) =>
        ProcessRunner.RunAsync(tool, ["/Query", "/TN", name], Limit, CancellationToken.None).GetAwaiter().GetResult().ExitCode == 0;

    private static bool Create(string tool, string name, string xml)
    {
        string file = Path.Combine(Path.GetTempPath(), "ark-cleanup-task-" + Guid.NewGuid().ToString("N") + ".xml");
        try
        {
            File.WriteAllText(file, xml, Encoding.Unicode);        // the definition says UTF-16, and schtasks expects it
            var made = ProcessRunner.RunAsync(tool, ["/Create", "/TN", name, "/XML", file, "/F"], Limit, CancellationToken.None).GetAwaiter().GetResult();
            return made.ExitCode == 0;
        }
        finally
        {
            try { File.Delete(file); } catch (Exception) { }
        }
    }
}
