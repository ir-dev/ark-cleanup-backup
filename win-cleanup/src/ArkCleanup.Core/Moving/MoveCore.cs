using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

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
    /// file the index already has with the same source, size and mtime. See movecore.backup_pick.
    /// </summary>
    public static IReadOnlyList<string> BackupPick(IEnumerable<BackupFile> files, IEnumerable<(string? Source, long Size, long Mtime)> index, long nowMs, string kinds = "memories")
    {
        var have = new HashSet<(string?, long, long)>(index);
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
}
