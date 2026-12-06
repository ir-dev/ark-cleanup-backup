using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace ArkCleanup.Tools.MsixPack;

/// <summary>
/// msixpack LAYOUT_DIR OUTPUT.msix — packs a folder (with AppxManifest.xml at its root) into an MSIX package.
/// msixpack --check PACKAGE.msix — re-reads a package and verifies every block hash against its block map.
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            if (args.Length == 2 && args[0] == "--check")
            {
                var report = MsixPackage.Verify(args[1]);
                Console.WriteLine(report);
                return 0;
            }
            if (args.Length != 2) { Console.Error.WriteLine("usage: msixpack LAYOUT_DIR OUTPUT.msix | msixpack --check PACKAGE.msix"); return 2; }
            var summary = MsixPackage.Pack(args[0], args[1]);
            Console.WriteLine(summary);
            return 0;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException)
        {
            Console.Error.WriteLine("msixpack: " + ex.Message);
            return 1;
        }
    }
}

/// <summary>Writes and checks MSIX packages (the APPX/MSIX OPC format, stored entries).</summary>
public static class MsixPackage
{
    private const int BlockSize = 65536;
    private const string BlockMapNs = "http://schemas.microsoft.com/appx/2010/blockmap";
    private const string ManifestNs = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
    private static readonly DateTime Stamp = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);   // fixed: the same layout gives the same bytes

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["exe"] = "application/x-msdownload", ["dll"] = "application/x-msdownload", ["png"] = "image/png", ["ico"] = "image/vnd.microsoft.icon",
        ["json"] = "application/json", ["xml"] = "text/xml", ["txt"] = "text/plain", ["pri"] = "application/octet-stream",
    };

    private sealed record Part(string FullPath, string WindowsName, string ZipName, long Size);

    public static string Pack(string layoutDir, string output)
    {
        string layout = Path.GetFullPath(layoutDir);
        string manifestPath = Path.Combine(layout, "AppxManifest.xml");
        if (!File.Exists(manifestPath)) throw new InvalidDataException("No AppxManifest.xml at the root of the layout.");
        var manifest = XDocument.Load(manifestPath);
        CheckManifest(manifest, layout);

        var parts = Directory.EnumerateFiles(layout, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(layout, f))
            .Where(r => !Reserved(r))
            .OrderBy(r => r.Equals("AppxManifest.xml", StringComparison.Ordinal) ? 1 : 0)   // payload first, the manifest last, like makeappx
            .ThenBy(r => r, StringComparer.Ordinal)
            .Select(r => new Part(Path.Combine(layout, r), r.Replace('/', '\\'), Encode(r.Replace('\\', '/')), new FileInfo(Path.Combine(layout, r)).Length))
            .ToList();
        if (parts.Any(p => p.Size >= uint.MaxValue)) throw new InvalidDataException("A file of 4 GiB or more needs ZIP64, which msixpack does not write.");

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        using var zip = new ZipWriter(File.Create(output));
        // Attribute order as makeappx writes it (xmlns first, HashMethod last): some tools read HashMethod textually.
        var blockMap = new XElement(XName.Get("BlockMap", BlockMapNs), new XAttribute("xmlns", BlockMapNs), new XAttribute("HashMethod", "http://www.w3.org/2001/04/xmlenc#sha256"));
        foreach (var part in parts)
        {
            var hashes = new List<string>();
            int lfh = zip.Add(part.ZipName, part.FullPath, block => hashes.Add(Convert.ToBase64String(SHA256.HashData(block))));
            var file = new XElement(XName.Get("File", BlockMapNs), new XAttribute("Name", part.WindowsName), new XAttribute("Size", part.Size), new XAttribute("LfhSize", lfh));
            foreach (var h in hashes) file.Add(new XElement(XName.Get("Block", BlockMapNs), new XAttribute("Hash", h)));
            blockMap.Add(file);
        }
        // Deflated, as makeappx writes them: signing tools replace these two parts and keep the original method.
        zip.AddBytes("AppxBlockMap.xml", Xml(new XDocument(new XDeclaration("1.0", "UTF-8", "no"), blockMap)), deflate: true);
        zip.AddBytes("[Content_Types].xml", Xml(ContentTypesDoc(parts)), deflate: true);
        zip.Finish();

        var id = manifest.Root!.Element(XName.Get("Identity", ManifestNs))!;
        return $"{output}: {parts.Count} files, {new FileInfo(output).Length / 1048576.0:N1} MB, {id.Attribute("Name")!.Value} {id.Attribute("Version")!.Value} {id.Attribute("ProcessorArchitecture")?.Value}";
    }

    private static bool Reserved(string relative)
    {
        string r = relative.Replace('\\', '/');
        return r is "AppxBlockMap.xml" or "[Content_Types].xml" or "AppxSignature.p7x" || r.StartsWith("AppxMetadata/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>OPC part names: percent-encode what is not allowed in a URI path segment (spaces, non-ASCII, %…).</summary>
    internal static string Encode(string path)
    {
        var sb = new StringBuilder();
        foreach (byte b in Encoding.UTF8.GetBytes(path))
        {
            char c = (char)b;
            bool ok = b < 0x80 && (char.IsAsciiLetterOrDigit(c) || "-._~/!$&'()+,;=@".Contains(c, StringComparison.Ordinal));
            sb.Append(ok ? c.ToString() : $"%{b:X2}");
        }
        return sb.ToString();
    }

    /// <summary>The manifest must name files that exist, and the executables must be built for the architecture it declares.</summary>
    private static void CheckManifest(XDocument manifest, string layout)
    {
        var unfilled = manifest.Descendants().Attributes().FirstOrDefault(a => a.Value.Contains('$', StringComparison.Ordinal));
        if (unfilled is not null) throw new InvalidDataException($"Unfilled token in the manifest: {unfilled.Name.LocalName}=\"{unfilled.Value}\".");
        var id = manifest.Root?.Element(XName.Get("Identity", ManifestNs)) ?? throw new InvalidDataException("The manifest has no Identity.");
        string version = id.Attribute("Version")?.Value ?? "";
        if (!System.Text.RegularExpressions.Regex.IsMatch(version, @"^\d+\.\d+\.\d+\.\d+$")) throw new InvalidDataException($"Identity Version '{version}' must be Major.Minor.Build.Revision.");
        string arch = id.Attribute("ProcessorArchitecture")?.Value ?? "neutral";
        foreach (var a in manifest.Descendants().Attributes())
        {
            if (a.Value.Contains('$', StringComparison.Ordinal)) throw new InvalidDataException($"Unfilled token in the manifest: {a.Name.LocalName}=\"{a.Value}\".");
            bool isFileRef = a.Name.LocalName is "Executable" or "Square150x150Logo" or "Square44x44Logo" or "Wide310x150Logo" or "Square71x71Logo" or "Square310x310Logo" or "Image";
            if (!isFileRef) continue;
            string path = Path.Combine(layout, a.Value.Replace('\\', Path.DirectorySeparatorChar));
            if (!File.Exists(path)) throw new InvalidDataException($"The manifest names {a.Value}, which is not in the layout.");
            if (a.Name.LocalName == "Executable")
            {
                string machine = PeMachine(path);
                if (arch != "neutral" && machine != arch) throw new InvalidDataException($"{a.Value} is built for {machine}, the manifest says {arch}.");
            }
        }
        var logo = manifest.Descendants(XName.Get("Logo", ManifestNs)).FirstOrDefault();
        if (logo is not null && !File.Exists(Path.Combine(layout, logo.Value.Replace('\\', Path.DirectorySeparatorChar))))
            throw new InvalidDataException($"The manifest names {logo.Value}, which is not in the layout.");
    }

    internal static string PeMachine(string exe)
    {
        using var fs = File.OpenRead(exe);
        var head = new byte[4096];
        int n = fs.Read(head);
        if (n < 64 || head[0] != 'M' || head[1] != 'Z') throw new InvalidDataException($"{exe} is not a Windows executable.");
        int pe = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(0x3C));
        if (pe + 6 > n || head[pe] != 'P' || head[pe + 1] != 'E') throw new InvalidDataException($"{exe} has no PE header.");
        return BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(pe + 4)) switch
        {
            0x8664 => "x64",
            0xAA64 => "arm64",
            0x014C => "x86",
            var m => $"machine 0x{m:X4}",
        };
    }

    private static XDocument ContentTypesDoc(List<Part> parts)
    {
        XNamespace ct = "http://schemas.openxmlformats.org/package/2006/content-types";
        var root = new XElement(ct + "Types");
        foreach (var ext in parts.Select(p => Path.GetExtension(p.ZipName).TrimStart('.').ToLowerInvariant()).Where(e => e.Length > 0 && e != "xml").Distinct().OrderBy(e => e, StringComparer.Ordinal))
            root.Add(new XElement(ct + "Default", new XAttribute("Extension", ext), new XAttribute("ContentType", ContentTypes.TryGetValue(ext, out var t) ? t : "application/octet-stream")));
        root.Add(new XElement(ct + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "text/xml")));
        foreach (var p in parts.Where(p => Path.GetExtension(p.ZipName).Length == 0))
            root.Add(new XElement(ct + "Override", new XAttribute("PartName", "/" + p.ZipName), new XAttribute("ContentType", "application/octet-stream")));
        root.Add(new XElement(ct + "Override", new XAttribute("PartName", "/AppxManifest.xml"), new XAttribute("ContentType", "application/vnd.ms-appx.manifest+xml")));
        root.Add(new XElement(ct + "Override", new XAttribute("PartName", "/AppxBlockMap.xml"), new XAttribute("ContentType", "application/vnd.ms-appx.blockmap+xml")));
        return new XDocument(new XDeclaration("1.0", "UTF-8", null), root);
    }

    private static byte[] Xml(XDocument doc)
    {
        using var ms = new MemoryStream();
        using (var w = System.Xml.XmlWriter.Create(ms, new System.Xml.XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false }))
            doc.Save(w);
        return ms.ToArray();
    }

    /// <summary>
    /// Re-reads a package the way an installer does: every block-map entry must exist in the zip with the declared size and
    /// local-header size, every 64 KiB block must hash to the declared value, and nothing may be in the zip that the block
    /// map does not cover (except the block map, content types and signature parts).
    /// </summary>
    public static string Verify(string package)
    {
        var entries = ZipReader.Read(package);
        var byName = entries.ToDictionary(e => e.Name, StringComparer.Ordinal);
        if (!byName.TryGetValue("AppxBlockMap.xml", out var bm)) throw new InvalidDataException("No AppxBlockMap.xml.");
        if (!byName.ContainsKey("[Content_Types].xml")) throw new InvalidDataException("No [Content_Types].xml.");
        if (!byName.ContainsKey("AppxManifest.xml")) throw new InvalidDataException("No AppxManifest.xml.");
        var map = XDocument.Parse(Encoding.UTF8.GetString(ZipReader.Data(package, bm)));
        var covered = new HashSet<string>(StringComparer.Ordinal);
        long blocks = 0;
        foreach (var file in map.Root!.Elements(XName.Get("File", BlockMapNs)))
        {
            string name = Encode(file.Attribute("Name")!.Value.Replace('\\', '/'));
            if (!byName.TryGetValue(name, out var e)) throw new InvalidDataException($"Block map names {name}, which is not in the package.");
            covered.Add(name);
            if (e.Size != long.Parse(file.Attribute("Size")!.Value, System.Globalization.CultureInfo.InvariantCulture)) throw new InvalidDataException($"{name}: size differs from the block map.");
            if (e.LfhSize != int.Parse(file.Attribute("LfhSize")!.Value, System.Globalization.CultureInfo.InvariantCulture)) throw new InvalidDataException($"{name}: local header size differs from the block map.");
            var data = ZipReader.Data(package, e);
            var expected = file.Elements(XName.Get("Block", BlockMapNs)).Select(b => b.Attribute("Hash")!.Value).ToList();
            int count = (int)((data.Length + BlockSize - 1) / BlockSize);
            if (count != expected.Count) throw new InvalidDataException($"{name}: {count} blocks, block map lists {expected.Count}.");
            for (int i = 0; i < count; i++)
            {
                int len = (int)Math.Min(BlockSize, data.Length - (long)i * BlockSize);
                string h = Convert.ToBase64String(SHA256.HashData(data.AsSpan(i * BlockSize, len)));
                if (h != expected[i]) throw new InvalidDataException($"{name}: block {i} does not match the block map.");
            }
            blocks += count;
        }
        var extra = entries.Select(e => e.Name).Where(n => !covered.Contains(n) && n is not ("AppxBlockMap.xml" or "[Content_Types].xml" or "AppxSignature.p7x") && !n.StartsWith("AppxMetadata/", StringComparison.Ordinal)).ToList();
        if (extra.Count > 0) throw new InvalidDataException($"In the package but not in the block map: {string.Join(", ", extra.Take(5))}.");
        bool signed = byName.ContainsKey("AppxSignature.p7x");
        return $"{package}: OK — {covered.Count} files, {blocks:N0} blocks verified, {(signed ? "signed" : "unsigned")}.";
    }
}

/// <summary>A minimal ZIP writer: stored entries, no data descriptors, no extra fields (so a local header is 30 + name bytes).</summary>
internal sealed class ZipWriter(Stream output) : IDisposable
{
    private readonly List<(string Name, uint Crc, uint Size, uint CompressedSize, ushort Method, uint Offset)> _central = [];
    private const ushort DosTime = 0;
    private const ushort DosDate = ((2026 - 1980) << 9) | (1 << 5) | 1;

    /// <summary>Adds a file; <paramref name="onBlock"/> sees each 64 KiB block. Returns the local file header size.</summary>
    public int Add(string name, string path, Action<byte[]> onBlock)
    {
        uint crc = 0;
        long size = new FileInfo(path).Length;
        // First pass: CRC (needed in the header we write before the data).
        using (var fs = File.OpenRead(path))
        {
            var buf = new byte[65536];
            int n;
            while ((n = fs.Read(buf, 0, buf.Length)) > 0) crc = Crc32.Update(crc, buf.AsSpan(0, n));
        }
        int lfh = WriteHeader(name, crc, (uint)size);
        using (var fs = File.OpenRead(path))
        {
            var block = new byte[65536];
            while (true)
            {
                int filled = 0, n;
                while (filled < block.Length && (n = fs.Read(block, filled, block.Length - filled)) > 0) filled += n;
                if (filled == 0) break;
                output.Write(block, 0, filled);
                onBlock(filled == block.Length ? (byte[])block.Clone() : block[..filled]);
                if (filled < block.Length) break;
            }
        }
        return lfh;
    }

    public void AddBytes(string name, byte[] data, bool deflate = false)
    {
        byte[] body = data;
        if (deflate)
        {
            using var ms = new MemoryStream();
            using (var d = new System.IO.Compression.DeflateStream(ms, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true)) d.Write(data);
            body = ms.ToArray();
        }
        WriteHeader(name, Crc32.Update(0, data), (uint)data.Length, (uint)body.Length, deflate ? (ushort)8 : (ushort)0);
        output.Write(body);
    }

    private int WriteHeader(string name, uint crc, uint size) => WriteHeader(name, crc, size, size, 0);

    private int WriteHeader(string name, uint crc, uint size, uint compressedSize, ushort method)
    {
        var nameBytes = Encoding.ASCII.GetBytes(name);
        uint offset = checked((uint)output.Position);
        Span<byte> h = stackalloc byte[30];
        BinaryPrimitives.WriteUInt32LittleEndian(h, 0x04034b50);
        BinaryPrimitives.WriteUInt16LittleEndian(h[4..], 20);      // version needed
        BinaryPrimitives.WriteUInt16LittleEndian(h[6..], 0);       // flags
        BinaryPrimitives.WriteUInt16LittleEndian(h[8..], method);  // 0 stored, 8 deflate
        BinaryPrimitives.WriteUInt16LittleEndian(h[10..], DosTime);
        BinaryPrimitives.WriteUInt16LittleEndian(h[12..], DosDate);
        BinaryPrimitives.WriteUInt32LittleEndian(h[14..], crc);
        BinaryPrimitives.WriteUInt32LittleEndian(h[18..], compressedSize);
        BinaryPrimitives.WriteUInt32LittleEndian(h[22..], size);
        BinaryPrimitives.WriteUInt16LittleEndian(h[26..], (ushort)nameBytes.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(h[28..], 0);
        output.Write(h);
        output.Write(nameBytes);
        _central.Add((name, crc, size, compressedSize, method, offset));
        return 30 + nameBytes.Length;
    }

    public void Finish()
    {
        uint start = checked((uint)output.Position);
        Span<byte> c = stackalloc byte[46];
        foreach (var (name, crc, size, compressedSize, method, offset) in _central)
        {
            var nameBytes = Encoding.ASCII.GetBytes(name);
            c.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(c, 0x02014b50);
            BinaryPrimitives.WriteUInt16LittleEndian(c[4..], 20);
            BinaryPrimitives.WriteUInt16LittleEndian(c[6..], 20);
            BinaryPrimitives.WriteUInt16LittleEndian(c[10..], method);
            BinaryPrimitives.WriteUInt16LittleEndian(c[12..], DosTime);
            BinaryPrimitives.WriteUInt16LittleEndian(c[14..], DosDate);
            BinaryPrimitives.WriteUInt32LittleEndian(c[16..], crc);
            BinaryPrimitives.WriteUInt32LittleEndian(c[20..], compressedSize);
            BinaryPrimitives.WriteUInt32LittleEndian(c[24..], size);
            BinaryPrimitives.WriteUInt16LittleEndian(c[28..], (ushort)nameBytes.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(c[42..], offset);
            output.Write(c);
            output.Write(nameBytes);
        }
        uint cdSize = checked((uint)output.Position) - start;
        Span<byte> e = stackalloc byte[22];
        e.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(e, 0x06054b50);
        BinaryPrimitives.WriteUInt16LittleEndian(e[8..], (ushort)_central.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(e[10..], (ushort)_central.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(e[12..], cdSize);
        BinaryPrimitives.WriteUInt32LittleEndian(e[16..], start);
        output.Write(e);
    }

    public void Dispose() => output.Dispose();
}

/// <summary>Reads a ZIP's central directory (stored or deflated entries; enough to check what signing tools produce).</summary>
internal static class ZipReader
{
    internal sealed record Item(string Name, long Size, long CompressedSize, ushort Method, long Offset, int LfhSize);

    public static List<Item> Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        int eocd = -1;
        for (int i = bytes.Length - 22; i >= Math.Max(0, bytes.Length - 65557); i--)
            if (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i)) == 0x06054b50) { eocd = i; break; }
        if (eocd < 0) throw new InvalidDataException("Not a zip file.");
        int count = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(eocd + 10));
        long cd = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(eocd + 16));
        if (cd == uint.MaxValue)                                          // ZIP64: signing tools may write it
        {
            int loc = eocd - 20;
            long z64 = (long)BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(loc + 8));
            count = (int)BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan((int)z64 + 32));
            cd = (long)BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan((int)z64 + 48));
        }
        var list = new List<Item>();
        int p = (int)cd;
        for (int i = 0; i < count; i++)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(p)) != 0x02014b50) throw new InvalidDataException("Bad central directory.");
            ushort method = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(p + 10));
            long csize = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(p + 20));
            long size = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(p + 24));
            int nlen = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(p + 28));
            int xlen = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(p + 30));
            int clen = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(p + 32));
            long offset = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(p + 42));
            string name = Encoding.UTF8.GetString(bytes, p + 46, nlen);
            if (size == uint.MaxValue || csize == uint.MaxValue || offset == uint.MaxValue)
            {
                int x = p + 46 + nlen, end = x + xlen;
                while (x + 4 <= end)
                {
                    ushort id = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(x));
                    ushort len = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(x + 2));
                    if (id == 1)
                    {
                        int q = x + 4;
                        if (size == uint.MaxValue) { size = (long)BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(q)); q += 8; }
                        if (csize == uint.MaxValue) { csize = (long)BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(q)); q += 8; }
                        if (offset == uint.MaxValue) offset = (long)BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(q));
                    }
                    x += 4 + len;
                }
            }
            int lnl = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan((int)offset + 26));
            int lxl = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan((int)offset + 28));
            list.Add(new Item(name, size, csize, method, offset, 30 + lnl + lxl));
            p += 46 + nlen + xlen + clen;
        }
        return list;
    }

    public static byte[] Data(string path, Item item)
    {
        using var fs = File.OpenRead(path);
        fs.Position = item.Offset + item.LfhSize;
        var raw = new byte[item.CompressedSize];
        fs.ReadExactly(raw);
        if (item.Method == 0) return raw;
        if (item.Method != 8) throw new InvalidDataException($"{item.Name}: compression method {item.Method} is not allowed in MSIX.");
        using var inflate = new System.IO.Compression.DeflateStream(new MemoryStream(raw), System.IO.Compression.CompressionMode.Decompress);
        using var ms = new MemoryStream();
        inflate.CopyTo(ms);
        return ms.ToArray();
    }
}

internal static class Crc32
{
    private static readonly uint[] Table = Enumerable.Range(0, 256).Select(i =>
    {
        uint c = (uint)i;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    public static uint Update(uint crc, ReadOnlySpan<byte> data)
    {
        crc ^= 0xFFFFFFFFu;
        foreach (byte b in data) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }
}
