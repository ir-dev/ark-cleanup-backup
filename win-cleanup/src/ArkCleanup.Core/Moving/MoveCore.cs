using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace ArkCleanup.Moving;

/// <summary>Will the selection fit on the drive (<see cref="MoveCore.FitCheck"/>).</summary>
public sealed record FitResult(bool Fits, bool Unknown, long Needed, long OverBy, IReadOnlyList<string> TooBig, IReadOnlyList<string> Pick);

/// <summary>Seconds still to go, with a range (<see cref="MoveCore.Estimate"/>).</summary>
public sealed record EtaRange(long Seconds, long Low, long High);

/// <summary>What <see cref="MoveCore.Diagnose"/> looks at. Any of it may be unknown.</summary>
public sealed record DiagnoseInput
{
    public double? Rssi { get; init; }
    public double? LinkMbps { get; init; }
    public string? Band { get; init; }
    public double? ThroughputBps { get; init; }
    public double? StalledSeconds { get; init; }
    public double? Battery { get; init; }
    public bool? Charging { get; init; }
    public bool? Hot { get; init; }
}

/// <summary>What <see cref="MoveCore.AutoMayRun"/> looks at. Any of it may be unknown (null).</summary>
public sealed record AutoInput
{
    public bool? Charging { get; init; }
    public double? Battery { get; init; }
    /// <summary>Battery saver is on.</summary>
    public bool? Saver { get; init; }
    public bool? Hot { get; init; }
    public bool? Online { get; init; }
    public bool? Metered { get; init; }
    /// <summary>The drive is on this PC (plugged in, or a cloud folder its sync app uploads), so no network is needed.</summary>
    public bool? Local { get; init; }
    public bool? OnBattery { get; init; }
    public bool? OnMetered { get; init; }
}

/// <summary>A file on this PC, for <see cref="MoveCore.BackupPick"/>.</summary>
public sealed record BackupFile(string Id, string Source, string Name, long Size, long Mtime);

/// <summary>A backed-up original that is still here, for <see cref="MoveCore.FreeUpPick"/>. Safe: when its copy was checked (ms since 1970).</summary>
public sealed record RoomEntry(string Id, long Size, long Safe);

/// <summary>An index entry, for <see cref="MoveCore.RestorePick"/>.</summary>
public sealed record RestoreEntry(string Remote, string? Source, long Mtime, string? Moved);

/// <summary>What a device's index holds, for its status file (<see cref="MoveCore.IndexTotals"/>).</summary>
public sealed record IndexTotalsResult(long Files, long Bytes, long Recent);

/// <summary>A device folder on the drive and what its status file held (parsed JSON; null when it has none that can be read), for <see cref="MoveCore.FamilyRows"/>.</summary>
public sealed record FamilyFolder(string? Folder, JsonElement? Status);

/// <summary>
/// One row of Everyone on the drive (<see cref="MoveCore.FamilyRows"/>). A count that is not known is -1; a time that
/// is not known is 0. <see cref="Line"/> is not part of the rule: the engine fills it with <see cref="MoveCore.FamilyLine"/>.
/// It comes from a file on a drive: show <see cref="Device"/> and <see cref="Line"/> as text, never as markup.
/// </summary>
public sealed record FamilyRow
{
    public string Folder { get; init; } = "";
    public string Device { get; init; } = "";
    /// <summary>"Android", "Windows", "macOS", or "".</summary>
    public string SystemName { get; init; } = "";
    public long Files { get; init; } = -1;
    public long Bytes { get; init; } = -1;
    public long Recent { get; init; } = -1;
    /// <summary>Seconds since 1970; 0 when not known.</summary>
    public long LastOk { get; init; }
    public long Days { get; init; } = -1;
    public bool Late { get; init; }
    public bool Own { get; init; }
    public string Line { get; init; } = "";
}

/// <summary>The sound part of a status file (<see cref="MoveCore.StatusOf"/>): null where the file had no value of the right kind.</summary>
internal sealed record StatusFacts(string? Device, string? SystemName, long? Files, long? Bytes, long? Recent, string? LastOk);

/// <summary>What <see cref="MoveCore.BackupHealth"/> looks at. Any of it may be missing (null).</summary>
public sealed record HealthInput
{
    public bool? On { get; init; }
    /// <summary>A drive is chosen, and it is one the app still knows.</summary>
    public bool? Drive { get; init; }
    public bool? Running { get; init; }
    public long? Now { get; init; }
    public long? LastOk { get; init; }
    public long? Since { get; init; }
    public long? Waiting { get; init; }
    public string? Wait { get; init; }
    public long? Damaged { get; init; }
    public long? Lost { get; init; }
    /// <summary>Files the last full run could not copy for a reason of their own (<see cref="MoveCore.CannotWhy"/>).</summary>
    public long? Cannot { get; init; }
}

/// <summary>What <see cref="MoveCore.HealthWords"/> writes with. All optional.</summary>
public sealed record HealthFacts
{
    /// <summary>"phone", "PC" or "Mac".</summary>
    public string? Device { get; init; }
    public string? Drive { get; init; }
    public long? Days { get; init; }
    public long? Waiting { get; init; }
    public long? Safe { get; init; }
    /// <summary>How the app says when a backup last finished ("today at 7:42"); "" when none has.</summary>
    public string? When { get; init; }
    /// <summary>The auto_text sentence for the wait code; "" when there is none.</summary>
    public string? Auto { get; init; }
    public string? Wait { get; init; }
    /// <summary>"backup", "room" or "check".</summary>
    public string? Job { get; init; }
    public string? Progress { get; init; }
    public long? Damaged { get; init; }
    public long? Lost { get; init; }
    /// <summary>File names of lost copies; the first three are shown. They come from a file on a drive: text, never markup.</summary>
    public IReadOnlyList<string>? Names { get; init; }
    /// <summary>Files that cannot be backed up (a count).</summary>
    public long? Cannot { get; init; }
    /// <summary><see cref="MoveCore.CannotWhy"/>'s code when every one of them has the same ("fat32" or "denied"), else "".</summary>
    public string? Why { get; init; }
    /// <summary>Their file names; the first three are shown. Text, never markup.</summary>
    public IReadOnlyList<string>? CannotNames { get; init; }
}

/// <summary>The answer the backup opens with, in words (<see cref="MoveCore.HealthWords"/>). "" where there is none.</summary>
public sealed record HealthWording(string Headline, string Sentence, string Button);

/// <summary>A copy on the drive, for <see cref="MoveCore.CheckPick"/>. Checked: when it was last read back and found right (ms since 1970; 0: never).</summary>
public sealed record CheckEntry(string Id, long Size, long Checked);

/// <summary>
/// An index entry as <see cref="MoveCore.CheckCandidates"/> reads it: each value null where the entry has none of
/// the right kind (text, or a whole number). Damaged: <see cref="MoveCore.IsDamaged"/>.
/// </summary>
public sealed record CheckIndexEntry(string? Remote, long? Size, string? Sha256, string? Checked, string? Moved, bool Damaged);

/// <summary>How long the drive's room will last (<see cref="MoveCore.Runway"/>). Days is -1, with no text, when it cannot be said.</summary>
public sealed record RunwayResult(long Days, bool Tight, string Text);

/// <summary>
/// "Move to a drive": the pure rules every ARK Cleanup app shares. A port of mac-cleanup/ark_cleanup/movecore.py (the
/// reference); tests/ArkCleanup.Core.Tests/move-vectors.json holds its answers and MoveCoreTests checks every one.
/// Change a rule in the Python first, regenerate the vectors (python3 move-spec/make_vectors.py), then here.
/// </summary>
public static class MoveCore
{
    public const int Chunk = 4 * 1024 * 1024;
    public const long FatLimit = 4294967295;
    public const long TightBytes = 500L * 1024 * 1024;
    public const string Root = "ARK Cleanup";
    public const string Marker = ".ark-destination";
    public const string Index = ".ark-index.json";
    public const string PartSuffix = ".ark-part";
    public const int MaxName = 200;

    private static readonly HashSet<string> FatNames = new(StringComparer.Ordinal) { "fat", "fat16", "fat32", "vfat", "msdos" };
    private static readonly HashSet<string> Reserved = BuildReserved();

    private static HashSet<string> BuildReserved()
    {
        var set = new HashSet<string>(StringComparer.Ordinal) { "CON", "PRN", "AUX", "NUL" };
        for (int i = 1; i <= 9; i++) { set.Add("COM" + i); set.Add("LPT" + i); }
        return set;
    }

    // ------------------------------------------------------------------------------------------ the home network

    /// <summary>
    /// True for an address on the home network (or this device itself); false for everything else, host names included.
    /// IPv4 only as a plain dotted quad (no short forms, leading zeros or hex, which parsers read differently).
    /// </summary>
    public static bool IsHomeAddress(string? text)
    {
        if (text is null) return false;
        string s = text.Trim();
        if (s.StartsWith('[') && s.EndsWith(']')) s = s[1..^1];
        int pct = s.IndexOf('%', StringComparison.Ordinal);
        if (pct >= 0) s = s[..pct];
        if (s.Length == 0) return false;
        if (!s.Contains(':', StringComparison.Ordinal))
            return TryParseDottedQuad(s, out var v4) && IsHomeV4(v4);
        if (!IPAddress.TryParse(s, out var ip) || ip.AddressFamily != AddressFamily.InterNetworkV6) return false;
        if (ip.IsIPv4MappedToIPv6) return IsHomeV4(ip.MapToIPv4().GetAddressBytes());
        return IsHomeV6(ip.GetAddressBytes());
    }

    /// <summary>True when an address the operating system gave (a resolved name, a socket's peer) is on the home network.</summary>
    public static bool IsHomeAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        return ip.AddressFamily switch
        {
            AddressFamily.InterNetwork => IsHomeV4(ip.GetAddressBytes()),
            AddressFamily.InterNetworkV6 => IsHomeV6(ip.GetAddressBytes()),
            _ => false,
        };
    }

    internal static bool TryParseDottedQuad(string s, out byte[] bytes)
    {
        bytes = new byte[4];
        var parts = s.Split('.');
        if (parts.Length != 4) return false;
        for (int i = 0; i < 4; i++)
        {
            string p = parts[i];
            if (p.Length is 0 or > 3) return false;
            foreach (char c in p) if (c is < '0' or > '9') return false;
            if (p.Length > 1 && p[0] == '0') return false;
            int v = int.Parse(p, CultureInfo.InvariantCulture);
            if (v > 255) return false;
            bytes[i] = (byte)v;
        }
        return true;
    }

    private static bool IsHomeV4(byte[] b) =>
        b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254) || b[0] == 127;

    private static bool IsHomeV6(byte[] b)
    {
        if (b[0] == 0xfe && (b[1] & 0xc0) == 0x80) return true;          // fe80::/10 link-local
        if ((b[0] & 0xfe) == 0xfc) return true;                           // fc00::/7 unique-local
        for (int i = 0; i < 15; i++) if (b[i] != 0) return false;          // ::1 loopback
        return b[15] == 1;
    }

    // ------------------------------------------------------------------------------------------ names on the drive

    private static List<Rune> Runes(string s) => s.EnumerateRunes().ToList();

    private static string Join(IEnumerable<Rune> runes)
    {
        var sb = new StringBuilder();
        foreach (var r in runes) sb.Append(r.ToString());
        return sb.ToString();
    }

    private static void TrimEnd(List<Rune> r)
    {
        while (r.Count > 0 && (r[^1].Value == ' ' || r[^1].Value == '.')) r.RemoveAt(r.Count - 1);
    }

    private static int LastDot(List<Rune> r)
    {
        for (int i = r.Count - 1; i >= 0; i--) if (r[i].Value == '.') return i;
        return -1;
    }

    /// <summary>A file or folder name every drive accepts. See movecore.safe_name for the five steps; lengths count code points.</summary>
    public static string SafeName(string name)
    {
        var r = Runes(name).Select(c => c.Value < 0x20 || c.Value is '\\' or '/' or ':' or '*' or '?' or '"' or '<' or '>' or '|' ? new Rune('_') : c).ToList();
        TrimEnd(r);
        if (r.Count > MaxName)
        {
            int dot = LastDot(r);
            int extLen = dot > 0 ? r.Count - dot : 0;
            if (extLen is > 0 and <= 20)
            {
                var ext = r.GetRange(dot, extLen);
                var stem = r.GetRange(0, Math.Min(dot, MaxName - extLen));
                r = [.. stem, .. ext];
            }
            else r = r.GetRange(0, MaxName);
            TrimEnd(r);
        }
        string outName = r.Count == 0 ? "_" : Join(r);
        string head = outName.Split('.', 2)[0];
        if (Reserved.Contains(head.ToUpperInvariant())) outName = "_" + outName;
        return outName;
    }

    /// <summary>The folder under <see cref="Root"/> for this device: its name made safe, or "This device".</summary>
    public static string DeviceFolder(string? device)
    {
        string d = (device ?? "").Trim();
        return d.Length > 0 ? SafeName(d) : "This device";
    }

    /// <summary>Where a file goes on the drive, "/"-separated from the drive's top folder.</summary>
    public static string RemotePath(string? device, string relative)
    {
        var parts = relative.Replace('\\', '/').Split('/').Where(p => p.Length > 0).Select(SafeName).ToList();
        if (parts.Count == 0) parts.Add("_");
        return string.Join('/', new[] { Root, DeviceFolder(device) }.Concat(parts));
    }

    public static string PartName(string name) => "." + name + PartSuffix;

    /// <summary>"clip.mp4" → "clip (2).mp4"; "README" → "README (2)"; ".hidden" → ".hidden (2)".</summary>
    public static string CollisionName(string name, int n)
    {
        int dot = name.LastIndexOf('.');
        return dot > 0 ? $"{name[..dot]} ({n}){name[dot..]}" : $"{name} ({n})";
    }

    // ------------------------------------------------------------------------------------------ resuming

    /// <summary>Where to carry on copying: the smaller of the journal and the part file, cut back to a whole chunk.</summary>
    public static long ResumeFrom(long journalOffset, long partSize, long chunk = Chunk)
    {
        if (partSize < 0 || journalOffset <= 0 || chunk <= 0) return 0;
        long o = Math.Min(journalOffset, partSize);
        return o / chunk * chunk;
    }

    public static long ChunkCount(long size, long chunk = Chunk) => size <= 0 ? 0 : (size + chunk - 1) / chunk;

    // ------------------------------------------------------------------------------------------ room on the drive

    private static long WithSlack(long total) => total + (total + 99) / 100;

    public static bool IsFat(string? fs) => FatNames.Contains((fs ?? "").Trim().ToLowerInvariant());

    /// <summary>Will the selection fit? free &lt; 0: the drive does not say. See movecore.fit_check.</summary>
    public static FitResult FitCheck(long free, IEnumerable<(string Id, long Size)> items, string? fs = null)
    {
        var list = items.ToList();
        bool fat = IsFat(fs);
        var tooBig = list.Where(i => fat && i.Size > FatLimit).Select(i => i.Id).ToList();
        var eligible = list.Where(i => !(fat && i.Size > FatLimit)).ToList();
        long total = eligible.Sum(i => i.Size);
        long needed = WithSlack(total);
        bool unknown = free < 0;
        var order = eligible.OrderByDescending(i => i.Size).ThenBy(i => i.Id, StringComparer.Ordinal).ToList();
        var pick = new List<string>();
        if (unknown) pick.AddRange(order.Select(i => i.Id));
        else
        {
            long running = 0;
            foreach (var it in order)
            {
                long s = running + it.Size;
                if (WithSlack(s) <= free) { pick.Add(it.Id); running = s; }
            }
        }
        return new FitResult(tooBig.Count == 0 && (unknown || needed <= free), unknown, needed, unknown ? 0 : Math.Max(0, needed - free), tooBig, pick);
    }

    /// <summary>Under 500 MiB free, or under 2%.</summary>
    public static bool DeviceSpaceTight(long free, long total) => free < TightBytes || (total > 0 && free * 50 < total);

    // ------------------------------------------------------------------------------------------ time

    private static long Round(double x) => x >= 0 ? (long)Math.Floor(x + 0.5) : -(long)Math.Floor(-x + 0.5);

    /// <summary>Seconds still to go, with a range; null while the write speed is not known. See movecore.estimate.</summary>
    public static EtaRange? Estimate(long bytesLeft, long filesLeft, double writeBps, double readBps, double perFileS, bool verify = true, double cv = 0)
    {
        if (writeBps <= 0) return null;
        double r = readBps > 0 ? readBps : writeBps;
        double seconds = bytesLeft / writeBps;
        if (verify) seconds = seconds + bytesLeft / r;
        seconds = seconds + filesLeft * perFileS;
        double spread = Math.Min(0.6, Math.Max(0.1, cv));
        return new EtaRange(Round(seconds), Round(seconds * (1 - spread / 2)), Round(seconds * (1 + spread)));
    }

    private static long Minutes(long x) => Math.Max(1, (x + 59) / 60);

    private static string Hm(long x)
    {
        long total = Minutes(x);
        long h = total / 60, m = total % 60;
        if (h == 0) return $"{m} min";
        return m == 0 ? $"{h} h" : $"{h} h {m} min";
    }

    /// <summary>"Less than a minute left" / "About 12 min left" / "About 40–55 min left" / "About 1 h 5 min to 1 h 30 min left".</summary>
    public static string EtaText(long low, long high)
    {
        if (high < 60) return "Less than a minute left";
        if (high < 3600)
        {
            long lo = Minutes(low), hi = Minutes(high);
            return lo == hi ? $"About {lo} min left" : $"About {lo}–{hi} min left";
        }
        string a = Hm(low), b = Hm(high);
        return a == b ? $"About {a} left" : $"About {a} to {b} left";
    }

    /// <summary>The time before starting: <see cref="EtaText"/> without its trailing " left".</summary>
    public static string EtaBefore(long low, long high)
    {
        string t = EtaText(low, high);
        return t.EndsWith(" left", StringComparison.Ordinal) ? t[..^5] : t;
    }

    // ------------------------------------------------------------------------------------------ what is slowing it down

    /// <summary>Advice codes in their fixed order: stalled, weak_wifi, slow_band, slow_drive, low_battery, hot.</summary>
    public static IReadOnlyList<string> Diagnose(DiagnoseInput s)
    {
        var codes = new List<string>();
        bool stalled = (s.StalledSeconds ?? 0) >= 20;
        bool weak = s.Rssi is double rssi && rssi < -70;
        if (stalled) codes.Add("stalled");
        if (weak) codes.Add("weak_wifi");
        if (s.Band == "2.4" && !weak) codes.Add("slow_band");
        if (!stalled && !weak && s.LinkMbps is double link && link > 0 && s.ThroughputBps is double tp && tp * 8 < link * 150000) codes.Add("slow_drive");
        if (s.Battery is double b && b < 20 && s.Charging != true) codes.Add("low_battery");
        if (s.Hot == true) codes.Add("hot");
        return codes;
    }

    /// <summary>Pause to save the battery: 10% or less and not charging.</summary>
    public static bool ShouldPause(double? battery, bool? charging) => battery is double b && b <= 10 && charging != true;

    // ------------------------------------------------------------------------------------------ choosing an FTP folder

    private static bool HasSlashOrControl(string s)
    {
        foreach (char c in s) if (c is '/' or '\\' || c < 32 || c == 127) return true;
        return false;
    }

    private static bool IsRoot(string name) => string.Equals(name, Root, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A name the person may give a new folder on an FTP server: not empty, at most 120 characters (code points), no /
    /// or \, no control character, not starting with a dot (hidden, and . and ..), not ending in a space or a dot (a
    /// drive in NTFS or FAT format refuses those), and not ARK Cleanup itself (its folder would be nested in itself).
    /// See movecore.folder_name_ok.
    /// </summary>
    public static bool FolderNameOk(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.EnumerateRunes().Count() > 120 || name != name.Trim()) return false;
        if (HasSlashOrControl(name)) return false;
        return name[0] != '.' && name[^1] != '.' && !IsRoot(name);
    }

    /// <summary>
    /// The folder reached on an FTP server from <paramref name="cwd"/> by opening <paramref name="name"/>, as an absolute
    /// path without a trailing slash ("/" for the top). "" stays in cwd, ".." goes up one (never above "/"). Any other
    /// name is one the server listed: null when it holds / or \ or a control character, starts with a dot (hidden, or
    /// .), or is ARK Cleanup itself; spaces and a trailing dot are kept as they are. (A new folder's name must also pass
    /// <see cref="FolderNameOk"/>.) cwd itself is tidied: backslashes read as slashes, empty, . and .. segments
    /// resolved. See movecore.ftp_folder.
    /// </summary>
    public static string? FtpFolder(string? cwd, string? name = "")
    {
        var parts = new List<string>();
        foreach (string seg in (cwd ?? "").Replace('\\', '/').Split('/'))
        {
            if (seg is "" or ".") continue;
            if (seg == "..")
            {
                if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
                continue;
            }
            parts.Add(seg);
        }
        if (name == "..")
        {
            if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
        }
        else if (!string.IsNullOrEmpty(name))
        {
            if (name[0] == '.' || IsRoot(name) || HasSlashOrControl(name)) return null;
            parts.Add(name);
        }
        return "/" + string.Join('/', parts);
    }

    // ------------------------------------------------------------------------------------------ folders of your own

    /// <summary>
    /// What the person typed as the folder an added backup folder goes to, below the device folder on the drive: "/"
    /// between names, whitespace around each name and empty names dropped (" Work / Client X/ " → "Work/Client X").
    /// See movecore.clean_target.
    /// </summary>
    public static string CleanTarget(string? text) =>
        text is null ? "" : string.Join('/', text.Split('/').Select(p => p.Trim()).Where(p => p.Length > 0));

    /// <summary>
    /// "" when a <see cref="CleanTarget"/> can be that folder, else why not: "no_target" (nothing typed), "own_target"
    /// (a name is ARK Cleanup, the app's own folder) or "bad_target". Each name must pass <see cref="FolderNameOk"/> and
    /// come through <see cref="SafeName"/> unchanged, so the folder on the drive has exactly the name typed. See
    /// movecore.target_problem.
    /// </summary>
    public static string TargetProblem(string? target)
    {
        if (string.IsNullOrEmpty(target)) return "no_target";
        foreach (string name in target.Split('/'))
        {
            if (IsRoot(name)) return "own_target";
            if (!FolderNameOk(name) || SafeName(name) != name) return "bad_target";
        }
        return "";
    }

    // ------------------------------------------------------------------------------------------ servers beyond home

    /// <summary>
    /// May the app use this FTP server, and what must the person be told first? (SPEC.md "Servers beyond home")
    /// ok · plain_home · plain · ask_plain · ask_cert · changed. See movecore.server_trust.
    /// </summary>
    public static string ServerTrust(bool home, bool tls, bool certOk, string? fingerprint = null, string? pinned = null, bool plainOk = false)
    {
        if (home) return tls ? "ok" : "plain_home";
        if (!tls) return plainOk ? "plain" : "ask_plain";
        if (certOk) return "ok";
        if (!string.IsNullOrEmpty(pinned))
            return string.Equals((fingerprint ?? "").Trim().ToLowerInvariant(), pinned.Trim().ToLowerInvariant(), StringComparison.Ordinal) ? "ok" : "changed";
        return "ask_cert";
    }

    // ------------------------------------------------------------------------------------------ back up by itself

    public const int AutoEvery = 3600;
    public const int AutoRetryFirst = 900;
    public const int AutoRetryMax = 6 * 3600;
    public const int AutoBattery = 40;
    public const long SettleMs = 120_000;
    public const int RoomDays = 30;
    public const long RoomFloorBytes = 2L * 1024 * 1024 * 1024;
    public const long RoomGoalBytes = 4L * 1024 * 1024 * 1024;
    public const long DayMs = 86_400_000;

    private static readonly HashSet<string> MemoryExt = new(StringComparer.Ordinal)
    {
        "jpg", "jpeg", "png", "heic", "heif", "gif", "webp", "bmp", "tif", "tiff", "avif", "jxl",
        "dng", "cr2", "cr3", "nef", "arw", "orf", "rw2", "raf", "srw", "pef",
        "mp4", "mov", "m4v", "3gp", "3g2", "mkv", "avi", "webm", "mts", "m2ts", "wmv", "mpg", "mpeg",
    };

    /// <summary>A photo or a video, by its extension (any case). A name starting with a dot never is.</summary>
    public static bool IsMemory(string? name)
    {
        if (string.IsNullOrEmpty(name) || name[0] == '.') return false;
        int dot = name.LastIndexOf('.');
        return dot > 0 && MemoryExt.Contains(name[(dot + 1)..].ToLowerInvariant());
    }

    /// <summary>"" when an automatic backup may work now; otherwise why it waits (the first that applies): wait_cool, wait_saver, wait_charger, wait_battery, wait_wifi.</summary>
    public static string AutoMayRun(AutoInput s)
    {
        if (s.Hot == true) return "wait_cool";
        bool onPower = s.Charging == true || (s.Charging is null && s.Battery is null);
        if (!onPower)
        {
            if (s.Saver == true) return "wait_saver";
            if (s.OnBattery != true) return "wait_charger";
            if (s.Battery is double b && b < AutoBattery) return "wait_battery";
        }
        if (s.Local != true)
        {
            if (s.Online == false) return "wait_wifi";
            if (s.Metered == true && s.OnMetered != true) return "wait_wifi";
        }
        return "";
    }

    /// <summary>How long to leave the drive alone after this many runs in a row that could not finish: 0, 15 min, 30 min, 1 h, 2 h, 4 h, then 6 h.</summary>
    public static long AutoRetrySeconds(long failures)
    {
        if (failures <= 0) return 0;
        return Math.Min((long)AutoRetryFirst << (int)Math.Min(failures - 1, 10), AutoRetryMax);
    }

    /// <summary>Is it time for the next automatic run? Never tried: yes. After a good run: an hour later. After failures: AutoRetrySeconds later. A clock that went backwards counts as due.</summary>
    public static bool AutoDue(long nowS, long? lastTryS, long failures)
    {
        if (lastTryS is not long last || nowS < last) return true;
        long wait = failures > 0 ? AutoRetrySeconds(failures) : AutoEvery;
        return nowS - last >= wait;
    }

    /// <summary>
    /// Which files still need a copy on the drive, newest first (same time: by source). Left out: names starting with a
    /// dot; with kinds "memories", anything that is not a photo or video; a file changed in the last 2 minutes; and a
    /// file the index already has with the same source, size and mtime in an entry not marked damaged
    /// (<see cref="IsDamaged"/>: a damaged copy is no copy, so its file is copied again). See movecore.backup_pick.
    /// </summary>
    public static IReadOnlyList<string> BackupPick(IEnumerable<BackupFile> files, IEnumerable<(string? Source, long Size, long Mtime, bool Damaged)> index, long nowMs,
        string kinds = "memories")
    {
        var have = new HashSet<(string?, long, long)>(index.Where(e => !e.Damaged).Select(e => (e.Source, e.Size, e.Mtime)));
        var pick = new List<BackupFile>();
        foreach (var f in files)
        {
            if (string.IsNullOrEmpty(f.Name) || f.Name[0] == '.') continue;
            if (kinds == "memories" && !IsMemory(f.Name)) continue;
            long age = nowMs - f.Mtime;
            if (age >= 0 && age < SettleMs) continue;
            if (have.Contains((f.Source, f.Size, f.Mtime))) continue;
            pick.Add(f);
        }
        return pick.OrderByDescending(f => f.Mtime).ThenBy(f => f.Source, StringComparer.Ordinal).Select(f => f.Id).ToList();
    }

    /// <summary>Below this much free space the PC is "almost full" for Make room by itself: 2 GiB, or 10% if that is more.</summary>
    public static long RoomFloor(long total) => Math.Max(RoomFloorBytes, total > 0 ? total / 10 : 0);

    /// <summary>How much free space Make room by itself works towards: 4 GiB, or 15% if that is more.</summary>
    public static long RoomGoal(long total) => Math.Max(RoomGoalBytes, total > 0 ? (long)((System.Numerics.BigInteger)total * 15 / 100) : 0);

    /// <summary>
    /// Which backed-up originals Make room by itself may remove now, oldest "safe" first (same time: by id).
    /// never: nothing · age: safe for 30 days or more · tight: only when free &lt; RoomFloor(total), entries safe for a day
    /// or more until their sizes reach RoomGoal(total) - free · moved: all of them, however recently they became safe.
    /// See movecore.free_up_pick.
    /// </summary>
    public static IReadOnlyList<string> FreeUpPick(IEnumerable<RoomEntry> entries, string rule, long nowMs, long free, long total)
    {
        var order = entries.OrderBy(e => e.Safe).ThenBy(e => e.Id, StringComparer.Ordinal).ToList();
        if (rule == "moved") return order.Select(e => e.Id).ToList();
        if (rule == "age") return order.Where(e => nowMs - e.Safe >= RoomDays * DayMs).Select(e => e.Id).ToList();
        var pick = new List<string>();
        if (rule != "tight" || free >= RoomFloor(total)) return pick;
        long need = RoomGoal(total) - free, got = 0;
        foreach (var e in order)
        {
            if (got >= need) break;
            if (nowMs - e.Safe < DayMs) continue;
            pick.Add(e.Id);
            got += e.Size;
        }
        return pick;
    }

    // ------------------------------------------------------------------------------------------ bringing everything back

    /// <summary>Where a file goes when its own place is not one a restore may write to.</summary>
    public const string Restored = "ARK Cleanup restored";

    private static readonly HashSet<string> SystemTops = new(StringComparer.Ordinal) { "library", "appdata", "application data", "local settings", "android" };

    /// <summary>
    /// Where a file from the drive goes, below this PC's base folder (the user profile). The index is a file on a
    /// drive, so it is not trusted: empty, "." and ".." segments are dropped, and anything from outside the base
    /// folder ("Other/…"), in the system's own folders (AppData, Library, Android…) or hidden (a segment starting
    /// with a dot) goes under "ARK Cleanup restored/". See movecore.restore_relative.
    /// </summary>
    public static string RestoreRelative(string below)
    {
        var parts = below.Replace('\\', '/').Split('/').Where(p => p is not ("" or "." or "..")).ToList();
        if (parts.Count == 0) parts.Add("_");
        if (parts[0] == "Other" || SystemTops.Contains(parts[0].ToLowerInvariant()) || parts.Any(p => p[0] == '.')) parts.Insert(0, Restored);
        return string.Join('/', parts);
    }

    /// <summary>
    /// The entries to bring back: one per source, the newest version (highest mtime; same: latest "moved"; same: the
    /// later entry). Returns their "remote" values, sorted. See movecore.restore_pick.
    /// </summary>
    public static IReadOnlyList<string> RestorePick(IEnumerable<RestoreEntry> entries)
    {
        var best = new Dictionary<string, RestoreEntry>(StringComparer.Ordinal);
        foreach (var e in entries)
        {
            string src = !string.IsNullOrEmpty(e.Source) ? e.Source : e.Remote ?? "";
            if (!best.TryGetValue(src, out var cur)) { best[src] = e; continue; }
            int c = e.Mtime.CompareTo(cur.Mtime);
            if (c == 0) c = string.CompareOrdinal(e.Moved ?? "", cur.Moved ?? "");
            if (c >= 0) best[src] = e;
        }
        return best.Values.Select(e => e.Remote).Order(StringComparer.Ordinal).ToList();
    }

    // The two cloud hashes of movecore.py (dropbox_content_hash, quick_xor_hash) are not ported: only the phone signs in
    // to a cloud itself and asks it for a hash. On Windows a cloud folder is a folder the sync app keeps (CloudTarget).

    // ------------------------------------------------------------------------------------------ a backup a family can live with
    // The third round (2026-12-15, SPEC.md): one plain answer to "is everything safe?", everyone who backs up to the
    // same drive, a drive that explains itself, copies that are read again while their originals are still around, and
    // how long the drive's room will last. The words are rules too, so all three apps say exactly the same thing.

    /// <summary>Inside Root/&lt;device&gt;: how that device's backup stands (Everyone on the drive).</summary>
    public const string Status = ".ark-status.json";
    /// <summary>Inside Root: for whoever finds the drive.</summary>
    public const string Readme = "Read me first.txt";
    /// <summary>Its first line.</summary>
    public const string ReadmeFirst = "ARK Cleanup: your backup";
    /// <summary>This many days without a finished backup: say so.</summary>
    public const int StaleDays = 7;
    /// <summary>A copy that was read back and found right is left alone this long.</summary>
    public const int CheckRestDays = 30;
    /// <summary>Check my backup in an automatic run: at most this many copies, or <see cref="CheckBytes"/>, and at most once in <see cref="CheckEvery"/> seconds.</summary>
    public const int CheckFiles = 50;
    public const long CheckBytes = 512L * 1024 * 1024;
    /// <summary>The person pressed Check my backup.</summary>
    public const int CheckNowFiles = 200;
    public const long CheckNowBytes = 2L * 1024 * 1024 * 1024;
    public const long CheckEvery = 86_400;
    /// <summary>"The rate you add files": what was made in the last 90 days.</summary>
    public const int RecentDays = 90;
    /// <summary>A reminder at most this often.</summary>
    public const int NudgeDays = 7;
    public const long DayS = 86_400;
    /// <summary>The largest count or size taken from a file on a drive (2^53).</summary>
    public const long MaxCount = 1L << 53;
    /// <summary>A status file longer than this is not read at all.</summary>
    public const int StatusMaxBytes = 65_536;
    /// <summary>At most this many device folders are looked at for Everyone on the drive.</summary>
    public const int FamilyMax = 50;
    public static readonly IReadOnlyList<string> Systems = ["Android", "Windows", "macOS"];

    private static readonly int[] MonthDays = [31, 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31];

    /// <summary>
    /// Seconds since 1970 for a time written as "2026-12-15T07:42:00Z", the one form every time on the drive has.
    /// 0 for anything else: not text, another form (no "Z", a fraction, an offset, digits that are not 0-9), a date that
    /// does not exist (30 February, hour 24, second 60) or a year before 1970. The days are counted by arithmetic, not
    /// by a library. See movecore.iso_seconds.
    /// </summary>
    public static long IsoSeconds(string? text)
    {
        if (text is null || text.Length != 20) return 0;
        if (text[4] != '-' || text[7] != '-' || text[10] != 'T' || text[13] != ':' || text[16] != ':' || text[19] != 'Z') return 0;
        if (!Digits(text, 0, 4, out int y) || !Digits(text, 5, 2, out int mo) || !Digits(text, 8, 2, out int d)
            || !Digits(text, 11, 2, out int h) || !Digits(text, 14, 2, out int mi) || !Digits(text, 17, 2, out int s)) return 0;
        if (y < 1970 || mo < 1 || mo > 12 || h > 23 || mi > 59 || s > 59) return 0;
        bool leap = y % 4 == 0 && (y % 100 != 0 || y % 400 == 0);
        if (d < 1 || d > (mo == 2 && leap ? 29 : MonthDays[mo - 1])) return 0;
        long y2 = mo <= 2 ? y - 1 : y;                  // the year as if it began in March, so the leap day comes last
        long era = y2 / 400;
        long yoe = y2 - era * 400;
        long doy = (153 * (mo > 2 ? mo - 3 : mo + 9) + 2) / 5 + d - 1;
        long days = era * 146097 + yoe * 365 + yoe / 4 - yoe / 100 + doy - 719468;
        return days * DayS + h * 3600 + mi * 60 + s;
    }

    private static bool Digits(string text, int at, int n, out int value)
    {
        value = 0;
        for (int i = at; i < at + n; i++)
        {
            char c = text[i];
            if (c is < '0' or > '9') return false;
            value = value * 10 + (c - '0');
        }
        return true;
    }

    /// <summary>
    /// The whole number a JSON value from a file on a drive holds; null when it is not one: not a number, a number
    /// written with a fraction or an exponent, true or false, or one too large to hold.
    /// </summary>
    public static long? WholeNumber(JsonElement? value)
    {
        if (value is not { ValueKind: JsonValueKind.Number } v) return null;
        string raw = v.GetRawText();
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (c is (< '0' or > '9') && !(i == 0 && c == '-')) return null;
        }
        return v.TryGetInt64(out long n) ? n : null;
    }

    /// <summary>A whole number from 0 to <see cref="MaxCount"/> as a file on a drive gave it, else -1 (not known). See movecore._count.</summary>
    public static long Count(long? value) => value is long n and >= 0 and <= MaxCount ? n : -1;

    /// <summary>Text from a file on a drive; null when the value is not text (or is text that cannot be read).</summary>
    private static string? TextOf(JsonElement? value)
    {
        if (value is not { ValueKind: JsonValueKind.String } v) return null;
        try { return v.GetString(); }
        catch (InvalidOperationException) { return null; }      // half a surrogate pair, written as an escape
    }

    private static JsonElement? Member(JsonElement? obj, string name) =>
        obj is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) ? v : null;

    /// <summary>
    /// What <see cref="FamilyRows"/> reads of a status file, each value only when it is of the kind the rule takes (text,
    /// or a whole number), and nothing else of the file. Null when it is not a JSON object. The engine keeps this much of
    /// every device's status in family.json, so nothing unsound from a drive is stored on this PC.
    /// </summary>
    internal static StatusFacts? StatusOf(JsonElement? status) => status is { ValueKind: JsonValueKind.Object }
        ? new StatusFacts(TextOf(Member(status, "device")), TextOf(Member(status, "system")), WholeNumber(Member(status, "files")),
            WholeNumber(Member(status, "bytes")), WholeNumber(Member(status, "recent")), TextOf(Member(status, "lastOk")))
        : null;

    private static long AddCapped(long a, long b) => a > long.MaxValue - b ? long.MaxValue : a + b;

    /// <summary>
    /// An index entry (as JSON) that Check my backup marked: its copy on the drive could not be read back correctly.
    /// Its "damaged" is the time that was found, as text, and any text that is not empty counts; null, "", a number or
    /// true do not. See movecore.is_damaged.
    /// </summary>
    public static bool IsDamaged(JsonElement? entry) => IsDamagedMark(Member(entry, "damaged"));

    /// <summary><see cref="IsDamaged"/> for the value of an entry's "damaged" alone (the typed index keeps it among the unknown keys).</summary>
    public static bool IsDamagedMark(JsonElement? damaged) =>
        damaged is { ValueKind: JsonValueKind.String } d && d.GetRawText() != "\"\"";      // the raw text: a half surrogate pair is text too

    /// <summary>
    /// What a device's index holds, for its status file. An entry counts when its size is a whole number from 0 to
    /// <see cref="MaxCount"/> and it is not marked damaged (<see cref="IsDamaged"/>). Recent adds up the sizes of the
    /// entries made in the last <see cref="RecentDays"/> days by their own date (mtime a whole number, 0 &lt;= now -
    /// mtime &lt; RecentDays days): the rate this device adds files, which a first backup of years of photos does not
    /// distort. See movecore.index_totals.
    /// </summary>
    public static IndexTotalsResult IndexTotals(IEnumerable<(long? Size, long? Mtime, bool Damaged)> entries, long nowMs)
    {
        long files = 0, size = 0, recent = 0;
        long span = RecentDays * DayMs;
        foreach (var (s, m, damaged) in entries)
        {
            long n = Count(s);
            if (n < 0 || damaged) continue;
            files++;
            size = AddCapped(size, n);
            if (m is long mtime && mtime <= nowMs && mtime > nowMs - span) recent = AddCapped(recent, n);
        }
        return new IndexTotalsResult(files, size, recent);
    }

    /// <summary>A-Z read as a-z, nothing else changed: the first key device folders are sorted by.</summary>
    private static string AsciiLower(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char c in name) sb.Append(c is >= 'A' and <= 'Z' ? (char)(c + 32) : c);
        return sb.ToString();
    }

    /// <summary>The order of device folders (movecore._folder_order): A-Z read as a-z, then the name as written, both by UTF-16 code unit.</summary>
    internal static int CompareFolders(string a, string b)
    {
        int c = string.CompareOrdinal(AsciiLower(a), AsciiLower(b));
        return c != 0 ? c : string.CompareOrdinal(a, b);
    }

    /// <summary>
    /// Everyone on the drive: one row per device folder, this device's own first, then by folder name (A-Z read as
    /// a-z, then the name as written; both compared by UTF-16 code unit). A status file is a file on a drive, so it is
    /// only ever shown, never acted on, and only what is sound in it is used: its "device" when that is text with
    /// something other than spaces in it and no control character (else the folder name); its "system" when it is one
    /// of <see cref="Systems"/>; files, bytes and recent as <see cref="Count"/>; lastOk as <see cref="IsoSeconds"/>,
    /// 0 when more than a day ahead of now. See movecore.family_rows.
    /// </summary>
    public static IReadOnlyList<FamilyRow> FamilyRows(IEnumerable<FamilyFolder> folders, string? own, long nowS)
    {
        var rows = new List<FamilyRow>();
        foreach (var f in folders)
        {
            string folder = f.Folder ?? "";
            JsonElement? st = f.Status is { ValueKind: JsonValueKind.Object } ? f.Status : null;
            string? device = TextOf(Member(st, "device"));
            if (device is null || device.Trim(' ').Length == 0 || device.Any(c => c < 32 || c == 127)) device = folder;
            string? system = TextOf(Member(st, "system"));
            long last = IsoSeconds(TextOf(Member(st, "lastOk")));
            if (last > nowS + DayS) last = 0;
            long days = last != 0 ? Math.Max(0, nowS - last) / DayS : -1;
            rows.Add(new FamilyRow
            {
                Folder = folder, Device = device, SystemName = system is not null && Systems.Contains(system) ? system : "",
                Files = Count(WholeNumber(Member(st, "files"))), Bytes = Count(WholeNumber(Member(st, "bytes"))),
                Recent = Count(WholeNumber(Member(st, "recent"))), LastOk = last, Days = days, Late = days >= StaleDays,
                Own = string.Equals(folder, own, StringComparison.Ordinal),
            });
        }
        return rows.OrderBy(r => !r.Own).ThenBy(r => AsciiLower(r.Folder), StringComparer.Ordinal).ThenBy(r => r.Folder, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Whole days since a backup last finished, or, when none has since it was turned on or given another drive, since
    /// then (the later of the two). 0 when neither is known, or the clock went backwards. See movecore.health_days.
    /// </summary>
    public static long HealthDays(long nowS, long? lastOkS, long? sinceS)
    {
        long from = Math.Max(lastOkS ?? 0, sinceS ?? 0);
        if (from <= 0 || nowS <= from) return 0;
        return (nowS - from) / DayS;
    }

    /// <summary>
    /// The one answer the backup opens with: the first of these that applies. <see cref="HealthWords"/> has the words.
    /// off (it is off, or no drive is chosen) · damaged (copies on the drive could not be read back correctly) · act
    /// (only the person can get it going again: wait is sign_in or full) · working (a backup, Make room or a check is
    /// running now) · late (no backup has finished for <see cref="StaleDays"/> days or more) · first (the first backup
    /// has not finished yet) · cannot (some files cannot be backed up; everything else may be safe) · waiting (files
    /// are waiting, or the backup is waiting for something) · safe. See movecore.backup_health.
    /// </summary>
    public static string BackupHealth(HealthInput s)
    {
        if (s.On != true || s.Drive != true) return "off";
        if ((s.Damaged ?? 0) > 0 || (s.Lost ?? 0) > 0) return "damaged";
        string wait = s.Wait ?? "";
        if (wait is "sign_in" or "full") return "act";
        if (s.Running == true) return "working";
        if (HealthDays(s.Now ?? 0, s.LastOk, s.Since) >= StaleDays) return "late";
        if ((s.LastOk ?? 0) == 0) return "first";
        if ((s.Cannot ?? 0) > 0) return "cannot";
        if ((s.Waiting ?? 0) > 0 || wait.Length > 0) return "waiting";
        return "safe";
    }

    private static string Num(long n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>The singular form for 1, else the plural with its {n} filled in.</summary>
    private static string Plural(long n, string one, string many) => n == 1 ? one : many.Replace("{n}", Num(n), StringComparison.Ordinal);

    /// <summary>
    /// Up to three of n files by name, in plain English: "a.jpg", "a.jpg and b.jpg", "a.jpg, b.jpg and c.jpg", "a.jpg,
    /// b.jpg, c.jpg and 2 more". With no names: one ("1 file") or many ("{n} files"). See movecore._which.
    /// </summary>
    private static string Which(long n, IReadOnlyList<string>? names, string one, string many)
    {
        var shown = (names ?? []).Take((int)Math.Clamp(n, 0, 3)).ToList();
        if (shown.Count == 0) return Plural(n, one, many);
        long more = n - shown.Count;
        if (more > 0) return string.Join(", ", shown) + (more == 1 ? " and 1 more" : " and " + Num(more) + " more");
        return shown.Count == 1 ? shown[0] : string.Join(", ", shown.Take(shown.Count - 1)) + " and " + shown[^1];
    }

    /// <summary>{when} after "as of": "today at 7:42" stays as it is, "on 1 December" loses its "on". See movecore.as_of.</summary>
    public static string AsOf(string? when)
    {
        when ??= "";
        return when.StartsWith("on ", StringComparison.Ordinal) ? when[3..] : when;
    }

    /// <summary>The reason a file too big for the drive's format is given (SPEC.md "Reasons").</summary>
    public const string Fat32Reason = "it is over 4 GB and the drive's format (FAT32) cannot hold it";
    /// <summary>The reason a file the app may not read is given.</summary>
    public const string DeniedReason = "ARK Cleanup is not allowed to read it";

    /// <summary>
    /// Why a file a backup run tried cannot be backed up, as a code, from the reason the run gave it: "fat32" (too big
    /// for the drive's format) or "denied" (the app may not read it). "" for every other reason (the drive stopped
    /// answering or would not accept it, the copy did not match, the file changed or is gone, the drive is full): those
    /// are the run's, and the next run tries again as usual. See movecore.cannot_why.
    /// </summary>
    public static string CannotWhy(string? reason) => reason switch
    {
        Fat32Reason => "fat32",
        DeniedReason => "denied",
        _ => "",
    };

    /// <summary>
    /// The words for a <see cref="BackupHealth"/> code: headline, sentence and button ("" where there is none). A name
    /// comes from a file on a drive: show it as text, never as markup. See movecore.health_words.
    /// </summary>
    public static HealthWording HealthWords(string? code, HealthFacts f)
    {
        string drive = string.IsNullOrEmpty(f.Drive) ? "the drive" : f.Drive;
        string device = string.IsNullOrEmpty(f.Device) ? "device" : f.Device;
        string when = f.When ?? "";
        string auto = f.Auto ?? "";
        string wait = f.Wait ?? "";
        string head = "", text = "", button = "";
        switch (code)
        {
            case "off":
                head = "Not backed up yet";
                text = "Choose a drive once. ARK Cleanup then keeps your photos and videos copied there by itself.";
                button = "Set up backup";
                break;
            case "damaged":
            {
                long lost = f.Lost ?? 0, damaged = f.Damaged ?? 0;
                head = "Some copies on " + drive + " are damaged";
                if (lost > 0)
                {
                    var names = (f.Names ?? []).Take(3).ToList();
                    string which = string.Join(", ", names);
                    long more = lost - names.Count;
                    if (names.Count > 0 && more > 0) which += more == 1 ? " and 1 more" : " and " + Num(more) + " more";
                    text = Plural(lost, "1 file could not be read back correctly, and it is no longer on this ",
                        "{n} files could not be read back correctly, and they are no longer on this ") + device;
                    if (which.Length > 0) text += ": " + which;
                    text += ". The drive may be wearing out. Copy your ARK Cleanup folder to a new drive soon.";
                }
                else
                {
                    text = Plural(damaged, "1 copy could not be read back correctly. The original is still on this ",
                        "{n} copies could not be read back correctly. The originals are still on this ") + device;
                    text += ", so nothing is lost. If it happens again, the drive may be wearing out.";
                }
                button = "OK";
                break;
            }
            case "act":
            {
                string named = string.IsNullOrEmpty(f.Drive) ? "The drive" : f.Drive;
                if (wait == "full")
                {
                    head = named + " is full";
                    text = "Free some room on it, or move to a bigger drive. The backup carries on from where it stopped.";
                }
                else
                {
                    head = named + " needs you to sign in again";
                    text = "The backup carries on as soon as you have signed in.";
                    button = "Sign in";
                }
                break;
            }
            case "working":
            {
                string job = string.IsNullOrEmpty(f.Job) ? "backup" : f.Job;
                head = job switch { "room" => "Making room now", "check" => "Checking your backup", _ => "Backing up now" };
                text = !string.IsNullOrEmpty(f.Progress) ? f.Progress
                    : job switch { "room" => "Making room…", "check" => "Reading copies back from " + drive + "…", _ => "Looking for new files…" };
                break;
            }
            case "late":
                head = Plural(f.Days ?? 0, "Not backed up for 1 day", "Not backed up for {n} days");
                text = auto.Length > 0 ? auto : "The backup has not been able to run.";
                if (wait == "wait_drive") text += " Check that it is plugged in and switched on.";
                text += " Anything new since then is only on this " + device + ".";
                button = "Back up now";
                break;
            case "first":
                head = "The first backup is not finished yet";
                text = auto.Length > 0 ? auto : "It carries on by itself.";
                break;
            case "cannot":
            {
                long n = Math.Max(1, f.Cannot ?? 0);
                head = Plural(n, "1 file cannot be backed up", "{n} files cannot be backed up");
                string which = Which(n, f.CannotNames, "1 file", "{n} files");
                text = (f.Why ?? "") switch
                {
                    "fat32" => which + (n == 1 ? " is" : " are") + " over 4 GB. The format of " + drive + " (FAT32) cannot hold files that big.",
                    "denied" => "ARK Cleanup is not allowed to read " + which + ".",
                    _ => which + " could not be copied.",
                };
                if ((f.Waiting ?? 0) <= 0 && wait.Length == 0) text += " Everything else is safe.";
                if (when.Length > 0) text += " Last backed up " + when + ".";
                break;
            }
            case "waiting":
            {
                long n = f.Waiting ?? 0;
                if (n > 0)
                {
                    head = Plural(n, "1 new file is waiting", "{n} new files are waiting");
                    text = auto.Length > 0 ? auto : n == 1 ? "The next backup copies it." : "The next backup copies them.";
                    if (when.Length > 0) text += " Last backed up " + when + ".";
                }
                else
                {
                    head = when.Length > 0 ? "Safe as of " + AsOf(when) : "Waiting";
                    text = auto;
                }
                break;
            }
            case "safe":
            {
                long n = f.Safe ?? 0;
                head = "Everything is safe";
                text = n > 0 ? Plural(n, "1 file is on ", "{n} files are on ") + drive + "." : "Nothing needed copying yet.";
                if (when.Length > 0) text += " Last backed up " + when + ".";
                break;
            }
        }
        return new HealthWording(head, text, button);
    }

    /// <summary>
    /// One row of Everyone on the drive, from a <see cref="FamilyRows"/> row: "Pixel 8 (this phone) · 4212 files ·
    /// 38 GB · safe as of today at 7:42". deviceWord: "phone", "PC" or "Mac". size: the row's bytes as the app writes
    /// sizes ("" leaves it out). when: how the app says the row's lastOk ("" gives just "safe"; "on 1 December" gives
    /// "safe as of 1 December", <see cref="AsOf"/>). The dots are middle dots (U+00B7). See movecore.family_line.
    /// </summary>
    public static string FamilyLine(FamilyRow row, string deviceWord, string? size = "", string? when = "")
    {
        string line = row.Device.Length > 0 ? row.Device : row.Folder;
        if (row.Own) line += " (this " + deviceWord + ")";
        if (row.Files >= 0)
        {
            line += row.Files == 1 ? " · 1 file" : " · " + Num(row.Files) + " files";
            if (!string.IsNullOrEmpty(size)) line += " · " + size;
        }
        if (row.LastOk == 0) line += " · no backup date yet";
        else if (row.Late) line += " · " + Plural(row.Days, "not backed up for 1 day", "not backed up for {n} days");
        else line += !string.IsNullOrEmpty(when) ? " · safe as of " + AsOf(when) : " · safe";
        return line;
    }

    /// <summary>
    /// An index entry's "remote" names a file inside its device folder: text, not empty, with no "\" or NUL character
    /// and no empty, "." or ".." segment (so no leading or doubled "/"), so there is no way up or out of the folder.
    /// See movecore.sound_remote.
    /// </summary>
    public static bool SoundRemote(string? r) =>
        !string.IsNullOrEmpty(r) && !r.Contains('\\') && !r.Contains('\0') && r.Split('/').All(p => p is not ("" or "." or ".."));

    /// <summary>64 hex digits, ASCII 0-9, a-f, A-F only.</summary>
    private static bool Hex64(string? s) => s is { Length: 64 } && s.All(char.IsAsciiHexDigit);

    /// <summary>
    /// The index entries Check my backup may read again, in index order, as <see cref="CheckPick"/> takes them: id is
    /// the remote. Left out: an entry that is not an object (null); one whose remote is not sound
    /// (<see cref="SoundRemote"/>) or was named by an earlier entry (any earlier entry, even one left out); one whose
    /// size is not a whole number from 0 to <see cref="MaxCount"/>; one whose sha256 is not 64 hex digits; one marked
    /// damaged. Checked: the later of <see cref="IsoSeconds"/> of its "checked" and of its "moved", in ms (0 when
    /// neither reads). See movecore.check_candidates.
    /// </summary>
    public static IReadOnlyList<CheckEntry> CheckCandidates(IEnumerable<CheckIndexEntry?> entries)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<CheckEntry>();
        foreach (var e in entries)
        {
            if (e is null || e.Remote is not { } r || !SoundRemote(r) || !seen.Add(r)) continue;
            long size = Count(e.Size);
            if (size < 0 || !Hex64(e.Sha256) || e.Damaged) continue;
            list.Add(new CheckEntry(r, size, Math.Max(IsoSeconds(e.Checked), IsoSeconds(e.Moved)) * 1000));
        }
        return list;
    }

    /// <summary>Compares two names by code point, as the reference sorts them (UTF-16 order differs only above U+D7FF).</summary>
    internal static int CompareCodePoints(string a, string b)
    {
        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; i++)
        {
            int x = a[i], y = b[i];
            if (x == y) continue;
            if (x >= 0xD800) x += x >= 0xE000 ? -0x800 : 0x2000;      // surrogates (U+10000 and up) come after U+E000..U+FFFF
            if (y >= 0xD800) y += y >= 0xE000 ? -0x800 : 0x2000;
            return x.CompareTo(y);
        }
        return a.Length.CompareTo(b.Length);
    }

    /// <summary>
    /// Which copies on the drive Check my backup reads again now: those left alone longest first (same time: by id).
    /// Left out: a copy checked within the last <see cref="CheckRestDays"/> days (0 &lt;= now - checked &lt; that). Taken
    /// until there are maxFiles of them or their sizes add up to maxBytes (the entry that crosses that line is
    /// included, so a file bigger than the line still gets its turn). See movecore.check_pick.
    /// </summary>
    public static IReadOnlyList<string> CheckPick(IEnumerable<CheckEntry> entries, long nowMs, int maxFiles = CheckFiles, long maxBytes = CheckBytes)
    {
        long rest = CheckRestDays * DayMs;
        var order = entries.Where(e => !(e.Checked <= nowMs && e.Checked > nowMs - rest)).ToList();
        order.Sort((a, b) => a.Checked != b.Checked ? a.Checked.CompareTo(b.Checked) : CompareCodePoints(a.Id, b.Id));
        var pick = new List<string>();
        long got = 0;
        foreach (var e in order)
        {
            if (pick.Count >= maxFiles || got >= maxBytes) break;
            pick.Add(e.Id);
            got = e.Size > 0 ? AddCapped(got, e.Size) : got + e.Size;
        }
        return pick;
    }

    /// <summary>
    /// What Check my backup says when it has finished. checked: copies read back; bad: those that read wrong; skipped:
    /// copies it picked but could not look at just now (they come first again next time); copies: how many copies the
    /// index holds (<see cref="CheckCandidates"/>), or -1 when the index is on the drive but cannot be read. "Every copy
    /// … was checked" is said only when there are copies and none was due. See movecore.check_text.
    /// </summary>
    public static string CheckText(long checkedCopies, long bad, string? drive, long skipped, long copies)
    {
        string d = string.IsNullOrEmpty(drive) ? "the drive" : drive;
        if (checkedCopies <= 0)
            return skipped > 0 ? "Could not check the copies on " + d + " just now. ARK Cleanup tries again later."
                : copies < 0 ? "ARK Cleanup could not read the list of copies on " + d + ", so nothing was checked."
                : copies == 0 ? "ARK Cleanup found no copies on " + d + " to check."
                : "Every copy on " + d + " was checked in the last " + Num(CheckRestDays) + " days.";
        string text = Plural(checkedCopies, "Checked 1 copy on ", "Checked {n} copies on ") + d + ".";
        text += bad <= 0 ? checkedCopies == 1 ? " It is intact." : " All of them are intact."
            : Plural(bad, " 1 could not be read back correctly.", " {n} could not be read back correctly.");
        if (skipped > 0) text += Plural(skipped, " 1 more could not be checked just now.", " {n} more could not be checked just now.");
        return text;
    }

    /// <summary>
    /// Where a copy that reads wrong is put aside, next to its place, so a good copy can take its name: "clip.mp4" →
    /// "clip (damaged).mp4", then "clip (damaged 2).mp4"; "README" → "README (damaged)"; a leading dot is no
    /// extension. See movecore.damaged_name.
    /// </summary>
    public static string DamagedName(string name, int n = 1)
    {
        string tag = n <= 1 ? " (damaged)" : " (damaged " + Num(n) + ")";
        int dot = name.LastIndexOf('.');
        return dot > 0 ? name[..dot] + tag + name[dot..] : name + tag;
    }

    /// <summary>
    /// How long the drive's room will last at the rate files were added lately. free: the drive's free bytes (below 0:
    /// it does not say). recent: the bytes added in the last <see cref="RecentDays"/> days by everyone who backs up to
    /// it. days = free x RecentDays / recent, whole days, at most 36500; -1 with no text when it cannot be said. Tight:
    /// under 60 days, which the apps show as a caution. See movecore.runway.
    /// </summary>
    public static RunwayResult Runway(long free, long recent, string? drive = "")
    {
        if (free < 0 || recent <= 0) return new RunwayResult(-1, false, "");
        long days = (long)Int128.Min(36500, (Int128)free * RecentDays / recent);
        string d = string.IsNullOrEmpty(drive) ? "The drive" : drive;
        string text;
        if (days < 1) text = d + " is almost full.";
        else if (days < 14) text = d + " is almost full: room for about " + Plural(days, "1 more day", "{n} more days") + " of new files.";
        else if (days < 60) text = d + " is filling up: room for about " + Num(days / 7) + " more weeks of new files.";
        else if (days < 730) text = d + " has room for about " + Num(days / 30) + " more months of new files.";
        else if (days < 3650) text = d + " has room for about " + Num(days / 365) + " more years of new files.";
        else text = d + " has room for more than 10 years of new files.";
        return new RunwayResult(days, days < 60, text);
    }

    /// <summary>
    /// May the app remind the person now (a notification on a phone)? Only when the backup needs them (health late,
    /// act or damaged), and at most once in <see cref="NudgeDays"/> days. Never reminded yet, or a clock that went
    /// backwards: yes. Windows shows no reminder in this round; the rule is here so every port has it. See movecore.nudge_due.
    /// </summary>
    public static bool NudgeDue(long nowS, long? lastNudgeS, string? health)
    {
        if (health is not ("late" or "act" or "damaged")) return false;
        if (lastNudgeS is not long last || last == 0 || nowS < last) return true;
        return nowS - last >= NudgeDays * DayS;
    }

    private static readonly string[] ReadmeLines =
    [
        ReadmeFirst,
        "========================",
        "",
        "This folder holds the files that ARK Cleanup copied from your phones and",
        "computers. Please do not rename, move or delete anything inside it.",
        "",
        "What is in this folder",
        "----------------------",
        "Each phone or computer has a folder here with its own name. Inside it,",
        "every file keeps its name and its place: a photo from Pictures is in",
        "Pictures. (A few characters that drives cannot store are written as _.)",
        "They are ordinary files. You can open any photo, video or document",
        "straight from this drive, on any computer, without ARK Cleanup.",
        "",
        "To get your files back",
        "----------------------",
        "With ARK Cleanup: open the app on your phone or computer, choose Bring",
        "everything back, and choose this drive. Files go back where they were.",
        "Nothing that is already there is replaced.",
        "",
        "Without ARK Cleanup: copy the folders you want from this drive to your",
        "phone or computer.",
        "",
        "A new phone or computer",
        "-----------------------",
        "Install ARK Cleanup on it, choose Bring everything back, and choose this",
        "drive. Then turn on Back up by itself there too.",
        "",
        "A bigger drive",
        "--------------",
        "Copy this whole \"ARK Cleanup\" folder to the new drive. Then choose the",
        "new drive in the app. ARK Cleanup finds what is already there and copies",
        "only what is new.",
        "",
        "One drive is not enough for what you cannot replace",
        "---------------------------------------------------",
        "A drive can fail, get lost or be stolen. For photos and papers that",
        "matter, keep a second copy of this folder on another drive, in another",
        "place, and bring it up to date every few months.",
        "",
        "The hidden files",
        "----------------",
        "Files here whose names start with \".ark\" are the app's own notes: which",
        "files it copied, and when. Leave them where they are.",
        "",
        "ARK Cleanup is free: https://github.com/ir-dev/ark-cleanup-backup",
    ];

    /// <summary>
    /// What <see cref="Readme"/> says, the same from every app: plain ASCII with CR LF line ends, so the oldest Notepad
    /// shows it right. <see cref="ReadmeDue"/> says when an app writes it. See movecore.readme_text.
    /// </summary>
    public static string ReadmeText() => string.Join("\r\n", ReadmeLines) + "\r\n";

    private static readonly string[] NoOldReadmes = [];

    /// <summary>
    /// The SHA-256 (hex, lower case) of every Read me text an earlier version of the apps wrote. Only a file that is
    /// exactly one of these is replaced by the current text. None yet: this text is the first. See movecore.README_OLD.
    /// </summary>
    public static IReadOnlyList<string> ReadmeOld => ReadmeOldHere.Value ?? NoOldReadmes;

    /// <summary>Tests only: a <see cref="ReadmeOld"/> for the code that runs from here on in this flow (the Mac's tests patch README_OLD).</summary>
    internal static readonly AsyncLocal<IReadOnlyList<string>?> ReadmeOldHere = new();

    /// <summary>
    /// Should the app write <see cref="Readme"/> now? sha256: the hex SHA-256 of the file the drive holds under that
    /// name, null when it has none. Yes when it has none, or holds exactly a text an earlier version wrote
    /// (<see cref="ReadmeOld"/>, any case of hex). Anything else is left alone: the current text, a text a newer version
    /// wrote, or a file the family made or added notes to (one longer than 64 KiB is never read, and is left alone too).
    /// See movecore.readme_due.
    /// </summary>
    public static bool ReadmeDue(string? sha256) => sha256 is null || ReadmeOld.Contains(sha256.ToLowerInvariant(), StringComparer.Ordinal);
}
