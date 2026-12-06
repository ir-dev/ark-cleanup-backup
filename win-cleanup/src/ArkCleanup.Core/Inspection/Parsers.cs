using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ArkCleanup.Inspection;

/// <summary>
/// Parsers for what Windows tools and files say. They live here (no Windows API) so they are tested on
/// any OS against captured output; ArkCleanup.Windows only runs the tools and reads the files.
/// </summary>
public static partial class Parsers
{
    // ------------------------------------------------------------------ Valve KeyValues (Steam .vdf / .acf)

    /// <summary>Parses Valve's text KeyValues format into nested case-insensitive dictionaries (values are string or dictionary).</summary>
    public static Dictionary<string, object> Vdf(string text)
    {
        int i = 0;
        var root = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        ParseBlock(text, ref i, root, top: true);
        return root;
    }

    private static void ParseBlock(string s, ref int i, Dictionary<string, object> into, bool top)
    {
        while (true)
        {
            string? key = NextToken(s, ref i, out bool keyQuoted);
            if (key is null) return;
            if (!keyQuoted && key == "}") { if (top) continue; return; }
            string? value = NextToken(s, ref i, out bool valueQuoted);
            if (value is null) return;
            if (!valueQuoted && value == "{")
            {
                var child = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                ParseBlock(s, ref i, child, top: false);
                into[key] = child;
            }
            else into[key] = value;
        }
    }

    private static string? NextToken(string s, ref int i, out bool quoted)
    {
        quoted = false;
        while (i < s.Length)
        {
            char c = s[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '/') { while (i < s.Length && s[i] != '\n') i++; continue; }
            break;
        }
        if (i >= s.Length) return null;
        if (s[i] is '{' or '}') return s[i++].ToString();
        if (s[i] == '"')
        {
            quoted = true;
            var sb = new StringBuilder();
            i++;
            while (i < s.Length && s[i] != '"')
            {
                if (s[i] == '\\' && i + 1 < s.Length)
                {
                    char n = s[i + 1];
                    sb.Append(n switch { 'n' => '\n', 't' => '\t', _ => n });
                    i += 2;
                    continue;
                }
                sb.Append(s[i++]);
            }
            i++;
            return sb.ToString();
        }
        int start = i;
        while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] is not '{' and not '}' and not '"') i++;
        return s[start..i];
    }

    public static Dictionary<string, object>? Child(this Dictionary<string, object> d, string key) =>
        d.TryGetValue(key, out var v) ? v as Dictionary<string, object> : null;

    public static string? Str(this Dictionary<string, object> d, string key) => d.TryGetValue(key, out var v) ? v as string : null;

    /// <summary>Steam library folders from steamapps\libraryfolders.vdf.</summary>
    public static List<string> SteamLibraries(string vdf)
    {
        var list = new List<string>();
        var root = Vdf(vdf).Child("libraryfolders");
        if (root is null) return list;
        foreach (var (_, v) in root.OrderBy(k => k.Key, StringComparer.Ordinal))
            if (v is Dictionary<string, object> lib && lib.Str("path") is string p && p.Length > 0) list.Add(p);
            else if (v is string legacy && legacy.Contains(':', StringComparison.Ordinal)) list.Add(legacy);   // old format: "1" "D:\\SteamLibrary"
        return list;
    }

    public sealed record SteamGame(string AppId, string Name, string InstallDir, long SizeOnDisk, DateTimeOffset? LastPlayed, DateTimeOffset? LastUpdated);

    public static SteamGame? SteamManifest(string acf)
    {
        var app = Vdf(acf).Child("AppState");
        if (app is null) return null;
        string? id = app.Str("appid"), name = app.Str("name"), dir = app.Str("installdir");
        if (id is null || name is null || dir is null) return null;
        long.TryParse(app.Str("SizeOnDisk"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long size);
        return new SteamGame(id, name, dir, size, Unix(app.Str("LastPlayed")), Unix(app.Str("LastUpdated")));
    }

    private static DateTimeOffset? Unix(string? s) =>
        long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long t) && t > 0 ? DateTimeOffset.FromUnixTimeSeconds(t) : null;

    // ------------------------------------------------------------------ UserAssist (which programs a person started from the shell)

    public static string Rot13(string s)
    {
        var chars = s.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            char c = chars[i];
            if (c is >= 'a' and <= 'z') chars[i] = (char)('a' + (c - 'a' + 13) % 26);
            else if (c is >= 'A' and <= 'Z') chars[i] = (char)('A' + (c - 'A' + 13) % 26);
        }
        return new string(chars);
    }

    public sealed record LaunchRecord(string Path, int RunCount, DateTimeOffset? LastRun);

    /// <summary>
    /// One UserAssist value: the name is ROT13 of a path (often starting with a known-folder GUID), the data is
    /// a 72-byte record on Windows 7 and later: run count at offset 4, last run (FILETIME) at offset 60.
    /// </summary>
    public static LaunchRecord? UserAssist(string valueName, byte[] data, IReadOnlyDictionary<string, string> knownFolders)
    {
        string path = Rot13(valueName);
        if (path.StartsWith("UEME_", StringComparison.Ordinal)) return null;     // counters, not programs
        if (path.Length > 38 && path[0] == '{' && path[37] == '}')
        {
            string guid = path[..38];
            if (knownFolders.TryGetValue(guid.ToUpperInvariant(), out var basePath)) path = basePath.TrimEnd('\\') + path[38..];
        }
        if (data.Length < 68) return new LaunchRecord(path, 0, null);
        int count = BitConverter.ToInt32(data, 4);
        long ft = BitConverter.ToInt64(data, 60);
        DateTimeOffset? last = ft > 0 && ft < DateTime.MaxValue.ToFileTimeUtc() ? DateTimeOffset.FromFileTime(ft) : null;
        return new LaunchRecord(path, Math.Max(0, count), last);
    }

    /// <summary>The known-folder GUIDs UserAssist names start with (upper case) → the Windows default folder they stand for.</summary>
    public static Dictionary<string, string> KnownFolderGuids(string programFiles, string programFilesX86, string windows, string system32, string localAppData, string roamingAppData, string userProfile, string programData) => new()
    {
        ["{6D809377-6AF0-444B-8957-A3773F02200E}"] = programFiles,     // ProgramFilesX64
        ["{905E63B6-C1BF-494E-B29C-65B732D3D21A}"] = programFiles,     // ProgramFiles
        ["{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}"] = programFilesX86,  // ProgramFilesX86
        ["{F38BF404-1D43-42F2-9305-67DE0B28FC23}"] = windows,
        ["{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}"] = system32,
        ["{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}"] = Path.Combine(windows, "SysWOW64"),
        ["{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}"] = localAppData,
        ["{3EB685DB-65F9-4CF6-A03A-E3EF65729F3D}"] = roamingAppData,
        ["{5E6C858F-0E22-4760-9AFE-EA3317B67173}"] = userProfile,
        ["{62AB5D82-FDC1-4DC3-A9DD-070D1D495D97}"] = programData,
    };

    // ------------------------------------------------------------------ DISM /English /Online /Cleanup-Image /AnalyzeComponentStore

    public sealed record ComponentStore(long ActualBytes, long SharedBytes, long BackupsBytes, long CacheBytes, int ReclaimablePackages, bool CleanupRecommended, DateTimeOffset? LastCleanup)
    {
        /// <summary>The most a cleanup can free (backups of superseded components plus scratch data).</summary>
        public long ReclaimableBytes => BackupsBytes + CacheBytes;
    }

    public static ComponentStore? DismAnalyze(string output)
    {
        long Size(string label) => Line(output, label) is string v ? Bytes1024(v) : 0;
        if (Line(output, "Actual Size of Component Store") is null) return null;
        int.TryParse(Line(output, "Number of Reclaimable Packages"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int packages);
        bool recommended = string.Equals(Line(output, "Component Store Cleanup Recommended"), "Yes", StringComparison.OrdinalIgnoreCase);
        DateTimeOffset? last = DateTimeOffset.TryParse(Line(output, "Date of Last Cleanup"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d) ? d : null;
        return new ComponentStore(Size("Actual Size of Component Store"), Size("Shared with Windows"), Size("Backups and Disabled Features"),
            Size("Cache and Temporary Data"), packages, recommended, last);
    }

    private static string? Line(string text, string label)
    {
        foreach (var raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (!line.StartsWith(label, StringComparison.OrdinalIgnoreCase)) continue;
            int colon = line.IndexOf(':', label.Length);
            if (colon < 0) continue;
            return line[(colon + 1)..].Trim();
        }
        return null;
    }

    /// <summary>"7.71 GB", "205.26 MB", "0 bytes" as Windows tools print them (1024-based).</summary>
    public static long Bytes1024(string s)
    {
        var m = SizeRegex().Match(s);
        if (!m.Success) return 0;
        double v = double.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
        string u = m.Groups[2].Value.ToUpperInvariant();
        double mult = u switch { "KB" or "K" => 1024d, "MB" or "M" => 1024d * 1024, "GB" or "G" => 1024d * 1024 * 1024, "TB" or "T" => 1024d * 1024 * 1024 * 1024, _ => 1 };
        return (long)(v * mult);
    }

    [GeneratedRegex(@"([0-9]+(?:[.,][0-9]+)?)\s*([KMGT]B?|bytes?)", RegexOptions.IgnoreCase)]
    private static partial Regex SizeRegex();

    // ------------------------------------------------------------------ docker system df --format "{{json .}}"

    public sealed record DockerUsage(string Type, long SizeBytes, long ReclaimableBytes, int Total, int Active);

    public static List<DockerUsage> DockerDf(string output)
    {
        var list = new List<DockerUsage>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                string type = r.TryGetProperty("Type", out var t) ? t.GetString() ?? "" : "";
                long size = r.TryGetProperty("Size", out var s) ? Bytes1000(s.GetString() ?? "") : 0;
                long rec = r.TryGetProperty("Reclaimable", out var rc) ? Bytes1000(rc.GetString() ?? "") : 0;
                int total = r.TryGetProperty("TotalCount", out var tc) && int.TryParse(tc.GetString(), CultureInfo.InvariantCulture, out var tci) ? tci : 0;
                int active = r.TryGetProperty("Active", out var ac) && int.TryParse(ac.GetString(), CultureInfo.InvariantCulture, out var aci) ? aci : 0;
                if (type.Length > 0) list.Add(new DockerUsage(type, size, rec, total, active));
            }
            catch (JsonException) { }
        }
        return list;
    }

    /// <summary>Docker's human sizes are decimal: "1.2GB (34%)", "512.3kB", "0B".</summary>
    public static long Bytes1000(string s)
    {
        var m = DockerSize().Match(s);
        if (!m.Success) return 0;
        double v = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        double mult = m.Groups[2].Value.ToUpperInvariant() switch { "KB" => 1e3, "MB" => 1e6, "GB" => 1e9, "TB" => 1e12, _ => 1 };
        return (long)Math.Round(v * mult);
    }

    [GeneratedRegex(@"([0-9]+(?:\.[0-9]+)?)\s*(kB|KB|MB|GB|TB|B)")]
    private static partial Regex DockerSize();

    // ------------------------------------------------------------------ Uninstall command lines

    /// <summary>Splits an UninstallString into the program and its arguments, quoted or not.</summary>
    public static (string File, string Args) SplitCommand(string command)
    {
        string c = command.Trim();
        if (c.StartsWith('"'))
        {
            int end = c.IndexOf('"', 1);
            if (end > 0) return (c[1..end], c[(end + 1)..].Trim());
        }
        int exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0 && (exe + 4 == c.Length || c[exe + 4] == ' '))
            return (c[..(exe + 4)], c[(exe + 4)..].Trim());
        int space = c.IndexOf(' ');
        return space < 0 ? (c, "") : (c[..space], c[(space + 1)..].Trim());
    }

    // ------------------------------------------------------------------ .NET SDK versions

    public sealed record SdkVersion(string Folder, int Major, int Minor, int Band, int Patch, bool Preview)
    {
        public string BandKey => $"{Major}.{Minor}.{Band}xx";
    }

    public static SdkVersion? ParseSdk(string folder)
    {
        var m = SdkRegex().Match(folder);
        if (!m.Success) return null;
        int major = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), minor = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        int feature = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        return new SdkVersion(folder, major, minor, feature / 100, feature % 100, m.Groups[4].Success);
    }

    [GeneratedRegex(@"^(\d+)\.(\d+)\.(\d{3})(-[0-9A-Za-z.\-]+)?$")]
    private static partial Regex SdkRegex();

    /// <summary>SDKs another installed SDK fully replaces: an older patch in the same feature band, or a preview once that version is released.</summary>
    public static List<(SdkVersion Old, SdkVersion Newer)> SupersededSdks(IEnumerable<string> folders)
    {
        var all = folders.Select(ParseSdk).Where(v => v is not null).Select(v => v!).ToList();
        var result = new List<(SdkVersion, SdkVersion)>();
        foreach (var band in all.GroupBy(v => v.BandKey))
        {
            var released = band.Where(v => !v.Preview).OrderByDescending(v => v.Patch).ToList();
            if (released.Count == 0) continue;
            var newest = released[0];
            foreach (var v in band.Where(v => !ReferenceEquals(v, newest)))
                if (v.Preview || v.Patch < newest.Patch) result.Add((v, newest));
        }
        foreach (var preview in all.Where(v => v.Preview && result.All(r => !ReferenceEquals(r.Item1, v))))
        {
            var ga = all.Where(v => !v.Preview && v.Major == preview.Major && v.Minor == preview.Minor).OrderByDescending(v => v.Band).ThenByDescending(v => v.Patch).FirstOrDefault();
            if (ga is not null) result.Add((preview, ga));
        }
        return result.OrderBy(r => r.Item1.Folder, StringComparer.Ordinal).ToList();
    }

    // ------------------------------------------------------------------ PowerShell ConvertTo-Json output

    /// <summary>Elements of a PowerShell JSON array, or the single object PowerShell writes when there is only one.</summary>
    public static List<JsonElement> PsArray(string json)
    {
        var list = new List<JsonElement>();
        if (string.IsNullOrWhiteSpace(json)) return list;
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
            foreach (var e in doc.RootElement.EnumerateArray()) list.Add(e.Clone());
        else if (doc.RootElement.ValueKind == JsonValueKind.Object) list.Add(doc.RootElement.Clone());
        return list;
    }

    public static string? PsString(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static bool PsBool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.Number && v.GetInt32() != 0));

    /// <summary>A PowerShell date: "\/Date(1700000000000)\/" (Windows PowerShell 5.1) or ISO 8601 (PowerShell 7).</summary>
    public static DateTimeOffset? PsDate(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Object && v.TryGetProperty("value", out var inner)) v = inner;     // PS 5.1 sometimes wraps DateTime
        if (v.ValueKind != JsonValueKind.String) return null;
        string s = v.GetString() ?? "";
        var m = PsDateRegex().Match(s);
        if (m.Success) return DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
        return DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d) ? d : null;
    }

    [GeneratedRegex(@"Date\((-?\d+)")]
    private static partial Regex PsDateRegex();

    public sealed record DriverPackage(string Inf, string OriginalName, string Provider, string Class, Version Version, string StoreFolder);

    /// <summary>Get-WindowsDriver -Online | Select Driver, OriginalFileName, ProviderName, ClassName, Version.</summary>
    public static List<DriverPackage> Drivers(string json)
    {
        var list = new List<DriverPackage>();
        foreach (var e in PsArray(json))
        {
            string? inf = PsString(e, "Driver"), original = PsString(e, "OriginalFileName");
            if (inf is null || original is null) continue;
            var ver = Version.TryParse(PsString(e, "Version") ?? "", out var v) ? v : new Version(0, 0);
            string folder = original.Contains('\\', StringComparison.Ordinal) ? original[..original.LastIndexOf('\\')] : "";
            string name = original.Contains('\\', StringComparison.Ordinal) ? original[(original.LastIndexOf('\\') + 1)..] : original;
            list.Add(new DriverPackage(inf, name, PsString(e, "ProviderName") ?? "", PsString(e, "ClassName") ?? "", ver, folder));
        }
        return list;
    }

    /// <summary>Driver packages with a newer version of the same driver installed and not used by any device.</summary>
    public static List<(DriverPackage Old, DriverPackage Newest)> SupersededDrivers(IEnumerable<DriverPackage> packages, IReadOnlySet<string> inUseInfs)
    {
        var result = new List<(DriverPackage, DriverPackage)>();
        foreach (var g in packages.GroupBy(p => (p.OriginalName.ToLowerInvariant(), p.Provider.ToLowerInvariant(), p.Class.ToLowerInvariant())))
        {
            var ordered = g.OrderByDescending(p => p.Version).ThenByDescending(p => p.Inf, StringComparer.OrdinalIgnoreCase).ToList();
            if (ordered.Count < 2) continue;
            foreach (var old in ordered.Skip(1))
                if (!inUseInfs.Contains(old.Inf) && old.Version < ordered[0].Version) result.Add((old, ordered[0]));
        }
        return result.OrderBy(r => r.Item1.Inf, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public sealed record ShadowCopy(string Id, DateTimeOffset? Created, string Volume);

    public static List<ShadowCopy> ShadowCopies(string json) =>
        PsArray(json).Select(e => new ShadowCopy(PsString(e, "ID") ?? "", PsDate(e, "InstallDate"), PsString(e, "VolumeName") ?? ""))
            .Where(s => s.Id.Length > 0).OrderBy(s => s.Created ?? DateTimeOffset.MinValue).ToList();
}
