using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ArkCleanup.Catalogue;
using ArkCleanup.Policy;

namespace ArkCleanup.Tests;

/// <summary>Keeps the packaging files honest: one version, valid manifests, every asset present, policy templates in step with the code.</summary>
public partial class PackagingTests
{
    private static readonly string Root = FindRoot();

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ArkCleanup.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("ArkCleanup.slnx not found above the test folder.");
    }

    private static string P(params string[] parts) => Path.Combine([Root, .. parts]);

    private static string Version() =>
        XDocument.Load(P("Directory.Build.props")).Descendants("Version").Single().Value;

    [Fact]
    public void The_version_lives_only_in_Directory_Build_props()
    {
        string v = Version();
        Assert.Matches(@"^\d+\.\d+\.\d+$", v);
        Assert.Equal(v, Scanning.AppInfo.Version);
        // No other file may pin a version of ARK Cleanup itself.
        foreach (var file in new[] { P("packaging", "msix", "AppxManifest.xml"), P("packaging", "msi", "Package.wxs"), P("packaging", "msix", "ArkCleanup.appinstaller") })
        {
            string text = File.ReadAllText(file);
            Assert.DoesNotMatch(@"(?<![A-Za-z])Version=""\d+\.\d+\.\d+(\.\d+)?""", text);
        }
    }

    private static XDocument Manifest(string flavour, string arch = "x64")
    {
        string extra = flavour == "enterprise" ? "\n    <rescap:Capability Name=\"allowElevation\" />" : "";
        string text = File.ReadAllText(P("packaging", "msix", "AppxManifest.xml"))
            .Replace("$IDENTITY_NAME$", "Test.ArkCleanup", StringComparison.Ordinal).Replace("$PUBLISHER$", "CN=Test", StringComparison.Ordinal)
            .Replace("$PUBLISHER_DISPLAY$", "Test", StringComparison.Ordinal).Replace("$VERSION$", Version() + ".0", StringComparison.Ordinal)
            .Replace("$ARCH$", arch, StringComparison.Ordinal).Replace("$EXTRA_CAPABILITIES$", extra, StringComparison.Ordinal);
        var doc = XDocument.Parse(text);
        // Every token is filled (the comment at the top may still mention them by name).
        Assert.DoesNotContain(doc.Descendants().Attributes(), a => a.Value.Contains('$', StringComparison.Ordinal));
        Assert.DoesNotContain(doc.Descendants().Where(e => !e.HasElements), e => e.Value.Contains('$', StringComparison.Ordinal));
        return doc;
    }

    [Fact]
    public void Msix_manifests_are_well_formed_and_only_the_enterprise_one_may_elevate()
    {
        XNamespace f = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
        XNamespace rescap = "http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities";
        var store = Manifest("store");
        var ent = Manifest("enterprise");
        var caps = (XDocument d) => d.Descendants(rescap + "Capability").Select(c => (string)c.Attribute("Name")!).ToList();
        Assert.Equal(["runFullTrust"], caps(store));
        Assert.Equal(["runFullTrust", "allowElevation"], caps(ent));
        Assert.DoesNotContain(store.Descendants(f + "Capability"), c => ((string?)c.Attribute("Name"))?.StartsWith("internet", StringComparison.Ordinal) == true);
        var identity = store.Descendants(f + "Identity").Single();
        Assert.Equal(Version() + ".0", (string)identity.Attribute("Version")!);
        var apps = store.Descendants(f + "Application").Select(a => (string)a.Attribute("Executable")!).ToList();
        Assert.Equal(["ArkCleanup.exe", "ark-cleanup-cli.exe"], apps);
        Assert.Equal("ArkCleanup", XDocument.Load(P("src", "ArkCleanup.App", "ArkCleanup.App.csproj")).Descendants("AssemblyName").Single().Value);
        Assert.Equal("ark-cleanup-cli", XDocument.Load(P("src", "ArkCleanup.Cli", "ArkCleanup.Cli.csproj")).Descendants("AssemblyName").Single().Value);
    }

    [Fact]
    public void Every_asset_the_manifest_names_exists_at_the_right_size()
    {
        var doc = Manifest("store");
        var names = doc.Descendants().Attributes().Where(a => a.Value.StartsWith(@"Assets\", StringComparison.Ordinal)).Select(a => a.Value)
            .Concat(doc.Descendants().Where(e => e.Name.LocalName == "Logo").Select(e => e.Value)).Distinct().ToList();
        Assert.NotEmpty(names);
        var expected = new Dictionary<string, (int W, int H)>
        {
            ["StoreLogo.png"] = (50, 50), ["Square44x44Logo.png"] = (44, 44), ["Square150x150Logo.png"] = (150, 150),
            ["Wide310x150Logo.png"] = (310, 150), ["SmallTile.png"] = (71, 71), ["LargeTile.png"] = (310, 310), ["SplashScreen.png"] = (620, 300),
        };
        foreach (var n in names)
        {
            string file = P("packaging", "msix", n.Replace('\\', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(file), $"missing {n}");
            var (w, h) = PngSize(file);
            Assert.Equal(expected[Path.GetFileName(file)], (w, h));
            var (w2, h2) = PngSize(Path.ChangeExtension(file, null) + ".scale-200.png");
            Assert.Equal((w * 2, h * 2), (w2, h2));
        }
        foreach (var t in new[] { 16, 24, 32, 48, 256 })
            Assert.Equal((t, t), PngSize(P("packaging", "msix", "Assets", $"Square44x44Logo.targetsize-{t}_altform-unplated.png")));
        Assert.True(File.Exists(P("packaging", "brand", "ark-cleanup.ico")));
        Assert.True(File.Exists(P("src", "ArkCleanup.App", "Assets", "ark-cleanup.ico")));
    }

    private static (int W, int H) PngSize(string file)
    {
        var b = File.ReadAllBytes(file);
        Assert.True(b.Length > 24 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G', $"{file} is not a PNG");
        int W(int o) => (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3];
        return (W(16), W(20));
    }

    [Fact]
    public void Msi_source_is_well_formed_and_installs_both_programs()
    {
        var wxs = XDocument.Load(P("packaging", "msi", "Package.wxs"));
        XNamespace w = "http://wixtoolset.org/schemas/v4/wxs";
        var pkg = wxs.Root!.Element(w + "Package")!;
        Assert.Equal("perMachine", (string)pkg.Attribute("Scope")!);
        Assert.Equal("37F0BB18-A5CA-48C6-BBD0-7474251A3BDE", (string)pkg.Attribute("UpgradeCode")!);   // never changes
        Assert.Contains(wxs.Descendants(w + "Shortcut"), s => ((string)s.Attribute("Target")!).EndsWith("ArkCleanup.exe", StringComparison.Ordinal));
        Assert.Contains(wxs.Descendants(w + "RegistryKey"), k => ((string)k.Attribute("Key")!).EndsWith(@"EventLog\Application\ARK Cleanup", StringComparison.Ordinal));
    }

    [Fact]
    public void Group_policy_template_matches_the_code_and_its_language_file()
    {
        XNamespace ns = "http://schemas.microsoft.com/GroupPolicy/2006/07/PolicyDefinitions";
        var admx = XDocument.Load(P("packaging", "policy", "ArkCleanup.admx"));
        var adml = XDocument.Load(P("packaging", "policy", "en-US", "ArkCleanup.adml"));
        string admxText = File.ReadAllText(P("packaging", "policy", "ArkCleanup.admx"));

        var strings = adml.Descendants(ns + "string").Select(s => (string)s.Attribute("id")!).ToHashSet();
        var presentations = adml.Descendants(ns + "presentation").Select(s => (string)s.Attribute("id")!).ToHashSet();
        foreach (Match m in StringRef().Matches(admxText)) Assert.Contains(m.Groups[1].Value, strings);
        foreach (Match m in PresentationRef().Matches(admxText)) Assert.Contains(m.Groups[1].Value, presentations);
        var refIds = adml.Descendants().Attributes("refId").Select(a => a.Value).ToHashSet();
        foreach (var el in admx.Descendants(ns + "elements").Elements()) Assert.Contains((string)el.Attribute("id")!, refIds);

        // Every value the code reads is written by some policy, under the key the code reads.
        var written = admx.Descendants().Attributes("valueName").Select(a => a.Value)
            .Concat(admx.Descendants(ns + "list").Select(l => ((string)l.Attribute("key")!).Split('\\').Last())).ToHashSet();
        var read = typeof(ArkCleanupPolicy).GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name).Where(n => n != "Managed").ToList();
        foreach (var name in read) Assert.Contains(name, written);
        Assert.All(admx.Descendants(ns + "policy"), p => Assert.Equal(ArkCleanupPolicy.RegistryKey, (string)p.Attribute("key")!));
    }

    [GeneratedRegex(@"\$\(string\.([A-Za-z0-9_]+)\)")]
    private static partial Regex StringRef();

    [GeneratedRegex(@"\$\(presentation\.([A-Za-z0-9_]+)\)")]
    private static partial Regex PresentationRef();

    [Fact]
    public void Every_rule_has_a_known_category_and_a_unique_id()
    {
        Assert.Equal(LocationRules.All.Count, LocationRules.All.Select(r => r.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.All(LocationRules.All, r => Assert.True(Categories.Exists(r.Category), r.Id));
        Assert.All(Inspection.SystemCatalogue.Tasks, t => Assert.True(Categories.Exists(t.Category), t.Task));
        Assert.All(Inspection.SystemCatalogue.Tasks, t => Assert.Contains(t.Task, Elevation.SystemTaskIds.All));
    }

    [Fact]
    public void Store_listing_screenshots_and_privacy_policy_exist()
    {
        Assert.True(File.Exists(P("store", "listing.md")));
        // One privacy policy for every app, served with the Android web app; the listing and the app both point at its Windows section.
        const string privacyUrl = "https://ark-cleanup-android.immanuel.co/privacy.html#windows";
        Assert.Contains(privacyUrl, File.ReadAllText(P("store", "listing.md")));
        Assert.Contains(privacyUrl, File.ReadAllText(P("src", "ArkCleanup.App", "ViewModels", "PageViewModels.cs")));
        var policy = P("..", "android-cleanup", "pwa-app", "app", "privacy.html");
        if (File.Exists(policy)) Assert.Contains("<section id=\"windows\"", File.ReadAllText(policy));     // absent only when win-cleanup is built on its own
        var shots = Directory.GetFiles(P("store", "screenshots"), "*.png");
        Assert.True(shots.Length >= 4, "run the UI tests with ARK_CLEANUP_SHOTS and copy store/*.png");
        Assert.All(shots, s => Assert.True(PngSize(s).W >= 1366 && PngSize(s).H >= 768, s));     // Partner Center minimum
    }
}

public class MacPackagingTests
{
    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ArkCleanup.slnx"))) dir = dir.Parent;
        return dir!.FullName;
    }

    [Fact]
    public void The_macOS_msi_source_matches_the_windows_one()
    {
        var wixl = System.Xml.Linq.XDocument.Load(Path.Combine(Root(), "packaging", "mac", "ArkCleanup.wixl.wxs"));
        System.Xml.Linq.XNamespace w3 = "http://schemas.microsoft.com/wix/2006/wi";
        var product = wixl.Root!.Element(w3 + "Product")!;
        Assert.Equal("37F0BB18-A5CA-48C6-BBD0-7474251A3BDE", (string)product.Attribute("UpgradeCode")!);
        Assert.Equal("perMachine", (string)product.Element(w3 + "Package")!.Attribute("InstallScope")!);
        Assert.Contains(wixl.Descendants(w3 + "Shortcut"), s => ((string)s.Attribute("Target")!).EndsWith("ArkCleanup.exe", StringComparison.Ordinal));
        Assert.Contains(wixl.Descendants(w3 + "RegistryKey"), k => ((string)k.Attribute("Key")!).EndsWith(@"EventLog\Application\ARK Cleanup", StringComparison.Ordinal));
    }

    [Fact]
    public void The_macOS_build_script_is_valid_bash()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "bash syntax check runs on macOS/Linux");
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("bash", ["-n", Path.Combine(Root(), "packaging", "mac", "build.sh")]) { RedirectStandardError = true })!;
        string err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, err);
    }
}
