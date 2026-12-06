using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using ArkCleanup.Audit;
using ArkCleanup.Platform;
using ArkCleanup.Policy;

namespace ArkCleanup.Windows;

/// <summary>Where things are on this PC, from the shell's known-folder API (redirected folders are honoured).</summary>
public static class WindowsFolders
{
    private static readonly Guid Profile = new("5E6C858F-0E22-4760-9AFE-EA3317B67173"), LocalAppData = new("F1B32785-6FBA-4FCF-9D55-7B8E7F157091"),
        RoamingAppData = new("3EB685DB-65F9-4CF6-A03A-E3EF65729F3D"), LocalLow = new("A520A1A4-1780-4FF6-BD18-167343C5AF16"),
        ProgramData = new("62AB5D82-FDC1-4DC3-A9DD-070D1D495D97"), Windows = new("F38BF404-1D43-42F2-9305-67DE0B28FC23"),
        ProgramFiles = new("905E63B6-C1BF-494E-B29C-65B732D3D21A"), ProgramFilesX86 = new("7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E"),
        Downloads = new("374DE290-123F-4565-9164-39C4925E467B"), Documents = new("FDD39AD0-238F-46AF-ADB4-6C85480369C7"),
        Desktop = new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"), Pictures = new("33E28130-4E1E-4676-835A-98395C3BC3BB"),
        Videos = new("18989B1D-99B5-455B-841C-AB7C74E4DDFC"), Music = new("4BD8D571-6D19-48D3-BE97-422220080E43");

    public static KnownFolders Detect()
    {
        string profile = Native.KnownFolder(Profile) ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string windows = Native.KnownFolder(Windows) ?? Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string K(Guid g, string fallback) => Native.KnownFolder(g) ?? fallback;
        var appRoots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (SteamPath() is string steam) appRoots["Steam"] = steam;
        return new KnownFolders
        {
            UserProfile = profile,
            LocalAppData = K(LocalAppData, Path.Combine(profile, "AppData", "Local")),
            RoamingAppData = K(RoamingAppData, Path.Combine(profile, "AppData", "Roaming")),
            LocalLow = K(LocalLow, Path.Combine(profile, "AppData", "LocalLow")),
            Temp = Path.GetTempPath().TrimEnd('\\'),
            ProgramData = K(ProgramData, @"C:\ProgramData"),
            Windows = windows,
            SystemDrive = Path.GetPathRoot(windows) ?? @"C:\",
            ProgramFiles = K(ProgramFiles, @"C:\Program Files"),
            ProgramFilesX86 = K(ProgramFilesX86, @"C:\Program Files (x86)"),
            Downloads = K(Downloads, Path.Combine(profile, "Downloads")),
            Documents = K(Documents, Path.Combine(profile, "Documents")),
            Desktop = K(Desktop, Path.Combine(profile, "Desktop")),
            Pictures = K(Pictures, Path.Combine(profile, "Pictures")),
            Videos = K(Videos, Path.Combine(profile, "Videos")),
            Music = K(Music, Path.Combine(profile, "Music")),
            CloudRoots = OneDriveRoots(),
            UserName = Environment.UserName,
            AppRoots = appRoots,
        };
    }

    /// <summary>Every OneDrive folder signed in on this PC (personal and work or school accounts).</summary>
    public static IReadOnlyList<string> OneDriveRoots()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
            if (Environment.GetEnvironmentVariable(name) is string p && Directory.Exists(p)) set.Add(p.TrimEnd('\\'));
        using var accounts = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\OneDrive\Accounts");
        if (accounts is not null)
            foreach (var sub in accounts.GetSubKeyNames())
            {
                using var k = accounts.OpenSubKey(sub);
                if (k?.GetValue("UserFolder") is string folder && Directory.Exists(folder)) set.Add(folder.TrimEnd('\\'));
            }
        return set.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static string? SteamPath()
    {
        using var user = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        if (user?.GetValue("SteamPath") is string p && Directory.Exists(p)) return Path.GetFullPath(p.Replace('/', '\\'));
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32).OpenSubKey(@"SOFTWARE\Valve\Steam");
        return machine?.GetValue("InstallPath") is string m && Directory.Exists(m) ? m : null;
    }
}

/// <summary>Group Policy values under Software\Policies\Ark\Cleanup, in HKLM or HKCU (64-bit view).</summary>
public sealed class RegistryPolicySource(RegistryHive hive, string? keyPath = null) : IPolicySource
{
    private RegistryKey? Open() => RegistryKey.OpenBaseKey(hive, RegistryView.Registry64).OpenSubKey(keyPath ?? ArkCleanupPolicy.RegistryKey);

    public object? Get(string name)
    {
        using var key = Open();
        return key?.GetValue(name) switch
        {
            int i => i,
            long l => (int)l,
            string s => s,
            string[] arr => arr,
            _ => null,
        };
    }

    public IReadOnlyList<string> GetList(string name)
    {
        using var key = Open();
        if (key is null) return [];
        switch (key.GetValue(name))
        {
            case string[] arr: return arr.Where(s => s.Length > 0).ToArray();
            case string s: return s.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
        using var list = key.OpenSubKey(name);         // how ADMX <list> elements store values: "1"="…", "2"="…"
        if (list is null) return [];
        return list.GetValueNames()
            .OrderBy(n => int.TryParse(n, out var i) ? i : int.MaxValue).ThenBy(n => n, StringComparer.Ordinal)
            .Select(n => list.GetValue(n) as string).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!).ToArray();
    }
}

/// <summary>Which edition is running: Store MSIX, organisation MSIX, the MSI install, or the portable zip.</summary>
public static unsafe class WindowsEdition
{
    public static EditionInfo Detect()
    {
        bool admin = IsAdministrator();
        string? family = PackageFamilyName();
        if (family is not null)
        {
            string? manifest = PackagePath() is string p ? Path.Combine(p, "AppxManifest.xml") : null;
            bool allow = manifest is not null && File.Exists(manifest) && File.ReadAllText(manifest).Contains("allowElevation", StringComparison.Ordinal);
            return new EditionInfo(allow ? EditionKind.EnterpriseMsix : EditionKind.Store, allow, admin, family);
        }
        string exeDir = AppContext.BaseDirectory;
        bool installed = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
            .Select(Environment.GetFolderPath).Any(pf => pf.Length > 0 && exeDir.StartsWith(pf, StringComparison.OrdinalIgnoreCase));
        return new EditionInfo(installed ? EditionKind.Installer : EditionKind.Portable, true, admin);
    }

    public static bool IsAdministrator()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static string? PackageFamilyName()
    {
        uint len = 0;
        int rc = Native.GetCurrentPackageFamilyName(ref len, null);
        if (rc != Native.ErrorInsufficientBuffer || len == 0) return null;
        char* buf = stackalloc char[(int)len];
        return Native.GetCurrentPackageFamilyName(ref len, buf) == 0 ? new string(buf, 0, (int)len - 1) : null;
    }

    public static string? PackagePath()
    {
        uint len = 0;
        if (Native.GetCurrentPackagePath(ref len, null) != Native.ErrorInsufficientBuffer || len == 0) return null;
        var buf = new char[len];
        fixed (char* p = buf)
            return Native.GetCurrentPackagePath(ref len, p) == 0 ? new string(p, 0, (int)len - 1) : null;
    }

    /// <summary>True on a PC without a battery (desktops): Hibernate rarely matters there.</summary>
    public static bool HasNoBattery() => Native.GetSystemPowerStatus(out var s) && (s.BatteryFlag & 128) != 0;
}

/// <summary>Names the app holding a file, through Windows' Restart Manager ("in use by Microsoft Teams").</summary>
public static unsafe class LockInspector
{
    public static string? WhoHolds(string path)
    {
        char* key = stackalloc char[33];
        if (Native.RmStartSession(out uint session, 0, key) != 0) return null;
        nint str = System.Runtime.InteropServices.Marshal.StringToHGlobalUni(path);
        try
        {
            nint* files = stackalloc nint[1];
            files[0] = str;
            if (Native.RmRegisterResources(session, 1, files, 0, 0, 0, 0) != 0) return null;
            const int MoreData = 234;
            uint count = 0;
            int rc = Native.RmGetList(session, out uint needed, ref count, null, out _);
            if (rc == 0 || (rc == MoreData && needed == 0)) return null;
            if (rc != MoreData) return null;
            count = Math.Min(needed, 32u);
            var infos = new Native.RmProcessInfo[count];
            fixed (Native.RmProcessInfo* p = infos)
            {
                rc = Native.RmGetList(session, out _, ref count, p, out _);
                if (rc != 0 && rc != MoreData) return null;
                var names = new List<string>();
                for (int i = 0; i < Math.Min(count, (uint)infos.Length); i++)
                {
                    string name = new string(p[i].AppName);
                    if (name.Length > 0 && !names.Contains(name)) names.Add(name);
                }
                return names.Count == 0 ? null : string.Join(", ", names);
            }
        }
        catch (Exception) { return null; }
        finally
        {
            System.Runtime.InteropServices.Marshal.FreeHGlobal(str);
            Native.RmEndSession(session);
        }
    }
}

/// <summary>
/// Summaries and system tasks go to the Application event log (source "ARK Cleanup", registered by the MSI) so
/// they reach the organisation's log collection. Per-file lines stay in the JSON audit log.
/// </summary>
public sealed unsafe class EventLogSink : IAuditSink
{
    public const string Source = "ARK Cleanup";

    public static EventLogSink? TryCreate()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\EventLog\Application\{Source}");
            return key is null ? null : new EventLogSink();
        }
        catch (Exception) { return null; }
    }

    public void Write(AuditRecord record)
    {
        var r = record;
        if (r.Action is not ("remove-summary" or "system-task" or "move-summary" or "bring-back" or "backup-summary" or "make-room-summary" or "bring-back-all")) return;
        string msg = new StringBuilder()
            .Append(r.Action switch
            {
                "system-task" => $"ARK Cleanup ran the Windows task '{r.Rule}': {r.Outcome}.",
                "move-summary" => $"ARK Cleanup moved files to the drive '{r.Destination}': {r.Outcome}.",
                "bring-back" => $"ARK Cleanup brought back '{r.Path}' from {r.Destination}: {r.Outcome}.",
                "backup-summary" => $"ARK Cleanup backed up files to the drive '{r.Destination}' (the originals stay on this PC): {r.Outcome}.",
                "make-room-summary" => $"ARK Cleanup made room: it removed originals whose copies on the drive '{r.Destination}' it had read again and found the same: {r.Outcome}.",
                "bring-back-all" => $"ARK Cleanup brought everything back from {r.Destination}: {r.Outcome}.",
                _ => $"ARK Cleanup removed items: {r.Outcome}.",
            })
            .Append($" Bytes: {r.Bytes ?? 0:N0}.").Append(r.Reason is null ? "" : $" {r.Reason}")
            .Append($" User: {r.User}. Edition: {r.Edition}. Version: {r.Version}.").ToString();
        nint log = Native.RegisterEventSource(null, Source);
        if (log == 0) return;
        nint s = System.Runtime.InteropServices.Marshal.StringToHGlobalUni(msg);
        try
        {
            nint* strings = stackalloc nint[1];
            strings[0] = s;
            ushort type = r.Outcome is "failed" or "refused" or "drive-full" or "some-failed" or "full" ? (ushort)2 : (ushort)4;   // warning : information
            uint id = r.Action switch
            {
                "system-task" => 1001u, "move-summary" => 1002u, "bring-back" => 1003u, "backup-summary" => 1004u, "make-room-summary" => 1005u,
                "bring-back-all" => 1006u, _ => 1000u,
            };
            Native.ReportEvent(log, type, 0, id, 0, 1, 0, strings, 0);
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FreeHGlobal(s);
            Native.DeregisterEventSource(log);
        }
    }
}

/// <summary>Runs a Windows tool by absolute path (never through PATH) and collects its output.</summary>
public static class ProcessRunner
{
    public sealed record Result(int ExitCode, string Output, string Error, bool TimedOut);

    public static string System32(string exe) => Path.Combine(Environment.SystemDirectory, exe);
    public static string PowerShell => Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");

    public static Task<Result> RunAsync(string file, string args, TimeSpan timeout, CancellationToken cancel, Action<string>? onLine = null) =>
        RunCoreAsync(new ProcessStartInfo(file, args), timeout, onLine, cancel);

    /// <summary>Same, with each argument quoted by .NET (no hand-built command lines).</summary>
    public static Task<Result> RunAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken cancel, Action<string>? onLine = null)
    {
        var psi = new ProcessStartInfo(file);
        foreach (var a in args) psi.ArgumentList.Add(a);
        return RunCoreAsync(psi, timeout, onLine, cancel);
    }

    private static async Task<Result> RunCoreAsync(ProcessStartInfo psi, TimeSpan timeout, Action<string>? onLine, CancellationToken cancel)
    {
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = Encoding.UTF8;
        psi.StandardErrorEncoding = Encoding.UTF8;
        using var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var output = new StringBuilder();
        var error = new StringBuilder();
        p.OutputDataReceived += (_, e) => { if (e.Data is null) return; lock (output) output.AppendLine(e.Data); onLine?.Invoke(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data is null) return; lock (error) error.AppendLine(e.Data); };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(timeout);
        try
        {
            await p.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (Exception) { }
            cancel.ThrowIfCancellationRequested();
            return new Result(-1, output.ToString(), error.ToString(), true);
        }
        p.WaitForExit();
        return new Result(p.ExitCode, output.ToString(), error.ToString(), false);
    }

    /// <summary>Runs a PowerShell command with UTF-8 output; returns stdout (empty on failure or timeout).</summary>
    /// <remarks>
    /// The script is passed as a plain -Command argument (not -EncodedCommand, which security tools rightly treat as
    /// suspicious). Scripts are fixed text in this assembly; the only values put into them are validated numbers,
    /// GUIDs and SIDs. They use single quotes only.
    /// </remarks>
    public static async Task<string> PowerShellAsync(string command, TimeSpan timeout, CancellationToken cancel)
    {
        if (command.Contains('"', StringComparison.Ordinal)) throw new ArgumentException("PowerShell scripts here use single quotes only.", nameof(command));
        string script = "[Console]::OutputEncoding=[Text.Encoding]::UTF8; $ErrorActionPreference='Stop'; " + command;
        var r = await RunAsync(PowerShell, ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", script], timeout, cancel).ConfigureAwait(false);
        return r.ExitCode == 0 && !r.TimedOut ? r.Output : "";
    }
}
