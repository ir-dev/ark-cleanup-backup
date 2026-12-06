using ArkCleanup.Inspection;
using ArkCleanup.Scanning;

namespace ArkCleanup.Tests;

public class ParserTests
{
    [Fact]
    public void Steam_library_folders_and_app_manifests()
    {
        const string vdf = """
            "libraryfolders"
            {
            	"0"
            	{
            		"path"		"C:\\Program Files (x86)\\Steam"
            		"label"		""
            		"apps"
            		{
            			"228980"		"423156186"
            		}
            	}
            	"1"
            	{
            		"path"		"D:\\SteamLibrary"
            	}
            }
            """;
        Assert.Equal([@"C:\Program Files (x86)\Steam", @"D:\SteamLibrary"], Parsers.SteamLibraries(vdf));

        const string acf = """
            "AppState"
            {
            	"appid"		"570"
            	"name"		"Dota 2"
            	"installdir"		"dota 2 beta"
            	"LastUpdated"		"1700000000"
            	"LastPlayed"		"1690000000"
            	"SizeOnDisk"		"40123456789"
            	// a comment
            	"UserConfig" { "language" "english" }
            }
            """;
        var g = Parsers.SteamManifest(acf)!;
        Assert.Equal("570", g.AppId);
        Assert.Equal("Dota 2", g.Name);
        Assert.Equal(40123456789, g.SizeOnDisk);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1690000000), g.LastPlayed);
    }

    [Fact]
    public void UserAssist_record_decodes_path_count_and_last_run()
    {
        string name = Parsers.Rot13(@"{6D809377-6AF0-444B-8957-A3773F02200E}\Adobe\Acrobat\Acrobat.exe");
        var data = new byte[72];
        BitConverter.GetBytes(7).CopyTo(data, 4);
        var when = new DateTimeOffset(2025, 1, 15, 9, 30, 0, TimeSpan.Zero);
        BitConverter.GetBytes(when.ToFileTime()).CopyTo(data, 60);
        var map = Parsers.KnownFolderGuids(@"C:\Program Files", @"C:\Program Files (x86)", @"C:\Windows", @"C:\Windows\System32", @"C:\L", @"C:\R", @"C:\U", @"C:\PD");
        var rec = Parsers.UserAssist(name, data, map)!;
        Assert.Equal(@"C:\Program Files\Adobe\Acrobat\Acrobat.exe", rec.Path);
        Assert.Equal(7, rec.RunCount);
        Assert.Equal(when, rec.LastRun);
        Assert.Null(Parsers.UserAssist(Parsers.Rot13("UEME_CTLSESSION"), data, map));
    }

    [Fact]
    public void Dism_component_store_analysis()
    {
        const string output = """
            Deployment Image Servicing and Management tool
            Version: 10.0.26100.1150

            Image Version: 10.0.26100.2314

            [===========================100.0%==========================]

            Component Store (WinSxS) information:

            Windows Explorer Reported Size of Component Store : 7.95 GB

            Actual Size of Component Store : 7.71 GB

                Shared with Windows : 5.69 GB
                Backups and Disabled Features : 1.82 GB
                Cache and Temporary Data :  205.26 MB

            Date of Last Cleanup : 2026-10-01 09:12:33

            Number of Reclaimable Packages : 3
            Component Store Cleanup Recommended : Yes

            The operation completed successfully.
            """;
        var cs = Parsers.DismAnalyze(output)!;
        Assert.Equal(3, cs.ReclaimablePackages);
        Assert.True(cs.CleanupRecommended);
        long expected = (long)(1.82 * 1024 * 1024 * 1024) + (long)(205.26 * 1024 * 1024);
        Assert.InRange(cs.ReclaimableBytes, expected - 1024, expected + 1024);
        Assert.Null(Parsers.DismAnalyze("Error: 740\nElevated permissions are required"));
    }

    [Fact]
    public void Docker_disk_usage()
    {
        const string output = """
            {"Active":"2","Reclaimable":"1.2GB (34%)","Size":"3.5GB","TotalCount":"10","Type":"Images"}
            {"Active":"0","Reclaimable":"512.3kB (100%)","Size":"512.3kB","TotalCount":"3","Type":"Containers"}
            {"Active":"0","Reclaimable":"8.73GB","Size":"8.73GB","TotalCount":"120","Type":"Build Cache"}
            """;
        var u = Parsers.DockerDf(output);
        Assert.Equal(3, u.Count);
        Assert.Equal(1_200_000_000, u[0].ReclaimableBytes);
        Assert.Equal(512_300, u[1].ReclaimableBytes);
        Assert.Equal(8_730_000_000, u.Single(x => x.Type == "Build Cache").ReclaimableBytes);
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\uninstall.exe\" /S", @"C:\Program Files\App\uninstall.exe", "/S")]
    [InlineData(@"C:\Program Files\App\unins000.exe /SILENT", @"C:\Program Files\App\unins000.exe", "/SILENT")]
    [InlineData("MsiExec.exe /X{12345678-1234-1234-1234-123456789012}", "MsiExec.exe", "/X{12345678-1234-1234-1234-123456789012}")]
    [InlineData(@"C:\Tools\remove.exe", @"C:\Tools\remove.exe", "")]
    public void Uninstall_commands_split_into_program_and_arguments(string cmd, string file, string args)
    {
        Assert.Equal((file, args), Parsers.SplitCommand(cmd));
    }

    [Fact]
    public void Superseded_dotnet_sdks_are_older_patches_in_a_band_and_released_previews()
    {
        var s = Parsers.SupersededSdks(["8.0.404", "8.0.416", "8.0.120", "9.0.308", "10.0.100-rc.2.25502.107", "10.0.101"]);
        var olds = s.Select(x => x.Old.Folder).ToList();
        Assert.Equal(["10.0.100-rc.2.25502.107", "8.0.404"], olds);
        Assert.Equal("8.0.416", s.Single(x => x.Old.Folder == "8.0.404").Newer.Folder);
    }

    [Fact]
    public void Superseded_drivers_never_include_one_in_use()
    {
        const string json = """
            [
             {"Driver":"oem10.inf","OriginalFileName":"C:\\Windows\\System32\\DriverStore\\FileRepository\\nv_dispi.inf_amd64_a\\nv_dispi.inf","ProviderName":"NVIDIA","ClassName":"Display","Version":"32.0.15.6094"},
             {"Driver":"oem22.inf","OriginalFileName":"C:\\Windows\\System32\\DriverStore\\FileRepository\\nv_dispi.inf_amd64_b\\nv_dispi.inf","ProviderName":"NVIDIA","ClassName":"Display","Version":"32.0.15.6603"},
             {"Driver":"oem31.inf","OriginalFileName":"C:\\Windows\\System32\\DriverStore\\FileRepository\\nv_dispi.inf_amd64_c\\nv_dispi.inf","ProviderName":"NVIDIA","ClassName":"Display","Version":"32.0.15.6614"},
             {"Driver":"oem5.inf","OriginalFileName":"C:\\Windows\\System32\\DriverStore\\FileRepository\\rt640x64.inf_amd64_d\\rt640x64.inf","ProviderName":"Realtek","ClassName":"Net","Version":"10.68.0.0"}
            ]
            """;
        var d = Parsers.Drivers(json);
        Assert.Equal(4, d.Count);
        var old = Parsers.SupersededDrivers(d, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "oem22.inf" });
        Assert.Equal(["oem10.inf"], old.Select(o => o.Old.Inf));                 // oem22 is in use, oem31 is newest
        Assert.Equal("oem31.inf", old[0].Newest.Inf);
    }

    [Fact]
    public void PowerShell_dates_in_both_formats_and_single_objects()
    {
        var a = Parsers.ShadowCopies("{\"ID\":\"{A}\",\"InstallDate\":\"\\/Date(1700000000000)\\/\",\"VolumeName\":\"\\\\\\\\?\\\\Volume{1}\\\\\"}");
        Assert.Single(a);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1700000000000), a[0].Created);
        var b = Parsers.ShadowCopies("[{\"ID\":\"{B}\",\"InstallDate\":\"2026-11-01T10:00:00+00:00\",\"VolumeName\":\"v\"},{\"ID\":\"{A}\",\"InstallDate\":\"2026-10-01T10:00:00+00:00\",\"VolumeName\":\"v\"}]");
        Assert.Equal(["{A}", "{B}"], b.Select(x => x.Id));                       // oldest first
    }

    [Fact]
    public void Extension_and_ide_folder_names()
    {
        Assert.Equal(("ms-python.python", new Version(2026, 10, 0), "-win32-x64"), EditorsPhase.ParseExtension("ms-python.python-2026.10.0-win32-x64"));
        Assert.Equal("esbenp.prettier-vscode", EditorsPhase.ParseExtension("esbenp.prettier-vscode-11.0.0")!.Value.Id);
        Assert.Null(EditorsPhase.ParseExtension("not-an-extension"));
        Assert.Equal(("Rider", new Version(2026, 1)), EditorsPhase.ParseIdeFolder("Rider2026.1"));
        Assert.Equal(("AndroidStudio", new Version(2024, 2)), EditorsPhase.ParseIdeFolder("AndroidStudio2024.2"));
        Assert.Equal(@"C:\Users\x\proj", EditorsPhase.FileUriToPath("file:///c%3A/Users/x/proj"));
        Assert.Null(EditorsPhase.FileUriToPath("vscode-remote://wsl+Ubuntu/home/x"));
        Assert.Equal(new Version(4, 41, 105), LeftoversPhase.SquirrelVersion("Slack-4.41.105-full.nupkg"));
    }

    [Fact]
    public void Installer_names_reduce_to_the_words_that_name_the_app()
    {
        Assert.Equal(["Zoom"], HomeWalkPhase.Tokens("ZoomInstallerFull"));
        Assert.Equal(["VSCode"], HomeWalkPhase.Tokens("VSCodeUserSetup-x64-1.95.3"));
        Assert.Equal(["Docker"], HomeWalkPhase.Tokens("Docker Desktop Installer"));
    }

    [Fact]
    public void Sizes_as_windows_tools_print_them()
    {
        Assert.Equal(1024L * 1024 * 1024, Parsers.Bytes1024("1 GB"));
        Assert.Equal(0, Parsers.Bytes1024("0 bytes"));
        Assert.Equal((long)(205.26 * 1024 * 1024), Parsers.Bytes1024("205.26 MB"));
        Assert.Equal("1.50 GB", Reporting.Format.Bytes(3L << 29));
        Assert.Equal("512 bytes", Reporting.Format.Bytes(512));
    }
}
