using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using ArkCleanup.Inspection;
using ArkCleanup.Platform;

namespace ArkCleanup.Windows;

/// <summary>Recycle Bin, Explorer, URIs and OneDrive, the Windows way.</summary>
public sealed class WindowsShell : IShell
{
    private const uint DriveFixed = 3;

    /// <summary>System tools a finding may open with "run:". Nothing else is ever started this way.</summary>
    private static readonly HashSet<string> RunAllowed = new(StringComparer.OrdinalIgnoreCase)
    {
        "cleanmgr.exe", "SystemPropertiesProtection.exe", "SystemPropertiesAdvanced.exe", "control.exe", "taskmgr.exe", "dfrgui.exe",
    };

    private static readonly HashSet<string> SchemesAllowed = new(StringComparer.OrdinalIgnoreCase)
    {
        "ms-settings", "https", "http", "steam", "com.epicgames.launcher", "ms-windows-store", "mailto",
    };

    public RecycleCheck CanRecycle(string path, long bytes)
    {
        string full = Path.GetFullPath(path);
        if (full.Length >= 260) return RecycleCheck.No("The path is too long for the Recycle Bin");
        string? root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return RecycleCheck.No("Network folders have no Recycle Bin");
        if (Native.GetDriveType(root) != DriveFixed) return RecycleCheck.No("This drive has no Recycle Bin");
        var (capacity, nuke) = BinSettings(root);
        if (nuke) return RecycleCheck.No("The Recycle Bin is turned off for this drive");
        if (capacity > 0 && bytes > capacity * 95 / 100) return RecycleCheck.No("Too big for the Recycle Bin (Windows would delete it for good)");
        return RecycleCheck.Yes;
    }

    /// <summary>The bin's size limit for a drive (bytes) and whether "Don't move files to the Recycle Bin" is on.</summary>
    private static (long Capacity, bool Nuke) BinSettings(string root)
    {
        long total = 0;
        try { total = new DriveInfo(root).TotalSize; } catch (Exception) { }
        long fallback = total / 20;                             // Windows' default is about 5% of the drive
        string? vol = Native.VolumeGuidPath(root);
        int open = vol?.IndexOf('{', StringComparison.Ordinal) ?? -1;
        if (vol is null || open < 0) return (fallback, false);
        string guid = vol[open..(vol.IndexOf('}', open) + 1)];
        using var key = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\{guid}");
        if (key is null) return (fallback, false);
        long mb = key.GetValue("MaxCapacity") is int m ? m : 0;
        bool nuke = key.GetValue("NukeOnDelete") is int n && n != 0;
        return (mb > 0 ? mb << 20 : fallback, nuke);
    }

    /// <summary>
    /// Shell file operations belong on an STA thread with no other work: if Windows decides it must show its own
    /// "delete permanently?" prompt, a thread-pool (MTA) thread could hang. Removal runs on a worker thread, so hop.
    /// </summary>
    private static void OnSta(Action action)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA) { action(); return; }
        Exception? error = null;
        var t = new Thread(() => { try { action(); } catch (Exception ex) { error = ex; } }) { IsBackground = true, Name = "ARK Cleanup shell" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    public void Recycle(string path) => OnSta(() => RecycleNow(path));

    private static void RecycleNow(string path)
    {
        string list = Path.GetFullPath(path) + "\0\0";
        nint from = Marshal.StringToHGlobalUni(list);
        try
        {
            var op = new Native.ShFileOpStruct
            {
                Func = Native.FoDelete,
                From = from,
                // FOF_WANTNUKEWARNING: if Windows would delete instead of recycle after all, it asks rather than silently deleting.
                Flags = (ushort)(Native.FofAllowUndo | Native.FofNoConfirmation | Native.FofSilent | Native.FofNoErrorUi | Native.FofWantNukeWarning),
            };
            int rc = Native.SHFileOperation(ref op);
            if (rc != 0) throw new IOException($"Windows could not move it to the Recycle Bin (code 0x{rc:X}).");
            if (op.AnyOperationsAborted != 0) throw new OperationCanceledException("Cancelled.");
        }
        finally { Marshal.FreeHGlobal(from); }
    }

    public void EmptyRecycleBin() => OnSta(() =>
    {
        int hr = Native.SHEmptyRecycleBin(0, null, Native.SherbNoConfirmation | Native.SherbNoProgressUi | Native.SherbNoSound);
        if (hr != 0 && hr != unchecked((int)0x8000FFFF)) throw new IOException($"Windows could not empty the Recycle Bin (0x{hr:X}).");
    });

    /// <summary>The current user's Recycle Bin across all drives: bytes and item count.</summary>
    public static (long Bytes, long Items) QueryRecycleBin()
    {
        var info = new Native.ShQueryRbInfo { Size = (uint)Marshal.SizeOf<Native.ShQueryRbInfo>() };
        return Native.SHQueryRecycleBin(null, ref info) == 0 ? (info.Bytes, info.Items) : (0, 0);
    }

    public void Reveal(string path)
    {
        string target = File.Exists(path) || Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? path;
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"/select,\"{target}\"") { UseShellExecute = false })?.Dispose();
    }

    public void Open(string uri)
    {
        if (uri.StartsWith("run:", StringComparison.Ordinal))
        {
            string cmd = uri[4..].Trim();
            var (file, args) = Parsers.SplitCommand(cmd);
            if (!RunAllowed.Contains(Path.GetFileName(file))) throw new InvalidOperationException($"Not an allowed system tool: {file}");
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, Path.GetFileName(file)), args) { UseShellExecute = true })?.Dispose();
            return;
        }
        int colon = uri.IndexOf(':', StringComparison.Ordinal);
        bool isPath = colon == 1 && Path.IsPathFullyQualified(uri);
        if (!isPath && (colon <= 0 || !SchemesAllowed.Contains(uri[..colon]))) throw new InvalidOperationException($"Not an allowed link: {uri}");
        Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
    }

    public void RunCommandLine(string commandLine)
    {
        var (file, args) = Parsers.SplitCommand(commandLine);
        string name = Path.GetFileName(file);
        if (name.Equals("MsiExec.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("MsiExec", StringComparison.OrdinalIgnoreCase))
            file = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
        else if (!Path.IsPathFullyQualified(file) || !File.Exists(file))
            throw new FileNotFoundException("The app's uninstaller is missing. Use Settings › Apps › Installed apps instead.", file);
        Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true })?.Dispose();
    }

    public void MakeOnlineOnly(string path)
    {
        const uint pinned = 0x00080000, unpinned = 0x00100000, invalid = 0xFFFFFFFF;
        uint attrs = Native.GetFileAttributes(path);
        if (attrs == invalid) throw new FileNotFoundException("Not found.", path);
        attrs = (attrs | unpinned) & ~pinned & ~0x80u;          // FILE_ATTRIBUTE_NORMAL cannot be combined
        if (!Native.SetFileAttributes(path, attrs)) throw new IOException($"OneDrive did not accept the change (error {Marshal.GetLastPInvokeError()}).");
    }

    public long FreeBytes(string path)
    {
        string root = Path.GetPathRoot(Path.GetFullPath(path)) ?? "C:\\";
        return new DriveInfo(root).AvailableFreeSpace;
    }
}
