using System.Diagnostics;
using System.Globalization;
using Microsoft.Win32;
using ArkCleanup.Inspection;
using ArkCleanup.Platform;

namespace ArkCleanup.Windows;

/// <summary>An app from Windows' Installed apps list (the Uninstall registry keys).</summary>
public sealed record InstalledApp(string Key, string Name, string? Publisher, string? Version, string? InstallLocation, long EstimatedBytes,
    DateTimeOffset? InstallDate, string? UninstallString, bool PerUser);

/// <summary>Reads the Uninstall keys (machine 64/32-bit and per-user), skipping updates, components and hidden entries.</summary>
public static class InstalledApps
{
    private static readonly string[] Roots = [@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"];

    public static List<InstalledApp> Read()
    {
        var list = new List<InstalledApp>();
        foreach (var (hive, perUser) in new[] { (RegistryHive.LocalMachine, false), (RegistryHive.CurrentUser, true) })
            foreach (var root in Roots)
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                using var uninstall = baseKey.OpenSubKey(root);
                if (uninstall is null) continue;
                foreach (var sub in uninstall.GetSubKeyNames())
                {
                    try
                    {
                        using var k = uninstall.OpenSubKey(sub);
                        if (k is null || k.GetValue("DisplayName") is not string name || name.Trim().Length == 0) continue;
                        if (k.GetValue("SystemComponent") is int sc && sc == 1) continue;
                        if (k.GetValue("ParentKeyName") is string || k.GetValue("ReleaseType") is string rt && rt.Contains("Update", StringComparison.OrdinalIgnoreCase)) continue;
                        long kb = k.GetValue("EstimatedSize") is int e ? e : 0;
                        DateTimeOffset? date = k.GetValue("InstallDate") is string d && DateTime.TryParseExact(d, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt) ? dt : null;
                        string? location = k.GetValue("InstallLocation") as string;
                        if (string.IsNullOrWhiteSpace(location)) location = k.GetValue("DisplayIcon") is string icon ? Path.GetDirectoryName(icon.Split(',')[0].Trim('"')) : null;
                        list.Add(new InstalledApp(sub, name.Trim(), k.GetValue("Publisher") as string, k.GetValue("DisplayVersion") as string,
                            string.IsNullOrWhiteSpace(location) ? null : location.Trim('"').TrimEnd('\\'), kb * 1024, date, k.GetValue("UninstallString") as string, perUser));
                    }
                    catch (Exception) { /* one broken key never hides the rest */ }
                }
            }
        return list.GroupBy(a => a.Name + "|" + a.Version, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Runtimes, drivers and redistributables are not "apps you forgot"; they are never suggested.</summary>
    public static bool IsInfrastructure(InstalledApp a)
    {
        string n = a.Name;
        string[] words = ["Redistributable", "Runtime", "Driver", "WebView2", "Visual C++", "SDK", "Update for", "Hotfix", "Security Update",
            "Microsoft Edge", "Windows Software Development", "Framework", "Language Pack", "Chipset", "Firmware", "BIOS", "Intel(R)", "Realtek",
            "NVIDIA", "AMD Software", "Microsoft 365", "Microsoft Office", "Teams Machine-Wide", "OneDrive", "Defender", "VPN", "Endpoint", "Agent"];
        return words.Any(w => n.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Programs the person started from Start, the taskbar or the desktop, with when (UserAssist). Empty when
    /// Windows' "Let Windows track app launches" privacy setting is off: then nobody can say an app is unused.
    /// </summary>
    public static List<Parsers.LaunchRecord>? Launches(KnownFolders f)
    {
        using var adv = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
        if (adv?.GetValue("Start_TrackProgs") is int track && track == 0) return null;
        var map = Parsers.KnownFolderGuids(f.ProgramFiles, f.ProgramFilesX86, f.Windows, Environment.SystemDirectory, f.LocalAppData, f.RoamingAppData, f.UserProfile, f.ProgramData);
        var list = new List<Parsers.LaunchRecord>();
        using var ua = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist");
        if (ua is null) return list;
        foreach (var guid in ua.GetSubKeyNames())
        {
            using var count = ua.OpenSubKey(guid + @"\Count");
            if (count is null) continue;
            foreach (var name in count.GetValueNames())
                if (count.GetValue(name) is byte[] data && Parsers.UserAssist(name, data, map) is { } rec) list.Add(rec);
        }
        return list;
    }

    /// <summary>Folder size, bounded so one huge app cannot stall the scan.</summary>
    public static long MeasureBounded(string dir, IFileFacts facts, TimeSpan budget)
    {
        var sw = Stopwatch.StartNew();
        long bytes = 0;
        var walker = new Scanning.Walker(facts);
        var stack = new Stack<string>();
        stack.Push(dir);
        while (stack.Count > 0 && sw.Elapsed < budget)
            foreach (var e in walker.List(stack.Pop()))
            {
                if (walker.IsLink(e)) continue;
                if (e.IsDirectory) stack.Push(e.Path);
                else bytes += walker.SizeOf(e);
            }
        return bytes;
    }
}

/// <summary>Sign-in apps from the Run keys and Startup folders, switched through StartupApproved like Task Manager.</summary>
public sealed class WindowsStartupApps(EditionInfo edition, KnownFolders folders) : IStartupApps
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

    public string SettingsUri => "ms-settings:startupapps";

    public IReadOnlyList<StartupApp> List()
    {
        var list = new List<StartupApp>();
        // HKCU writes are virtualised for Store apps, so a switch made there would not reach Windows.
        bool canWriteUser = edition.Kind != EditionKind.Store;
        Read(list, Registry.CurrentUser, Run, "Run", "user", "You", canWriteUser);
        using (var hklm64 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            Read(list, hklm64, Run, "Run", "machine", "Everyone", false);
        using (var hklm32 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
            Read(list, hklm32, Run, "Run32", "machine32", "Everyone", false);
        Folder(list, KnownFolders.Join(folders.RoamingAppData, @"Microsoft\Windows\Start Menu\Programs\Startup"), "folder", "You", canWriteUser);
        Folder(list, KnownFolders.Join(folders.ProgramData, @"Microsoft\Windows\Start Menu\Programs\StartUp"), "folder-all", "Everyone", false);
        return list.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void Read(List<StartupApp> list, RegistryKey hive, string runKey, string approvedName, string scope, string who, bool canWrite)
    {
        using var run = hive.OpenSubKey(runKey);
        if (run is null) return;
        using var approved = hive.OpenSubKey($@"{Approved}\{approvedName}");
        foreach (var name in run.GetValueNames())
        {
            if (run.GetValue(name) is not string cmd || cmd.Length == 0) continue;
            bool enabled = approved?.GetValue(name) is not byte[] state || state.Length == 0 || (state[0] & 1) == 0;
            list.Add(new StartupApp($"{scope}:{name}", name, cmd, Publisher(cmd), who, enabled, canWrite)
            {
                WhyNot = canWrite ? null : who == "Everyone" ? "Set for everyone on this PC; change it in Settings › Apps › Startup" : "Change it in Settings › Apps › Startup",
            });
        }
    }

    private static void Folder(List<StartupApp> list, string dir, string scope, string who, bool canWrite)
    {
        if (!Directory.Exists(dir)) return;
        using var approved = (scope == "folder" ? Registry.CurrentUser : Registry.LocalMachine).OpenSubKey($@"{Approved}\StartupFolder");
        foreach (var file in Directory.GetFiles(dir).Where(f => !Path.GetFileName(f).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)))
        {
            string name = Path.GetFileName(file);
            bool enabled = approved?.GetValue(name) is not byte[] state || state.Length == 0 || (state[0] & 1) == 0;
            list.Add(new StartupApp($"{scope}:{name}", Path.GetFileNameWithoutExtension(file), file, "", who, enabled, canWrite)
            {
                WhyNot = canWrite ? null : "Set for everyone on this PC; change it in Settings › Apps › Startup",
            });
        }
    }

    private static string Publisher(string command)
    {
        try
        {
            var (file, _) = Parsers.SplitCommand(Environment.ExpandEnvironmentVariables(command));
            return File.Exists(file) ? FileVersionInfo.GetVersionInfo(file).CompanyName ?? "" : "";
        }
        catch (Exception) { return ""; }
    }

    /// <summary>Writes StartupApproved exactly as Task Manager does: 02… enabled, 03 + FILETIME disabled. Nothing is deleted.</summary>
    public void SetEnabled(StartupApp app, bool enabled)
    {
        if (!app.CanToggle) throw new InvalidOperationException(app.WhyNot ?? "This entry cannot be changed here.");
        int colon = app.Id.IndexOf(':', StringComparison.Ordinal);
        string scope = app.Id[..colon], name = app.Id[(colon + 1)..];
        string sub = scope == "folder" ? "StartupFolder" : "Run";
        using var key = Registry.CurrentUser.CreateSubKey($@"{Approved}\{sub}");
        var data = new byte[12];
        data[0] = enabled ? (byte)2 : (byte)3;
        if (!enabled) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
        key.SetValue(name, data, RegistryValueKind.Binary);
    }
}
