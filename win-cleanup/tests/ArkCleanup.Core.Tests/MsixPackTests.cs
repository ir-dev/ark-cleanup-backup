using System.Xml.Linq;
using ArkCleanup.Tools.MsixPack;

namespace ArkCleanup.Tests;

/// <summary>The macOS/Linux MSIX packer (tools/MsixPack): valid packages, tamper detection, refusals, determinism.</summary>
public class MsixPackTests
{
    private static string Root => Path.GetDirectoryName(Path.GetDirectoryName(typeof(MsixPackTests).Assembly.Location)!) is string d
        ? FindRoot(d) : throw new InvalidOperationException();

    private static string FindRoot(string start)
    {
        var dir = new DirectoryInfo(start);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ArkCleanup.slnx"))) dir = dir.Parent;
        return dir!.FullName;
    }

    /// <summary>A minimal PE file whose header says <paramref name="machine"/> (0x8664 x64, 0xAA64 arm64).</summary>
    private static byte[] Pe(ushort machine)
    {
        var b = new byte[512];
        b[0] = (byte)'M'; b[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(b, 0x3C);
        b[0x80] = (byte)'P'; b[0x81] = (byte)'E';
        BitConverter.GetBytes(machine).CopyTo(b, 0x84);
        return b;
    }

    private static string Layout(string arch = "x64", ushort machine = 0x8664, bool fillTokens = true)
    {
        string dir = Path.Combine(Path.GetTempPath(), "ark-cleanup-msix-tests", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "ArkCleanup.exe"), Pe(machine));
        File.WriteAllBytes(Path.Combine(dir, "ark-cleanup-cli.exe"), Pe(machine));
        var big = new byte[200_000];
        new Random(7).NextBytes(big);
        File.WriteAllBytes(Path.Combine(dir, "payload.bin"), big);                   // 4 blocks
        File.WriteAllText(Path.Combine(dir, "My File.txt"), "space in the name");
        foreach (var f in Directory.GetFiles(Path.Combine(Root, "packaging", "msix", "Assets")))
        {
            Directory.CreateDirectory(Path.Combine(dir, "Assets"));
            File.Copy(f, Path.Combine(dir, "Assets", Path.GetFileName(f)));
        }
        string m = File.ReadAllText(Path.Combine(Root, "packaging", "msix", "AppxManifest.xml"));
        if (fillTokens)
            m = m.Replace("$IDENTITY_NAME$", "Test.ArkCleanup", StringComparison.Ordinal).Replace("$PUBLISHER$", "CN=Test", StringComparison.Ordinal)
                 .Replace("$PUBLISHER_DISPLAY$", "Test", StringComparison.Ordinal).Replace("$VERSION$", "1.2.3.0", StringComparison.Ordinal)
                 .Replace("$ARCH$", arch, StringComparison.Ordinal).Replace("$EXTRA_CAPABILITIES$", "", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(dir, "AppxManifest.xml"), m);
        return dir;
    }

    [Fact]
    public void A_packed_layout_verifies_and_its_block_map_describes_every_file()
    {
        string layout = Layout();
        string pkg = Path.Combine(layout, "..", Path.GetFileName(layout) + ".msix");
        MsixPackage.Pack(layout, pkg);
        Assert.Contains("OK", MsixPackage.Verify(pkg), StringComparison.Ordinal);

        var entries = ZipReader.Read(pkg);
        Assert.Contains(entries, e => e.Name == "My%20File.txt");                   // OPC part names are percent-encoded
        Assert.Equal(8, entries.Single(e => e.Name == "AppxBlockMap.xml").Method);   // deflated, as makeappx writes it
        Assert.Equal(8, entries.Single(e => e.Name == "[Content_Types].xml").Method);
        Assert.All(entries.Where(e => !e.Name.StartsWith('[') && e.Name != "AppxBlockMap.xml"), e => Assert.Equal(0, e.Method));
        var map = XDocument.Parse(System.Text.Encoding.UTF8.GetString(ZipReader.Data(pkg, entries.Single(e => e.Name == "AppxBlockMap.xml"))));
        XNamespace bm = "http://schemas.microsoft.com/appx/2010/blockmap";
        var payload = map.Root!.Elements(bm + "File").Single(f => (string)f.Attribute("Name")! == "payload.bin");
        Assert.Equal(4, payload.Elements(bm + "Block").Count());
        Assert.Equal(30 + "payload.bin".Length, (int)payload.Attribute("LfhSize")!);
        Assert.Contains(map.Root.Elements(bm + "File"), f => (string)f.Attribute("Name")! == @"Assets\StoreLogo.png");
        Assert.Contains(map.Root.Elements(bm + "File"), f => (string)f.Attribute("Name")! == "AppxManifest.xml");
        Assert.EndsWith("HashMethod=\"http://www.w3.org/2001/04/xmlenc#sha256\">",
            System.Text.Encoding.UTF8.GetString(ZipReader.Data(pkg, entries.Single(e => e.Name == "AppxBlockMap.xml"))).Split("<File")[0], StringComparison.Ordinal);
    }

    [Fact]
    public void A_changed_byte_inside_the_package_is_caught()
    {
        string layout = Layout();
        string pkg = layout + ".msix";
        MsixPackage.Pack(layout, pkg);
        var entry = ZipReader.Read(pkg).Single(e => e.Name == "payload.bin");
        var bytes = File.ReadAllBytes(pkg);
        bytes[entry.Offset + entry.LfhSize + 70_000] ^= 0xFF;                       // inside the second block
        File.WriteAllBytes(pkg, bytes);
        var ex = Assert.Throws<InvalidDataException>(() => MsixPackage.Verify(pkg));
        Assert.Contains("block 1", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Packing_refuses_a_manifest_that_does_not_match_the_layout()
    {
        Assert.Contains("built for x64", Assert.Throws<InvalidDataException>(() => MsixPackage.Pack(Layout(arch: "arm64"), Path.GetTempFileName())).Message, StringComparison.Ordinal);
        Assert.Contains("Unfilled token", Assert.Throws<InvalidDataException>(() => MsixPackage.Pack(Layout(fillTokens: false), Path.GetTempFileName())).Message, StringComparison.Ordinal);
        string missing = Layout();
        File.Delete(Path.Combine(missing, "ark-cleanup-cli.exe"));
        Assert.Contains("ark-cleanup-cli.exe", Assert.Throws<InvalidDataException>(() => MsixPackage.Pack(missing, Path.GetTempFileName())).Message, StringComparison.Ordinal);
        Assert.Equal("arm64", MsixPackage.PeMachine(WriteTemp(Pe(0xAA64))));
    }

    [Fact]
    public void The_same_layout_always_gives_the_same_bytes()
    {
        string layout = Layout();
        MsixPackage.Pack(layout, layout + ".a.msix");
        MsixPackage.Pack(layout, layout + ".b.msix");
        Assert.Equal(File.ReadAllBytes(layout + ".a.msix"), File.ReadAllBytes(layout + ".b.msix"));
    }

    private static string WriteTemp(byte[] b)
    {
        string p = Path.GetTempFileName();
        File.WriteAllBytes(p, b);
        return p;
    }
}
