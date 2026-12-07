using ArkCleanup.Model;
using ArkCleanup.Policy;
using ArkCleanup.Sample;
using ArkCleanup.Scanning;

namespace ArkCleanup.Tests;

public class ScannerTests
{
    private static Finding? Find(ScanResult r, string rule) => r.Findings.FirstOrDefault(f => f.RuleId == rule);
    private static IEnumerable<Finding> All(ScanResult r, string rule) => r.Findings.Where(f => f.RuleId == rule);

    [Fact]
    public void Temp_counts_only_items_untouched_for_the_minimum_age()
    {
        using var t = new TestTree();
        t.File(Path.Combine(t.F.Temp, "old.tmp"), 300_000, ageDays: 10);
        t.Dir(Path.Combine(t.F.Temp, "oldDir"), 2, 300_000, ageDays: 5);
        t.File(Path.Combine(t.F.Temp, "new.tmp"), 300_000, ageDays: 0);
        var mixed = t.Dir(Path.Combine(t.F.Temp, "mixedDir"), 2, 300_000, ageDays: 30);
        t.File(Path.Combine(mixed, "fresh.log"), 10, ageDays: 0);         // one new file keeps the whole folder

        var temp = Find(t.Scan(), "win.temp");
        Assert.NotNull(temp);
        var names = temp!.Paths.Select(p => Path.GetFileName(p.Path)).ToList();
        Assert.Contains("old.tmp", names);
        Assert.Contains("oldDir", names);
        Assert.DoesNotContain("new.tmp", names);
        Assert.DoesNotContain("mixedDir", names);
        Assert.Equal(Tier.Safe, temp.Tier);
        Assert.All(temp.Paths, p => Assert.Equal(RemoveMode.Whole, p.Mode));
    }

    [Fact]
    public void Chromium_profiles_become_one_finding_each_with_the_names_people_gave_them()
    {
        using var t = new TestTree();
        string ud = t.L(@"Google\Chrome\User Data");
        t.Dir(Path.Combine(ud, "Default", "Cache", "Cache_Data"), 3, 500_000);
        t.Dir(Path.Combine(ud, "Default", "Code Cache", "js"), 3, 500_000);
        t.File(Path.Combine(ud, "Default", "Preferences"), content: "{}");
        t.Dir(Path.Combine(ud, "Profile 2", "GPUCache"), 3, 500_000);
        t.File(Path.Combine(ud, "Profile 2", "Preferences"), content: "{}");
        t.File(Path.Combine(ud, "Default", "Login Data"), 100_000);       // passwords: never part of a finding
        t.File(Path.Combine(ud, "Local State"), content: "{\"profile\":{\"info_cache\":{\"Default\":{\"name\":\"Alex\"},\"Profile 2\":{\"name\":\"Work\"}}}}");

        var r = t.Scan();
        var chrome = All(r, "browser.google-chrome.profile").ToList();
        Assert.Equal(2, chrome.Count);
        Assert.All(chrome, f => Assert.Equal("Google Chrome", f.Owner));
        Assert.Contains(chrome, f => f.Detail.StartsWith("Alex (Default)", StringComparison.Ordinal));
        Assert.Contains(chrome, f => f.Detail.StartsWith("Work (Profile 2)", StringComparison.Ordinal));
        Assert.All(chrome.SelectMany(f => f.Paths), p => Assert.Equal(RemoveMode.Contents, p.Mode));
        Assert.DoesNotContain(r.Findings.SelectMany(f => f.Paths), p => p.Path.Contains("Login Data", StringComparison.Ordinal));
        // The generic app-data search must not report Chrome's caches a second time.
        Assert.DoesNotContain(r.Findings, f => f.RuleId.StartsWith("appdata.", StringComparison.Ordinal) && f.Paths.Any(p => p.Path.Contains("Chrome", StringComparison.Ordinal)));
    }

    [Fact]
    public void App_caches_are_found_by_name_inside_any_apps_data()
    {
        using var t = new TestTree();
        t.Dir(t.R(@"Slack\Cache\Cache_Data"), 3, 500_000);
        t.Dir(t.R(@"Slack\Service Worker\CacheStorage"), 3, 500_000);
        t.Dir(t.R(@"Slack\Service Worker\Database"), 3, 500_000);         // not a cache
        t.Dir(t.R(@"SomeApp\logs"), 3, 500_000);                          // f0.bin… are not logs
        var logs = t.R(@"Other\logs");
        for (int i = 0; i < 4; i++) t.File(Path.Combine(logs, $"app{i}.log"), 400_000);

        var r = t.Scan();
        Assert.Contains(r.Findings, f => f.RuleId == "appdata.cache" && f.Paths[0].Path.EndsWith(Path.Combine("Slack", "Cache"), StringComparison.Ordinal));
        Assert.Contains(r.Findings, f => f.RuleId == "appdata.sw-cache");
        Assert.DoesNotContain(r.Findings, f => f.Paths.Any(p => p.Path.Contains("Database", StringComparison.Ordinal)));
        Assert.Contains(r.Findings, f => f.RuleId == "appdata.logs" && f.Paths[0].Path == logs);
        Assert.DoesNotContain(r.Findings, f => f.RuleId == "appdata.logs" && f.Paths[0].Path.Contains("SomeApp", StringComparison.Ordinal));
        Assert.Equal("Slack", r.Findings.First(f => f.RuleId == "appdata.cache").Owner);
    }

    [Fact]
    public void Build_output_needs_a_marker_next_to_it()
    {
        using var t = new TestTree();
        string proj = Path.Combine(t.F.Documents, "Projects", "billing-api");
        t.File(Path.Combine(proj, "billing-api.csproj"), content: "<Project/>", ageDays: 40);
        t.Dir(Path.Combine(proj, "bin", "Debug"), 3, 600_000, ageDays: 40);
        t.Dir(Path.Combine(proj, "obj"), 3, 600_000, ageDays: 40);
        t.Dir(Path.Combine(t.F.Documents, "scripts", "bin"), 3, 600_000);   // a bin folder with no project next to it
        string web = Path.Combine(t.F.Documents, "web-shop");
        t.File(Path.Combine(web, "package.json"), content: "{}");
        t.Dir(Path.Combine(web, "node_modules", "react"), 3, 600_000);
        t.File(Path.Combine(t.F.Documents, "lab", ".venv", "pyvenv.cfg"), content: "home=x");
        t.Dir(Path.Combine(t.F.Documents, "lab", ".venv", "Lib"), 3, 600_000);

        var r = t.Scan();
        var arts = r.Findings.Where(f => f.Category == "dev-artifact").ToList();
        Assert.Contains(arts, f => f.RuleId == "home.artifact.bin" && f.Owner == "Project: billing-api");
        Assert.Contains(arts, f => f.RuleId == "home.artifact.obj");
        Assert.Contains(arts, f => f.RuleId == "home.artifact.node_modules" && f.Owner == "Project: web-shop");
        Assert.Contains(arts, f => f.RuleId == "home.artifact.venv");
        Assert.DoesNotContain(arts, f => f.Paths[0].Path.Contains("scripts", StringComparison.Ordinal));
        Assert.Contains(arts.First(f => f.RuleId == "home.artifact.bin").Evidence, e => e.Contains("40 days", StringComparison.Ordinal));
        Assert.Contains(arts.First(f => f.RuleId == "home.artifact.node_modules").Evidence, e => e.Contains("rebuilt", StringComparison.Ordinal));
    }

    [Fact]
    public void Downloads_installers_archives_and_forgotten_files()
    {
        using var t = new TestTree();
        t.File(Path.Combine(t.F.Downloads, "ZoomInstallerFull.exe"), 1_200_000, ageDays: 30);
        t.File(Path.Combine(t.F.Downloads, "NewThing-Setup.exe"), 1_200_000, ageDays: 1);
        t.File(Path.Combine(t.F.Downloads, "photos.zip"), 1_200_000, ageDays: 60);
        t.File(Path.Combine(t.F.Downloads, "photos", "a.jpg"), 1000);
        t.File(Path.Combine(t.F.Downloads, "report.pdf"), 11_000_000, ageDays: 400);
        var system = new StubInspector { Apps = ["Zoom Workplace"] };

        var r = t.Scan(system: system);
        var installer = Find(r, "home.downloads.installer");
        Assert.NotNull(installer);
        Assert.EndsWith("ZoomInstallerFull.exe", installer!.Paths[0].Path, StringComparison.Ordinal);
        Assert.Contains(installer.Evidence, e => e.Contains("Zoom Workplace", StringComparison.Ordinal));
        Assert.DoesNotContain(r.Findings, f => f.Paths.Any(p => p.Path.EndsWith("NewThing-Setup.exe", StringComparison.Ordinal)));
        Assert.Contains(Find(r, "home.downloads.archive")!.Evidence, e => e.Contains("unpacked", StringComparison.Ordinal));
        Assert.Equal(Tier.Review, Find(r, "home.downloads.stale")!.Tier);
    }

    [Fact]
    public void Duplicates_keep_the_copy_in_your_own_folders()
    {
        using var t = new TestTree();
        var content = new string('x', 200_000);
        string keep = t.File(Path.Combine(t.F.Videos, "holiday.mp4"), content: content, ageDays: 300);
        string dupe = t.File(Path.Combine(t.F.Downloads, "holiday (1).mp4"), content: content, ageDays: 2);
        t.File(Path.Combine(t.F.Downloads, "other.mp4"), content: new string('y', 200_000));

        var d = All(t.Scan(), "home.duplicate").ToList();
        Assert.Single(d);
        Assert.Equal(dupe, d[0].Paths[0].Path);
        Assert.Equal(keep, d[0].Twin);
    }

    [Fact]
    public void Editors_old_extensions_orphaned_workspaces_and_old_ide_versions()
    {
        using var t = new TestTree();
        t.Dir(t.H(@".vscode\extensions\ms-python.python-2025.2.0-win32-x64"), 2, 200_000);
        t.Dir(t.H(@".vscode\extensions\ms-python.python-2026.10.0-win32-x64"), 2, 200_000);
        t.Dir(t.H(@".vscode\extensions\esbenp.prettier-vscode-11.0.0"), 2, 200_000);
        string gone = Path.Combine(t.Base, "no-such-project");
        t.File(t.R(@"Code\User\workspaceStorage\abc\workspace.json"), content: "{\"folder\":\"file://" + SampleMachine.ToUriPath(gone) + "\"}");
        t.Dir(t.R(@"Code\User\workspaceStorage\abc\state"), 2, 200_000);
        string here = t.F.Documents;
        t.File(t.R(@"Code\User\workspaceStorage\def\workspace.json"), content: "{\"folder\":\"file://" + SampleMachine.ToUriPath(here) + "\"}");
        t.Dir(t.R(@"Code\User\workspaceStorage\def\state"), 2, 200_000);
        t.Dir(t.L(@"JetBrains\Rider2025.1\caches"), 3, 600_000, ageDays: 100);
        t.Big(t.L(@"JetBrains\Rider2026.1\caches\index.dat"), 80L << 20);

        var r = t.Scan();
        var ext = All(r, "editor.old-extension").ToList();
        Assert.Single(ext);
        Assert.Contains("2025.2.0", ext[0].Paths[0].Path, StringComparison.Ordinal);
        var orphan = Find(r, "editor.orphaned-workspace");
        Assert.NotNull(orphan);
        Assert.Single(orphan!.Paths);
        Assert.EndsWith("abc", orphan.Paths[0].Path, StringComparison.Ordinal);
        var oldIde = Find(r, "editor.ide-old-local");
        Assert.NotNull(oldIde);
        Assert.Contains("Rider2025.1", oldIde!.Paths[0].Path, StringComparison.Ordinal);
        Assert.Equal(Tier.Safe, oldIde.Tier);
        Assert.Contains(r.Findings, f => f.RuleId == "editor.ide-index" && f.Paths[0].Path.Contains("Rider2026.1", StringComparison.Ordinal));
    }

    [Fact]
    public void Classic_teams_data_is_a_leftover_only_when_classic_teams_is_gone()
    {
        using var t = new TestTree();
        t.Dir(t.R(@"Microsoft\Teams\IndexedDB"), 3, 600_000);
        Assert.NotNull(Find(t.Scan(), "leftover.teams-classic"));
        t.File(t.L(@"Microsoft\Teams\Update.exe"), 1000);
        Assert.Null(Find(t.Scan(), "leftover.teams-classic"));
    }

    [Fact]
    public void Exclusions_policy_tiers_and_hidden_items_are_honoured()
    {
        using var t = new TestTree();
        t.Dir(t.L("npm-cache"), 3, 600_000);
        t.Dir(t.L(@"pip\Cache"), 3, 600_000);
        t.File(Path.Combine(t.F.Videos, "big.mov"), 3_500_000);
        var baseline = t.Scan();
        Assert.NotNull(Find(baseline, "dev.npm"));
        Assert.NotNull(Find(baseline, "home.large-media"));

        var policy = new ArkCleanupPolicy { DisabledRules = ["dev.npm"], MaxTier = Tier.Restorable, ExcludedPaths = [t.L("pip")] };
        var r = t.Scan(t.Options(policy));
        Assert.Null(Find(r, "dev.npm"));
        Assert.Null(Find(r, "dev.pip"));
        Assert.DoesNotContain(r.Findings, f => f.Tier == Tier.Review && f.Kind == FindingKind.Files);

        string hiddenId = Find(baseline, "home.large-media")!.Id;
        var hidden = t.Scan(t.Options() with { Hidden = new HashSet<string> { hiddenId } });
        Assert.Null(Find(hidden, "home.large-media"));
    }

    [Fact]
    public void Links_are_never_followed_or_counted()
    {
        TestEnv.RequireLinks();
        using var t = new TestTree();
        string precious = t.Dir(Path.Combine(t.Base, "elsewhere", "precious"), 3, 900_000);
        string cache = t.Dir(t.R(@"Slack\Cache"), 2, 600_000);
        Directory.CreateSymbolicLink(Path.Combine(cache, "link-to-precious"), precious);

        var f = t.Scan().Findings.First(x => x.RuleId == "appdata.cache");
        Assert.True(f.Bytes < 2_500_000, $"link target was counted: {f.Bytes}");
    }

    [Fact]
    public void Same_disk_gives_the_same_list_in_the_same_order()
    {
        using var t = new TestTree();
        t.Dir(t.L("npm-cache"), 3, 600_000);
        t.Dir(t.R(@"discord\Cache"), 3, 600_000);
        t.File(Path.Combine(t.F.Downloads, "a.msi"), 1_100_000, ageDays: 20);
        t.File(Path.Combine(t.F.Downloads, "b.msi"), 1_100_000, ageDays: 20);
        var a = t.Scan().Findings.Select(f => f.Id + f.Bytes).ToList();
        var b = t.Scan().Findings.Select(f => f.Id + f.Bytes).ToList();
        Assert.Equal(a, b);
    }

    [Fact]
    public void An_item_inside_another_item_is_reported_once_as_part_of_the_outer_one()
    {
        var outer = MakeFinding("a", "/x/cache", 100);
        var inner = MakeFinding("b", "/x/cache/sub", 40);
        var list = Scanner.Finalize([inner, outer]);
        Assert.Single(list);
        Assert.Equal("a", list[0].Id);
    }

    private static Finding MakeFinding(string id, string path, long bytes) => new()
    {
        Id = id, RuleId = id, Category = "app-cache", Tier = Tier.Safe, Title = "t", Owner = "o", Detail = path, What = "", After = "",
        Bytes = bytes, Paths = [new ItemPath(path, bytes, 1, true, DateTimeOffset.MinValue)], Action = ActionSpec.Remove(),
    };

    [Fact]
    public void Steam_caches_resolve_from_the_steam_folder_found_on_the_machine()
    {
        using var t = new TestTree();
        string steam = Path.Combine(t.F.ProgramFilesX86, "Steam");
        t.Dir(Path.Combine(steam, "appcache", "httpcache"), 3, 600_000);
        t.WithAppRoot("Steam", steam);
        Assert.NotNull(Find(t.Scan(), "app.steam.http"));
    }

    [Fact]
    public void Large_idle_app_data_is_pointed_out_but_not_when_part_of_it_is_handled_elsewhere()
    {
        using var t = new TestTree();
        t.Dir(t.R("OldGameStudio"), 4, 700_000, ageDays: 800);
        t.Dir(t.R(@"ActiveApp\data"), 4, 700_000, ageDays: 800);
        t.Dir(t.R(@"ActiveApp\Cache"), 1, 700_000, ageDays: 800);         // part of it is a cache found on its own
        var r = t.Scan();
        Assert.Contains(r.Findings, f => f.RuleId == "appdata.idle" && f.Paths[0].Path.EndsWith("OldGameStudio", StringComparison.Ordinal));
        Assert.DoesNotContain(r.Findings, f => f.RuleId == "appdata.idle" && f.Paths[0].Path.Contains("ActiveApp", StringComparison.Ordinal));
    }
}

/// <summary>A system inspector that only reports installed app names.</summary>
public sealed class StubInspector : ISystemInspector
{
    public IReadOnlyList<string> Apps { get; init; } = [];
    public IReadOnlyList<VolumeInfo> Volumes() => [new VolumeInfo("C:", "C:\\", 100, 10, true)];
    public IReadOnlyList<string> InstalledAppNames() => Apps;
    public IEnumerable<Finding> Inspect(ScanContext ctx) => [];
}

public class ExtraRootTests
{
    [Fact]
    public void A_whole_drive_added_as_an_extra_folder_never_walks_into_windows_or_program_files()
    {
        using var t = new TestTree();
        t.File(Path.Combine(t.F.Windows, "MEMORY.DMP"), 3_500_000);
        t.File(Path.Combine(t.F.ProgramFiles, "App", "huge.bin"), 3_500_000);
        t.File(Path.Combine(t.F.SystemDrive, "Data", "film.mkv"), 3_500_000);
        var r = t.Scan(t.Options() with { ExtraRoots = [t.F.SystemDrive] });
        Assert.Contains(r.Findings, f => f.Paths.Any(p => p.Path.EndsWith("film.mkv", StringComparison.Ordinal)));
        Assert.DoesNotContain(r.Findings, f => f.Paths.Any(p => p.Path.Contains("MEMORY.DMP", StringComparison.Ordinal) || p.Path.Contains("huge.bin", StringComparison.Ordinal)));
    }
}
