using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ArkCleanup.Tests;

/// <summary>
/// What the machine running the tests allows. The tests were first written on macOS and Linux; on Windows a symbolic
/// link needs Developer Mode or an elevated shell, and a long file is only sparse when it is marked so.
/// </summary>
internal static class TestEnv
{
    private static readonly Lazy<bool> Links = new(ProbeLinks);
    private static readonly Lazy<bool> Modes = new(ProbeModes);

    /// <summary>True when this machine lets the tests create symbolic links to files and folders.</summary>
    public static bool CanCreateLinks => Links.Value;

    /// <summary>Skips the test when this machine cannot create symbolic links.</summary>
    public static void RequireLinks() => Assert.SkipUnless(CanCreateLinks,
        "This machine cannot create symbolic links. On Windows turn on Developer Mode (Settings > System > For developers) or run the tests from an elevated shell.");

    private static bool ProbeLinks()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ark-link-probe-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            string target = Directory.CreateDirectory(Path.Combine(dir, "target")).FullName;
            File.WriteAllText(Path.Combine(target, "file.txt"), "x");
            Directory.CreateSymbolicLink(Path.Combine(dir, "folder-link"), target);
            File.CreateSymbolicLink(Path.Combine(dir, "file-link"), Path.Combine(target, "file.txt"));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (Exception) { }
        }
    }

    /// <summary>
    /// Skips the test where a file's mode cannot take away the right to read it or to look into a folder: on Windows
    /// (no Unix modes), and for root, who may read anything.
    /// </summary>
    public static void RequireModes() => Assert.SkipUnless(Modes.Value, "Here a file's mode cannot take away the right to read it (Windows, or the tests run as root).");

    /// <summary>Takes away every right to <paramref name="path"/> (a file or a folder); <see cref="Allow"/> gives them back.</summary>
    public static void Deny(string path)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.None);
    }

    public static void Allow(string path)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static bool ProbeModes()
    {
        if (OperatingSystem.IsWindows()) return false;
        string file = Path.Combine(Path.GetTempPath(), "ark-mode-probe-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            File.WriteAllText(file, "x");
            File.SetUnixFileMode(file, UnixFileMode.None);
            try
            {
                File.ReadAllText(file);
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
        finally
        {
            try
            {
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                File.Delete(file);
            }
            catch (Exception) { }
        }
    }

    /// <summary>
    /// A file that reports <paramref name="bytes"/> without taking them on the disk: sparse on NTFS (marked so first),
    /// and on APFS and ext4, which leave unwritten ranges out by themselves.
    /// </summary>
    public static void SparseFile(string path, long bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        if (OperatingSystem.IsWindows()) _ = DeviceIoControl(fs.SafeFileHandle, FsctlSetSparse, 0, 0, 0, 0, out _, 0);   // FAT has no sparse files: then it is a plain long file
        fs.SetLength(bytes);
    }

    private const uint FsctlSetSparse = 0x000900C4;

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, nint inBuffer, uint inSize, nint outBuffer, uint outSize,
        out uint returned, nint overlapped);
}
