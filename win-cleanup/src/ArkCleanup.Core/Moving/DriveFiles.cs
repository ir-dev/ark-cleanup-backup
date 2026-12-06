using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ArkCleanup.Json;

namespace ArkCleanup.Moving;

/// <summary>The files ARK Cleanup keeps on the drive itself (move-spec/SPEC.md, "On the drive"), and the speed check.</summary>
public static class DriveFiles
{
    public static string MarkerPath => MoveCore.Root + "/" + MoveCore.Marker;
    public static string IndexPath(string device) => MoveCore.Root + "/" + MoveCore.DeviceFolder(device) + "/" + MoveCore.Index;

    public static string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>Reads the drive's marker; null when there is none (or it is not ARK Cleanup's).</summary>
    public static async Task<DriveMarker?> ReadMarkerAsync(IMoveTarget target, CancellationToken ct)
    {
        if (await target.SizeAsync(MarkerPath, ct).ConfigureAwait(false) < 0) return null;
        var bytes = await ReadAllAsync(target, MarkerPath, 64 * 1024, ct).ConfigureAwait(false);
        try
        {
            var m = JsonSerializer.Deserialize(bytes, ArkCleanupJson.Default.DriveMarker);
            return m is { App: "ARK Cleanup", Id.Length: > 0 } ? m : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The drive's marker, made at the first check when it is missing.</summary>
    public static async Task<DriveMarker> EnsureMarkerAsync(IMoveTarget target, TimeProvider time, CancellationToken ct)
    {
        var existing = await ReadMarkerAsync(target, ct).ConfigureAwait(false);
        if (existing is not null) return existing;
        var marker = new DriveMarker { Id = Guid.NewGuid().ToString(), Created = Iso(time.GetUtcNow()) };
        await target.EnsureFolderAsync(MoveCore.Root, ct).ConfigureAwait(false);
        await WriteAllAsync(target, MarkerPath, JsonSerializer.SerializeToUtf8Bytes(marker, ArkCleanupJson.Default.DriveMarker), ct).ConfigureAwait(false);
        return marker;
    }

    /// <summary>
    /// This device's index, to add to. An index that cannot be read (cut short, damaged) is not written over: it is set
    /// aside as .ark-index.json.unreadable first, when the drive allows the rename, and a new one starts.
    /// </summary>
    public static async Task<DriveIndex> ReadIndexAsync(IMoveTarget target, string device, CancellationToken ct)
    {
        string path = IndexPath(device);
        if (await target.SizeAsync(path, ct).ConfigureAwait(false) < 0) return new DriveIndex { Device = device };
        var read = await TryReadIndexAtAsync(target, path, ct).ConfigureAwait(false);
        if (read is not null) return read;
        try { await target.RenameAsync(path, path + ".unreadable", ct).ConfigureAwait(false); }
        catch (IOException) { }
        return new DriveIndex { Device = device };
    }

    private static async Task<DriveIndex?> TryReadIndexAtAsync(IMoveTarget target, string path, CancellationToken ct)
    {
        try
        {
            var bytes = await ReadAllAsync(target, path, 256L * 1024 * 1024, ct).ConfigureAwait(false);
            var index = JsonSerializer.Deserialize(bytes, ArkCleanupJson.Default.DriveIndex);
            return index is { Files: not null } ? index : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Writes .ark-index.json.ark-part, then renames it over the old index (deleting the old one first when the rename will not replace it).</summary>
    public static async Task WriteIndexAsync(IMoveTarget target, DriveIndex index, CancellationToken ct)
    {
        string path = IndexPath(index.Device);
        string part = path + MoveCore.PartSuffix;
        await target.EnsureFolderAsync(path[..path.LastIndexOf('/')], ct).ConfigureAwait(false);
        await WriteAllAsync(target, part, JsonSerializer.SerializeToUtf8Bytes(index, ArkCleanupJson.Default.DriveIndex), ct).ConfigureAwait(false);
        if (!await target.RenameAsync(part, path, ct).ConfigureAwait(false))
        {
            await target.DeleteAsync(path, ct).ConfigureAwait(false);
            if (!await target.RenameAsync(part, path, ct).ConfigureAwait(false)) throw new IOException("The drive kept its old index.");
        }
    }

    public static async Task WriteAllAsync(IMoveTarget target, string path, byte[] data, CancellationToken ct)
    {
        var w = await target.OpenWriteAsync(path, 0, ct).ConfigureAwait(false);
        await using (w.ConfigureAwait(false))
        {
            await w.WriteAsync(data, ct).ConfigureAwait(false);
            await w.CommitAsync(ct).ConfigureAwait(false);
            await w.CompleteAsync(data.Length, ct).ConfigureAwait(false);
        }
    }

    public static async Task<byte[]> ReadAllAsync(IMoveTarget target, string path, long max, CancellationToken ct)
    {
        var s = await target.OpenReadAsync(path, 0, ct).ConfigureAwait(false);
        await using (s.ConfigureAwait(false))
        {
            using var ms = new MemoryStream();
            var buf = new byte[81920];
            int n;
            while ((n = await s.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
            {
                ms.Write(buf, 0, n);
                if (ms.Length > max) throw new IOException("Too big.");
            }
            return ms.ToArray();
        }
    }

    /// <summary>SHA-256 (hex, lower case) of a file on the drive.</summary>
    public static async Task<string> HashAsync(IMoveTarget target, string path, CancellationToken ct)
    {
        var s = await target.OpenReadAsync(path, 0, ct).ConfigureAwait(false);
        await using (s.ConfigureAwait(false))
        {
            using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[1 << 20];
            int n;
            while ((n = await s.ReadAsync(buf, ct).ConfigureAwait(false)) > 0) h.AppendData(buf, 0, n);
            return Convert.ToHexStringLower(h.GetHashAndReset());
        }
    }

    /// <summary>
    /// The speed check (SPEC.md, "The check before a move"): write up to 32 MiB to ARK Cleanup/.ark-speedtest for at
    /// most 8 s (closing included), read it back for at most 8 s, delete it; then five 1-byte .ark-probe-n files
    /// (perFileS = elapsed / 5; the deletes are not timed).
    /// </summary>
    public static async Task<SpeedProfile> ProbeAsync(IMoveTarget target, TimeProvider time, CancellationToken ct,
        long maxBytes = 32L * 1024 * 1024, double maxSeconds = 8)
    {
        string test = MoveCore.Root + "/.ark-speedtest";
        await target.EnsureFolderAsync(MoveCore.Root, ct).ConfigureAwait(false);
        var block = new byte[1 << 20];
        RandomNumberGenerator.Fill(block);
        long written = 0;
        long start = time.GetTimestamp();
        var w = await target.OpenWriteAsync(test, 0, ct).ConfigureAwait(false);
        await using (w.ConfigureAwait(false))
        {
            while (written < maxBytes && time.GetElapsedTime(start).TotalSeconds < maxSeconds)
            {
                await w.WriteAsync(block, ct).ConfigureAwait(false);
                written += block.Length;
            }
            await w.CommitAsync(ct).ConfigureAwait(false);
            await w.CompleteAsync(written, ct).ConfigureAwait(false);
        }
        double writeS = Math.Max(1e-3, time.GetElapsedTime(start).TotalSeconds);

        long read = 0;
        start = time.GetTimestamp();
        var r = await target.OpenReadAsync(test, 0, ct).ConfigureAwait(false);
        await using (r.ConfigureAwait(false))
        {
            int n;
            while (time.GetElapsedTime(start).TotalSeconds < maxSeconds && (n = await r.ReadAsync(block, ct).ConfigureAwait(false)) > 0) read += n;
        }
        double readS = Math.Max(1e-3, time.GetElapsedTime(start).TotalSeconds);
        await target.DeleteAsync(test, ct).ConfigureAwait(false);

        start = time.GetTimestamp();
        for (int i = 1; i <= 5; i++) await WriteAllAsync(target, $"{MoveCore.Root}/.ark-probe-{i}", [0x2E], ct).ConfigureAwait(false);
        double perFile = time.GetElapsedTime(start).TotalSeconds / 5;
        for (int i = 1; i <= 5; i++) await target.DeleteAsync($"{MoveCore.Root}/.ark-probe-{i}", ct).ConfigureAwait(false);

        return new SpeedProfile { WriteBps = written / writeS, ReadBps = read / readS, PerFileS = perFile, Measured = Iso(time.GetUtcNow()) };
    }

    /// <summary>What a file's <c>relative</c> path is on Windows (SPEC.md): below the user profile, else Other/&lt;drive letter&gt;/&lt;rest&gt;.</summary>
    public static string Relative(string path, string profile)
    {
        string full = Path.GetFullPath(path);
        string prof = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile));
        if (full.StartsWith(prof + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return full[(prof.Length + 1)..].Replace('\\', '/');
        string root = Path.GetPathRoot(full) ?? "";
        string rest = full[root.Length..].Replace('\\', '/');
        string drive = root.Length >= 2 && root[1] == ':' ? root[..1].ToUpperInvariant()
            : root.StartsWith(@"\\", StringComparison.Ordinal) ? string.Join('/', root.Trim('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries))
            : "";
        var sb = new StringBuilder("Other/");
        if (drive.Length > 0) sb.Append(drive).Append('/');
        sb.Append(rest.TrimStart('/'));
        return sb.ToString();
    }

    internal static long Ms(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();

    internal static DateTime FromMs(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;

    [Conditional("DEBUG")]
    internal static void Trace(string text) => Debug.WriteLine(text);
}
