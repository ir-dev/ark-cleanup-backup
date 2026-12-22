using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.Versioning;
using Microsoft.Win32;
using ArkCleanup.Actions;
using ArkCleanup.Audit;
using ArkCleanup.Elevation;
using ArkCleanup.Model;
using ArkCleanup.Platform;
using ArkCleanup.Policy;
using ArkCleanup.Scanning;
using ArkCleanup.Windows;

namespace ArkCleanup.Tests;

/// <summary>
/// Real Windows behaviour: junctions, hard links, allocated sizes, the Recycle Bin, Group Policy in the registry, the
/// known-folder API, installed apps and the system inspector. Skipped on macOS/Linux; the CI workflow runs them on Windows.
/// </summary>
[SupportedOSPlatform("windows")]
public class WindowsTests
{
    private static void OnlyOnWindows() => Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");

    private static void Cmd(string args)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c " + args) { UseShellExecute = false, CreateNoWindow = true })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    [Fact]
    public void Junctions_are_links_and_are_never_followed_by_a_removal()
    {
        OnlyOnWindows();
        using var t = new TestTree();
        string precious = t.Dir(Path.Combine(t.F.Documents, "precious"), 3, 900_000);
        string cache = t.Dir(t.R(@"Slack\Cache"), 3, 600_000);
        string junction = Path.Combine(cache, "junction");
        Cmd($"mklink /J \"{junction}\" \"{precious}\"");
        var facts = new WindowsFileFacts();
        Assert.Equal(LinkKind.Link, facts.GetLinkKind(junction, File.GetAttributes(junction)));
        Assert.Equal(LinkKind.None, facts.GetLinkKind(precious, File.GetAttributes(precious)));

        var r = new Scanner(t.F, facts, NoProcesses.Instance, null, t.Time).Scan(t.Options());
        var f = r.Findings.Single(x => x.RuleId == "appdata.cache");
        Assert.True(f.Bytes < 2_500_000);
        new Remover(t.F, facts, new WindowsShell(), ArkCleanupPolicy.None, AuditLog.None).Remove(r, [f], RemovalChoice.Permanent);
        Assert.False(Directory.Exists(junction));
        Assert.Equal(3, Directory.GetFiles(precious).Length);
    }

    [Fact]
    public void Deleting_through_a_handle_never_leaves_the_folder_even_through_a_junction()
    {
        // SafeDelete, elevated over Windows\Temp: what is deleted is what was opened and checked, never what a junction
        // (made, or switched in, by anyone) leads to.
        OnlyOnWindows();
        string baseDir = Path.Combine(Path.GetTempPath(), "ark-win-delete-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            string x = Directory.CreateDirectory(Path.Combine(baseDir, "x")).FullName;
            string outside = Directory.CreateDirectory(Path.Combine(baseDir, "outside")).FullName;
            string keep = Path.Combine(outside, "keep.txt");
            File.WriteAllText(keep, "keep");
            string mine = Path.Combine(x, "mine.txt");
            File.WriteAllText(mine, "mine");
            string readOnly = Path.Combine(x, "read-only.txt");
            File.WriteAllText(readOnly, "ro");
            File.SetAttributes(readOnly, FileAttributes.ReadOnly);
            string junction = Path.Combine(x, "j");
            Cmd($"mklink /J \"{junction}\" \"{outside}\"");
            var facts = new WindowsFileFacts();

            string? root = facts.RealFolder(x, followLink: false);
            Assert.NotNull(root);
            Assert.Null(facts.RealFolder(junction, followLink: false));
            Assert.NotNull(facts.RealFolder(junction, followLink: true));
            Assert.False(facts.DeleteInside(Path.Combine(junction, "keep.txt"), root, folder: false));
            Assert.True(File.Exists(keep));
            Assert.True(facts.DeleteInside(mine, root, folder: false));
            Assert.True(facts.DeleteInside(readOnly, root, folder: false));
            Assert.True(facts.DeleteInside(junction, root, folder: true));          // the junction itself
            Assert.True(File.Exists(keep));
            Assert.Empty(Directory.EnumerateFileSystemEntries(x));

            // And the whole walk: a junction inside is removed as a junction, what it leads to stays.
            Directory.CreateDirectory(Path.Combine(x, "sub"));
            File.WriteAllText(Path.Combine(x, "sub", "old.tmp"), "old");
            Cmd($"mklink /J \"{junction}\" \"{outside}\"");
            var outcome = new SafeDelete(facts).Whole(x);
            Assert.False(Directory.Exists(x));
            Assert.True(File.Exists(keep));
            Assert.Equal(1, outcome.FilesDeleted);
        }
        finally
        {
            try { Directory.Delete(baseDir, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Hard_links_are_one_file_not_two_copies()
    {
        OnlyOnWindows();
        using var t = new TestTree();
        string a = t.File(Path.Combine(t.F.Videos, "a.bin"), 300_000);
        string b = Path.Combine(t.F.Downloads, "b.bin");
        Cmd($"mklink /H \"{b}\" \"{a}\"");
        var facts = new WindowsFileFacts();
        Assert.NotNull(facts.HardLinkIdentity(a));
        Assert.Equal(facts.HardLinkIdentity(a), facts.HardLinkIdentity(b));
        var r = new Scanner(t.F, facts, NoProcesses.Instance, null, t.Time).Scan(t.Options());
        Assert.DoesNotContain(r.Findings, x => x.RuleId == "home.duplicate");
    }

    [Fact]
    public void Allocated_size_is_a_whole_number_of_clusters()
    {
        OnlyOnWindows();
        using var t = new TestTree();
        string f = t.File(Path.Combine(t.F.Documents, "x.bin"), 5000);
        var size = new WindowsFileFacts().AllocatedSize(f, 5000, File.GetAttributes(f));
        Assert.True(size >= 5000 && size % 512 == 0, size.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void The_recycle_bin_takes_a_file_and_refuses_what_it_cannot_keep()
    {
        OnlyOnWindows();
        using var t = new TestTree();
        string f = t.File(Path.Combine(t.F.Downloads, "recycle-me.txt"), 100);
        var shell = new WindowsShell();
        Assert.True(shell.CanRecycle(f, 100).Ok);
        shell.Recycle(f);
        Assert.False(File.Exists(f));
        Assert.False(shell.CanRecycle(@"\\server\share\x.txt", 1).Ok);
        Assert.False(shell.CanRecycle(Path.Combine(t.F.Downloads, new string('x', 280)), 1).Ok);
        Assert.False(shell.CanRecycle(f, long.MaxValue / 2).Ok);
        Assert.True(shell.FreeBytes(f) > 0);
    }

    [Fact]
    public void Group_policy_values_and_lists_are_read_from_the_registry()
    {
        OnlyOnWindows();
        const string key = @"Software\ArkCleanupTests\Policy";
        try
        {
            using (var k = Registry.CurrentUser.CreateSubKey(key))
            {
                k.SetValue("ReportOnly", 1, RegistryValueKind.DWord);
                k.SetValue("AuditLogPath", @"%TEMP%\audit", RegistryValueKind.ExpandString);
                using var list = k.CreateSubKey("ExcludedPaths");
                list.SetValue("2", @"D:\b");
                list.SetValue("1", @"%USERPROFILE%\a", RegistryValueKind.ExpandString);
                k.SetValue("DisabledRules", new[] { "dev.*", "duplicate" }, RegistryValueKind.MultiString);
            }
            var p = ArkCleanupPolicy.Load(EmptyPolicySource.Instance, new RegistryPolicySource(RegistryHive.CurrentUser, key));
            Assert.True(p.ReportOnly);
            Assert.True(p.Managed);
            Assert.Equal([Environment.ExpandEnvironmentVariables(@"%USERPROFILE%\a"), @"D:\b"], p.ExcludedPaths);
            Assert.Equal(["dev.*", "duplicate"], p.DisabledRules);
            Assert.DoesNotContain("%", p.AuditLogPath, StringComparison.Ordinal);
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(@"Software\ArkCleanupTests", false); }
    }

    [Fact]
    public void Known_folders_installed_apps_edition_and_the_system_inspector_work_on_a_real_pc()
    {
        OnlyOnWindows();
        var folders = WindowsFolders.Detect();
        Assert.True(Directory.Exists(folders.LocalAppData));
        Assert.True(Directory.Exists(folders.Windows));
        Assert.EndsWith(":\\", folders.SystemDrive, StringComparison.Ordinal);
        Assert.NotEmpty(InstalledApps.Read());
        var edition = WindowsEdition.Detect();
        Assert.Equal(EditionKind.Portable, edition.Kind);                    // tests run unpackaged, outside Program Files
        var inspector = new WindowsSystemInspector(folders, new WindowsFileFacts(), edition, ArkCleanupPolicy.None);
        Assert.Contains(inspector.Volumes(), v => v.IsSystem && v.TotalBytes > 0);
        var ctx = new ScanContext(folders, new WindowsFileFacts(), new SystemProcessProbe(), new ScanOptions(), TimeProvider.System, null, CancellationToken.None);
        var findings = inspector.Inspect(ctx).ToList();
        Assert.All(findings, f => Assert.False(string.IsNullOrWhiteSpace(f.Title)));
        _ = new WindowsStartupApps(edition, folders).List();
    }

    [Fact]
    public async Task The_elevation_pipe_connects_the_app_and_its_helper()
    {
        OnlyOnWindows();
        string name = ElevationPipe.NewName();
        await using var server = ElevationPipe.CreateServer(name);
        var accept = server.WaitForConnectionAsync();
        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var client = await ElevationPipe.ConnectToAppAsync(name, wait.Token);   // same program at both ends here
        await accept;
        var worker = new ElevatedWorker(new NoTasks(), ArkCleanupPolicy.None, AuditLog.None);
        var serving = worker.ServeAsync(client);
        await using var session = new ElevationSession(server);
        Assert.True(await session.HandshakeAsync(CancellationToken.None));
        Assert.True((await session.RunAsync(SystemTaskIds.Analyze)).Ok);
    }

    [Fact]
    public async Task The_helper_refuses_a_pipe_another_program_made()
    {
        OnlyOnWindows();
        string name = ElevationPipe.NewName();
        string powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        using var squatter = Process.Start(new ProcessStartInfo(powershell)
        {
            ArgumentList = { "-NoProfile", "-NonInteractive", "-Command",
                $"$s = New-Object System.IO.Pipes.NamedPipeServerStream('{name}', 'InOut', 1); $s.WaitForConnection(); Start-Sleep -Seconds 5" },
            UseShellExecute = false, CreateNoWindow = true,
        })!;
        try
        {
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ElevationPipe.ConnectToAppAsync(name, wait.Token));
        }
        finally { squatter.Kill(); }
    }

    [Fact]
    public void Same_file_is_told_by_identity_not_spelling()
    {
        OnlyOnWindows();
        string dir = Directory.CreateTempSubdirectory("ark-samefile-").FullName;
        try
        {
            string a = Path.Combine(dir, "a.exe"), b = Path.Combine(dir, "b.exe");
            File.WriteAllText(a, "a");
            File.WriteAllText(b, "b");
            Assert.True(ElevationPipe.SameFile(a, a.ToUpperInvariant().Replace('\\', '/')));
            Assert.False(ElevationPipe.SameFile(a, b));
            Assert.False(ElevationPipe.SameFile(a, Path.Combine(dir, "missing.exe")));
            Assert.Equal(Path.GetFullPath(Environment.ProcessPath!), ElevationPipe.ProcessImage((uint)Environment.ProcessId), ignoreCase: true);
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class NoTasks : ISystemTaskRunner
    {
        public Task<TaskResult> RunAsync(string task, IReadOnlyDictionary<string, string> args, IProgress<string> progress, CancellationToken cancel) =>
            Task.FromResult(new TaskResult { Ok = true });
    }

    [Fact]
    public void Reparse_tags_are_classified_safely()
    {
        Assert.Equal(LinkKind.Link, WindowsFileFacts.Classify(0xA0000003));
        Assert.Equal(LinkKind.Link, WindowsFileFacts.Classify(0xA000000C));
        Assert.Equal(LinkKind.Link, WindowsFileFacts.Classify(0x8000001B));
        Assert.Equal(LinkKind.Cloud, WindowsFileFacts.Classify(0x9000001A));
        Assert.Equal(LinkKind.Cloud, WindowsFileFacts.Classify(0x9000601A));
        Assert.Equal(LinkKind.Storage, WindowsFileFacts.Classify(0x80000017));
        Assert.Equal(LinkKind.Unknown, WindowsFileFacts.Classify(0x9000001C));     // ProjFS: enumerating would hydrate
        Assert.Equal(LinkKind.Unknown, WindowsFileFacts.Classify(0x12345678));
    }
}
