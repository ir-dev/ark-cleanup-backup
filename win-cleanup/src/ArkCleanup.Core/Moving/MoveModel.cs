using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ArkCleanup.Moving;

/// <summary>Where one file is in a move (move-spec/SPEC.md, "The move").</summary>
public enum MoveState
{
    Waiting,
    Copying,
    Copied,
    Checking,
    /// <summary>The copy on the drive passed the check and has its real name: the original may now go.</summary>
    Safe,
    /// <summary>The original is gone; the drive's index and the Moved list are still to be written.</summary>
    Removed,
    Done,
    Failed,
    Skipped,
}

/// <summary>How a drive is reached.</summary>
public enum DriveKind
{
    /// <summary>A folder Windows can open: a plugged-in drive (E:\), a mapped drive (Z:\) or a share (\\router\usb).</summary>
    Folder,
    /// <summary>A drive over FTP or FTPS: the router's at home, or a server the person typed (<see cref="DriveRecord.Beyond"/>).</summary>
    Ftp,
    /// <summary>A cloud folder on this PC that its own sync app keeps (OneDrive, Dropbox, Google Drive). ARK Cleanup never signs in to the cloud.</summary>
    Cloud,
}

/// <summary>The contents of ARK Cleanup/.ark-destination: which drive this is, whatever address it has today.</summary>
public sealed record DriveMarker
{
    public string App { get; init; } = "ARK Cleanup";
    public int V { get; init; } = 1;
    public required string Id { get; init; }
    public required string Created { get; init; }
}

/// <summary>
/// One file in the drive's ARK Cleanup/&lt;device&gt;/.ark-index.json. Another app (or a later version) may have written
/// the entry: nothing is required, and keys this version does not know are kept in <see cref="Extra"/> and written back
/// (among them what Check my backup noted: "checked" and "damaged", <see cref="MoveCore.IsDamaged"/>). A text the
/// entry does not have (or has as null) reads as "": the generated reader hands an init-only property null for a
/// missing key, and one entry must never stop a run.
/// </summary>
public sealed record DriveIndexEntry
{
    /// <summary>The path below the device folder, "/"-separated.</summary>
    [JsonConverter(typeof(DriveTextConverter))]
    public string Remote { get => _remote; init => _remote = value ?? ""; }
    private readonly string _remote = "";
    [JsonConverter(typeof(DriveTextConverter))]
    public string Source { get => _source; init => _source = value ?? ""; }
    private readonly string _source = "";
    public long Size { get; init; }
    /// <summary>Milliseconds since 1970 (UTC).</summary>
    public long Mtime { get; init; }
    [JsonConverter(typeof(DriveTextConverter))]
    public string Sha256 { get => _sha256; init => _sha256 = value ?? ""; }
    private readonly string _sha256 = "";
    /// <summary>When the copy was checked (ISO 8601, UTC).</summary>
    [JsonConverter(typeof(DriveTextConverter))]
    public string Moved { get => _moved; init => _moved = value ?? ""; }
    private readonly string _moved = "";
    /// <summary>There (and true) only while the original was left on the device (a backup); dropped when the original is removed.</summary>
    public bool? Kept { get; init; }
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>ARK Cleanup/&lt;device&gt;/.ark-index.json: every file this device moved or backed up to the drive.</summary>
public sealed record DriveIndex
{
    public string App { get; init; } = "ARK Cleanup";
    public int V { get; init; } = 1;
    [JsonConverter(typeof(DriveTextConverter))]
    public string Device { get; init; } = "";
    public List<DriveIndexEntry> Files { get; init; } = [];
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>What the speed check measured (and later moves refined).</summary>
public sealed record SpeedProfile
{
    public double WriteBps { get; init; }
    public double ReadBps { get; init; }
    public double PerFileS { get; init; }
    public string Measured { get; init; } = "";
}

/// <summary>A remembered drive, in drives.json. Never holds a password: FTP passwords live in Credential Manager.</summary>
public sealed record DriveRecord
{
    /// <summary>The marker's id.</summary>
    public required string Id { get; init; }
    public required string Label { get; init; }
    public DriveKind Kind { get; init; }
    /// <summary>Folder drives: the folder ARK Cleanup/ goes into (E:\, Z:\, \\router\usb).</summary>
    public string? Path { get; init; }
    /// <summary>FTP drives: the address as the person gave it or as it was found (an IP address, or a name that resolved to home addresses).</summary>
    public string? Host { get; init; }
    public int Port { get; init; }
    /// <summary>FTP drives: the folder on the server ARK Cleanup/ goes into ("/" or "/usb1").</summary>
    public string? FtpPath { get; init; }
    public string? User { get; init; }
    /// <summary>The FTP password is kept in Credential Manager.</summary>
    public bool Remember { get; init; }
    /// <summary>The last connection was plain FTP (the server did not accept AUTH TLS).</summary>
    public bool Plain { get; init; }
    public bool PluggedIn { get; init; }
    public string? FileSystem { get; init; }
    public SpeedProfile? Speed { get; init; }
    /// <summary>
    /// An FTP server the person typed that is not on the home network (SPEC.md "Servers beyond home"). Only a drive
    /// with this set may ever be reached off the home network; one without it is refused if its name resolves there.
    /// </summary>
    public bool Beyond { get; init; }
    /// <summary>Beyond home: the SHA-256 of the certificate the person accepted with "Use it anyway".</summary>
    public string? Pin { get; init; }
    /// <summary>Beyond home: the person accepted that this server does not encrypt.</summary>
    public bool PlainOk { get; init; }
}

/// <summary>drives.json.</summary>
public sealed record DriveList
{
    public List<DriveRecord> Drives { get; init; } = [];
}

/// <summary>One file of a move, as the journal keeps it.</summary>
public sealed class MoveItem
{
    public required string Source { get; init; }
    /// <summary>What <see cref="MoveCore.RemotePath"/> was given for this file.</summary>
    public required string Relative { get; init; }
    /// <summary>Where the file is meant to go, from the drive's top folder ("ARK Cleanup/PC/Videos/a.mp4").</summary>
    public required string Remote { get; init; }
    public long Size { get; set; }
    /// <summary>Milliseconds since 1970 (UTC), recorded before copying.</summary>
    public long Mtime { get; set; }
    public MoveState State { get; set; }
    /// <summary>Bytes the drive is known to have (copying), always a whole number of chunks except at the end.</summary>
    public long Offset { get; set; }
    /// <summary>SHA-256 (hex) of each chunk copied so far.</summary>
    public List<string> Chunks { get; init; } = [];
    public string? Sha256 { get; set; }
    /// <summary>Where the checked copy ended up (differs from Remote after a name collision).</summary>
    public string? Final { get; set; }
    public string? Reason { get; set; }
    /// <summary>The finding the file came from (for the screen and the audit log).</summary>
    public string? FindingId { get; init; }
    /// <summary>A cloud folder on the same disk: the unfinished copy is a hard link to the original, never to be written into.</summary>
    public bool Linked { get; set; }

    public bool IsFinished => State is MoveState.Done or MoveState.Failed or MoveState.Skipped;
}

/// <summary>One move: its journal, in moves/&lt;id&gt;.json. Written at most every 2 s and at every state change.</summary>
public sealed class MoveJob
{
    public required string Id { get; init; }
    public required string DriveId { get; init; }
    public required string DriveLabel { get; init; }
    public required string Device { get; init; }
    public string Started { get; init; } = "";
    /// <summary>running, paused, stopped, finished.</summary>
    public string Status { get; set; } = "running";
    /// <summary>The originals go to the Recycle Bin instead of being removed for good (organisation policy).</summary>
    public bool Recycle { get; init; }
    /// <summary>A backup: every original stays on this PC, and the index entry says "kept".</summary>
    public bool Keep { get; init; }
    public List<MoveItem> Files { get; init; } = [];

    public bool IsOpen => Status is "running" or "paused";
}

/// <summary>backup.json: the settings of Back up by itself and its last result (SPEC.md, "Back up by itself").</summary>
public sealed record BackupSettings
{
    public int V { get; init; } = 1;
    public bool On { get; init; }
    public string DriveId { get; init; } = "";
    public List<string> Folders { get; init; } = [];
    /// <summary>
    /// Folders of your own: each is also in <see cref="Folders"/> while it is ticked (SPEC.md "Folders of your own").
    /// Never null: the generated reader hands an init-only property null when backup.json has no "added" (every file
    /// written before this list existed), so null is read as empty.
    /// </summary>
    public List<AddedFolder> Added { get => _added; init => _added = value ?? []; }
    private readonly List<AddedFolder> _added = [];
    /// <summary>"memories" (photos and videos) or "all".</summary>
    public string Kinds { get; init; } = "memories";
    public bool OnBattery { get; init; }
    /// <summary>Not offered on a PC (there is no switch); honoured when it is set.</summary>
    public bool OnMetered { get; init; }
    /// <summary>Make room by itself: "never", "age", "tight" or "moved".</summary>
    public string Room { get; init; } = "never";
    /// <summary>Seconds since 1970; 0 = never.</summary>
    public long LastTry { get; init; }
    public long LastOk { get; init; }
    public int Failures { get; init; }
    /// <summary>Why the last run waited ("" when it did not): a code of SPEC.md "Why a backup waits".</summary>
    public string Wait { get; init; } = "";
    /// <summary>Files safe on the drive.</summary>
    public int Safe { get; init; }
    /// <summary>Files still to copy.</summary>
    public int Waiting { get; init; }

    // The third round (SPEC.md "A backup a family can live with"). A backup.json from before has none of these: they
    // read as zeros and an empty list. A value that is not a whole number of 0 or more reads as 0, never as an error.

    /// <summary>When the backup was turned on or given another drive (seconds since 1970): "not backed up for N days" counts from the later of this and <see cref="LastOk"/>.</summary>
    [JsonConverter(typeof(LenientCountConverter))]
    public long Since { get; init; }
    /// <summary>When copies were last read back (Check my backup).</summary>
    [JsonConverter(typeof(LenientCountConverter))]
    public long CheckedAt { get; init; }
    /// <summary>Copies a check found wrong and put aside, their originals still good, since the person last pressed OK.</summary>
    [JsonConverter(typeof(LenientCountConverter))]
    public long Damaged { get; init; }
    /// <summary>Copies a check found wrong with no good original left, since the person last pressed OK.</summary>
    [JsonConverter(typeof(LenientCountConverter))]
    public long Lost { get; init; }
    /// <summary>
    /// Up to three file names of lost copies, the newest first, for the sentence. They come from a file on a drive: text,
    /// never markup. Never null (see <see cref="Added"/>).
    /// </summary>
    [JsonConverter(typeof(LenientNamesConverter))]
    public List<string> LostNames { get => _lostNames; init => _lostNames = value ?? []; }
    private readonly List<string> _lostNames = [];
    /// <summary>
    /// Files the last run that tried every file it picked could not copy for a reason of their own
    /// (<see cref="MoveCore.CannotWhy"/>: too big for FAT32, not allowed to read it). Not a failure: the backup still counts as finished.
    /// </summary>
    [JsonConverter(typeof(LenientCountConverter))]
    public long Cannot { get; init; }
    /// <summary>"fat32" or "denied" when every one of them has that reason; "" otherwise (and for anything else in the file).</summary>
    [JsonConverter(typeof(LenientWhyConverter))]
    public string CannotWhy { get => _cannotWhy; init => _cannotWhy = value ?? ""; }
    private readonly string _cannotWhy = "";
    /// <summary>Up to three of their file names, for the sentence. Text, never markup. Never null (see <see cref="Added"/>).</summary>
    [JsonConverter(typeof(LenientNamesConverter))]
    public List<string> CannotNames { get => _cannotNames; init => _cannotNames = value ?? []; }
    private readonly List<string> _cannotNames = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>Reads cannotWhy in backup.json: "fat32" or "denied", and "" for anything else (another text, a number, a list).</summary>
public sealed class LenientWhyConverter : JsonConverter<string>
{
    public override bool HandleNull => true;

    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            if (reader.ValueTextEquals("fat32")) return "fat32";
            if (reader.ValueTextEquals("denied")) return "denied";
            return "";
        }
        reader.TrySkip();
        return "";
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value is "fat32" or "denied" ? value : "");
}

/// <summary>
/// A text in a drive's index (remote, source, sha256, moved, device), read and written back as it is. A name from a
/// damaged or hand-made index, or a Windows name, may hold half a surrogate pair ("\ud800"), which no other reader of
/// the app's JSON takes: such a name is read all the same, and written back as JSON's own \u escape, so one odd name
/// never sets the whole index aside or stops it from being written (SPEC.md "Check my backup"; the Mac's json_text).
/// </summary>
public sealed class DriveTextConverter : JsonConverter<string>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String) throw new JsonException("Not text.");
        try { return reader.GetString(); }
        catch (InvalidOperationException) { }
        byte[] raw = reader.HasValueSequence ? System.Buffers.BuffersExtensions.ToArray(reader.ValueSequence) : reader.ValueSpan.ToArray();
        return Unescape(raw);
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
    {
        if (!HasHalfPair(value)) { writer.WriteStringValue(value); return; }
        writer.WriteRawValue(Escaped(value), skipInputValidation: true);
    }

    /// <summary>The text of a JSON string as it stands between its quotes, every escape undone, half surrogate pairs and all.</summary>
    internal static string Unescape(ReadOnlySpan<byte> raw)
    {
        var sb = new StringBuilder(raw.Length);
        int start = 0, i = 0;
        while (i < raw.Length)
        {
            if (raw[i] != (byte)'\\') { i++; continue; }
            sb.Append(Encoding.UTF8.GetString(raw[start..i]));
            byte c = i + 1 < raw.Length ? raw[i + 1] : (byte)'\\';
            if (c == (byte)'u' && i + 6 <= raw.Length)
            {
                int code = 0;
                for (int k = i + 2; k < i + 6; k++) code = code * 16 + HexValue(raw[k]);
                sb.Append((char)code);
                i += 6;
            }
            else
            {
                sb.Append(c switch { (byte)'b' => '\b', (byte)'f' => '\f', (byte)'n' => '\n', (byte)'r' => '\r', (byte)'t' => '\t', _ => (char)c });
                i += 2;
            }
            start = i;
        }
        if (start < raw.Length) sb.Append(Encoding.UTF8.GetString(raw[start..]));
        return sb.ToString();
    }

    private static int HexValue(byte b) => b switch
    {
        >= (byte)'0' and <= (byte)'9' => b - '0',
        >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
        >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
        _ => throw new JsonException("Not a \\u escape."),
    };

    /// <summary>Half a surrogate pair somewhere in the text?</summary>
    internal static bool HasHalfPair(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { i++; continue; }
            if (char.IsSurrogate(text[i])) return true;
        }
        return false;
    }

    /// <summary>The text as a JSON string, quotes included: control characters, quotes, backslashes and half surrogate pairs escaped; the rest as it is.</summary>
    internal static string Escaped(string text)
    {
        var sb = new StringBuilder(text.Length + 16).Append('"');
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { sb.Append(c).Append(text[++i]); continue; }
            if (c is '"' or '\\') sb.Append('\\').Append(c);
            else if (c < ' ' || char.IsSurrogate(c)) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
            else sb.Append(c);
        }
        return sb.Append('"').ToString();
    }
}

/// <summary>
/// A value of a key this version does not know (in the index, in backup.json), written back exactly as it was read.
/// The usual way re-reads its text first, which fails on half a surrogate pair; this one never does.
/// </summary>
public sealed class RawJsonElementConverter : JsonConverter<JsonElement>
{
    public override JsonElement Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => JsonElement.ParseValue(ref reader);

    public override void Write(Utf8JsonWriter writer, JsonElement value, JsonSerializerOptions options)
    {
        if (value.ValueKind == JsonValueKind.Undefined) writer.WriteNullValue();
        else writer.WriteRawValue(value.GetRawText(), skipInputValidation: true);
    }
}

/// <summary>Reads a count or a time in backup.json: a whole number of 0 or more, and 0 for anything else (text, a fraction, true, a list).</summary>
public sealed class LenientCountConverter : JsonConverter<long>
{
    public override long Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number)
        {
            bool whole = true;
            foreach (byte c in reader.HasValueSequence ? System.Buffers.BuffersExtensions.ToArray(reader.ValueSequence) : reader.ValueSpan)
                if (c is < (byte)'0' or > (byte)'9') { whole = false; break; }      // a sign, a fraction or an exponent
            return whole && reader.TryGetInt64(out long n) ? n : 0;
        }
        reader.TrySkip();
        return 0;
    }

    public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}

/// <summary>Reads lostNames in backup.json: the first three entries that are text; an empty list for anything that is not a list.</summary>
public sealed class LenientNamesConverter : JsonConverter<List<string>>
{
    public override bool HandleNull => true;

    public override List<string> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var names = new List<string>();
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            reader.TrySkip();
            return names;
        }
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                string? name;
                try { name = reader.GetString(); }
                catch (InvalidOperationException) { name = null; }
                if (name is not null && names.Count < 3) names.Add(name);
            }
            else reader.TrySkip();
        }
        return names;
    }

    public override void Write(Utf8JsonWriter writer, List<string> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (string name in value ?? []) writer.WriteStringValue(name);
        writer.WriteEndArray();
    }
}

/// <summary>
/// A folder the person added to Back up by itself, and the folder below this PC's folder on the drive that its files go
/// to ("Work/Client X"). Not required on reading: an unsound entry is dropped by <see cref="OwnFolders.Clean"/>, never
/// the whole of backup.json.
/// </summary>
public sealed record AddedFolder
{
    public string Path { get; init; } = "";
    public string Target { get; init; } = "";
}

/// <summary>
/// One file in release.json: it is now only in the cloud folder, and its space comes back once the sync app has
/// uploaded it and made it online-only.
/// </summary>
public sealed record ReleaseEntry
{
    public required string Path { get; init; }
    public long Size { get; init; }
    public string DriveId { get; init; } = "";
    public string Added { get; init; } = "";
    /// <summary>A backup's copy: its original is still on this PC, so its room never counts as "free again".</summary>
    public bool Kept { get; init; }
}

/// <summary>release.json.</summary>
public sealed record ReleaseList
{
    public List<ReleaseEntry> Files { get; init; } = [];
    /// <summary>Bytes that have come back so far (files that were waiting and are now online-only).</summary>
    public long Freed { get; init; }
}

/// <summary>One file in the local Moved list (moved.json).</summary>
public sealed record MovedRecord
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Source { get; init; }
    /// <summary>Where it is, from the drive's top folder ("ARK Cleanup/PC/Videos/a.mp4").</summary>
    public required string Remote { get; init; }
    public required string DriveId { get; init; }
    public required string DriveLabel { get; init; }
    public long Size { get; init; }
    public long Mtime { get; init; }
    public required string Sha256 { get; init; }
    public required string Moved { get; init; }
    public bool BroughtBack { get; init; }
}

/// <summary>moved.json.</summary>
public sealed record MovedList
{
    public List<MovedRecord> Files { get; init; } = [];
}

/// <summary>The battery, for pausing a long move (<see cref="MoveCore.ShouldPause"/>).</summary>
public interface IPowerStatus
{
    /// <summary>Percent and charging; both null on a PC without a battery.</summary>
    (int? Percent, bool? Charging) Read();
}

/// <summary>Keeps the PC from sleeping while a move runs.</summary>
public interface IKeepAwake
{
    IDisposable Begin();
}

/// <summary>How an original goes once its copy is safe on the drive.</summary>
public interface ILocalRemover
{
    /// <summary>Null when it is gone; otherwise the reason it stays (after "Skipped: ").</summary>
    string? Remove(string path);
}

/// <summary>Passwords for FTP drives (Credential Manager on Windows).</summary>
public interface ICredentialStore
{
    void Save(string driveKey, string user, string password);
    (string User, string Password)? Read(string driveKey);
    void Delete(string driveKey);
}

public sealed class NoPower : IPowerStatus
{
    public static readonly NoPower Instance = new();
    public (int? Percent, bool? Charging) Read() => (null, null);
}

public sealed class NoKeepAwake : IKeepAwake
{
    public static readonly NoKeepAwake Instance = new();
    public IDisposable Begin() => new Nothing();
    private sealed class Nothing : IDisposable { public void Dispose() { } }
}

/// <summary>Credentials kept only while the app runs (the sample PC, tests).</summary>
public sealed class MemoryCredentialStore : ICredentialStore
{
    private readonly Dictionary<string, (string, string)> _items = new(StringComparer.Ordinal);
    public void Save(string driveKey, string user, string password) { lock (_items) _items[driveKey] = (user, password); }
    public (string User, string Password)? Read(string driveKey) { lock (_items) return _items.TryGetValue(driveKey, out var v) ? v : null; }
    public void Delete(string driveKey) { lock (_items) _items.Remove(driveKey); }
}

/// <summary>Removes the original for good (SPEC decision 2), or puts it in the Recycle Bin when policy forbids permanent deletion.</summary>
public sealed class FileRemover(Action<string>? recycle = null) : ILocalRemover
{
    public string? Remove(string path)
    {
        try
        {
            if (recycle is not null) { recycle(path); return null; }
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
            File.Delete(path);
            return null;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (UnauthorizedAccessException) { return MoveWords.ReasonRefused; }
        catch (IOException) { return MoveWords.ReasonInUse; }
        catch (Exception) when (recycle is not null) { return MoveWords.ReasonRefused; }
    }
}
