using System.Text.Json;

namespace ArkCleanup.Moving;

/// <summary>A cloud folder on this PC that its own sync app keeps: "OneDrive" at C:\Users\me\OneDrive.</summary>
public sealed record CloudFolder(string Label, string Path);

/// <summary>
/// What only the platform can do for a cloud folder (move-spec/SPEC.md, "A cloud folder on a computer"). ARK Cleanup
/// never signs in to a cloud here and holds no token: the sync app does the uploading. Windows answers in
/// ArkCleanup.Windows; tests use a fake.
/// </summary>
public interface ICloudFiles
{
    /// <summary>The cloud folders the sync apps themselves registered on this PC. Found, never typed.</summary>
    IReadOnlyList<CloudFolder> Find();
    /// <summary>Makes <paramref name="link"/> a second name for the file <paramref name="existing"/> (same disk only). False when it cannot.</summary>
    bool TryHardLink(string existing, string link);
    /// <summary>Asks the sync app to keep the file online-only (Windows: mark it unpinned). Never throws.</summary>
    void MakeOnlineOnly(string path);
    /// <summary>True once the file's content is no longer on this PC; false while it still is; null when the folder does not say.</summary>
    bool? IsOnlineOnly(string path);
}

/// <summary>No cloud folders (not Windows, the sample PC).</summary>
public sealed class NoCloudFiles : ICloudFiles
{
    public static readonly NoCloudFiles Instance = new();
    public IReadOnlyList<CloudFolder> Find() => [];
    public bool TryHardLink(string existing, string link) => false;
    public void MakeOnlineOnly(string path) { }
    public bool? IsOnlineOnly(string path) => null;
}

/// <summary>A drive whose unfinished copy can be a second name for the original, so the copy takes no extra room.</summary>
public interface ILinkTarget
{
    /// <summary>
    /// Makes <paramref name="path"/> a hard link to <paramref name="localSource"/>. False when it cannot (another disk,
    /// a file system without links): the engine then copies as usual. The engine never writes into a linked file.
    /// </summary>
    Task<bool> TryLinkAsync(string localSource, string path, CancellationToken ct);
    /// <summary>Where a path on this drive is on this PC.</summary>
    string LocalPath(string path);
    ICloudFiles Cloud { get; }
}

/// <summary>
/// A cloud folder on this PC as a destination. It is a folder (<see cref="FolderTarget"/>) with three differences
/// (SPEC.md, "Cloud folders change three steps"): the copy may be a hard link when the folder is on the same disk; free
/// space is unknown (-1), so no room check and no speed test; and after the original is removed the file is marked
/// online-only and counted as "free again" only once the sync app has made it so (<see cref="CloudRelease"/>).
/// </summary>
public sealed class CloudTarget(string root, ICloudFiles cloud, IVolumeInfo? volume = null) : IMoveTarget, IMoveTargetSource, ILinkTarget
{
    private readonly FolderTarget _folder = new(root, volume);

    /// <summary>The folder ARK Cleanup/ lives in: &lt;cloud folder&gt;\Apps when a phone already made Apps\ARK Cleanup there, else the cloud folder.</summary>
    public string Root { get; } = root;
    public ICloudFiles Cloud { get; } = cloud;
    public string? FileSystem => _folder.FileSystem;
    public bool CanRewriteInPlace => true;
    public bool IsPlain => false;

    /// <summary>SPEC.md "In a cloud folder": use &lt;cloud folder&gt;/Apps/ARK Cleanup when it is already there, otherwise &lt;cloud folder&gt;/ARK Cleanup.</summary>
    public static string RootFor(string cloudFolder)
    {
        string apps = Path.Combine(cloudFolder, "Apps");
        return Directory.Exists(Path.Combine(apps, MoveCore.Root)) ? apps : cloudFolder;
    }

    /// <summary>The found cloud folder a root belongs to (the root itself, or its parent when the root is its Apps folder); null when it is in none.</summary>
    public static CloudFolder? FolderOf(string root, IEnumerable<CloudFolder> found)
    {
        string r = Path.TrimEndingDirectorySeparator(root);
        foreach (var f in found)
        {
            string p = Path.TrimEndingDirectorySeparator(f.Path);
            if (Same(r, p) || Same(r, Path.Combine(p, "Apps"))) return f;
        }
        return null;
    }

    /// <summary>Is <paramref name="path"/> inside <paramref name="folder"/> (or the folder itself)?</summary>
    public static bool IsInside(string path, string folder)
    {
        string p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), f = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return Same(p, f) || p.StartsWith(f + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public Task<IMoveTarget> OpenAsync(CancellationToken ct)
    {
        if (!Directory.Exists(Root)) throw new DriveGoneException();
        return Task.FromResult<IMoveTarget>(new CloudTarget(Root, Cloud, volume));
    }

    public string LocalPath(string path) => _folder.Full(path);

    public async Task<bool> TryLinkAsync(string localSource, string path, CancellationToken ct)
    {
        await _folder.DeleteAsync(path, ct).ConfigureAwait(false);
        try { return Cloud.TryHardLink(localSource, _folder.Full(path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public Task EnsureFolderAsync(string path, CancellationToken ct) => _folder.EnsureFolderAsync(path, ct);
    public Task<long> SizeAsync(string path, CancellationToken ct) => _folder.SizeAsync(path, ct);

    /// <summary>A write from the start replaces whatever has the name, so a leftover hard link to an original is never written into.</summary>
    public async Task<TargetWriter> OpenWriteAsync(string path, long offset, CancellationToken ct)
    {
        if (offset == 0) await _folder.DeleteAsync(path, ct).ConfigureAwait(false);
        return await _folder.OpenWriteAsync(path, offset, ct).ConfigureAwait(false);
    }

    public Task<Stream> OpenReadAsync(string path, long offset, CancellationToken ct) => _folder.OpenReadAsync(path, offset, ct);
    public Task<bool> RenameAsync(string from, string to, CancellationToken ct) => _folder.RenameAsync(from, to, ct);
    public Task DeleteAsync(string path, CancellationToken ct) => _folder.DeleteAsync(path, ct);
    public Task<bool> SetModifiedAsync(string path, DateTime utc, CancellationToken ct) => _folder.SetModifiedAsync(path, utc, ct);
    /// <summary>Unknown: what counts is the room in the cloud, and the sync app does not say.</summary>
    public Task<long> FreeBytesAsync(CancellationToken ct) => Task.FromResult(-1L);
    public Task<bool> IsReachableAsync(CancellationToken ct) => _folder.IsReachableAsync(ct);
    public Task<IReadOnlyList<string>> ListFoldersAsync(string path, CancellationToken ct) => _folder.ListFoldersAsync(path, ct);
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>
/// release.json (SPEC.md): files that are now only in a cloud folder. Each is marked online-only at once and again at
/// every sweep while the sync app is still uploading it; its size counts as "free again" only once the folder reports
/// it online-only. A file that is gone, or that has waited 30 days, leaves the list.
/// </summary>
public static class CloudRelease
{
    private static readonly TimeSpan GiveUp = TimeSpan.FromDays(30);

    /// <summary>
    /// Queues a file and asks for it to be online-only. True when it already is (its room is back).
    /// <paramref name="kept"/>: a backup's copy, whose original is still here, so it never counts as freed.
    /// </summary>
    public static bool Queue(MoveStore store, ICloudFiles cloud, string path, long size, string driveId, TimeProvider time, bool kept)
    {
        cloud.MakeOnlineOnly(path);
        if (cloud.IsOnlineOnly(path) == true)
        {
            var list = store.Release();
            if (list.Files.Any(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase)))
                store.SaveRelease(list with { Files = list.Files.Where(f => !string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase)).ToList() });
            return true;
        }
        store.AddRelease(new ReleaseEntry { Path = path, Size = size, DriveId = driveId, Added = DriveFiles.Iso(time.GetUtcNow()), Kept = kept });
        return false;
    }

    /// <summary>Tries again for every waiting file. Returns the bytes that came back in this sweep.</summary>
    public static long Sweep(MoveStore store, ICloudFiles cloud, TimeProvider time)
    {
        var list = store.Release();
        if (list.Files.Count == 0) return 0;
        long freed = 0;
        var keep = new List<ReleaseEntry>();
        foreach (var e in list.Files)
        {
            bool exists;
            try { exists = File.Exists(e.Path); } catch (Exception) { exists = false; }
            if (!exists) continue;
            if (cloud.IsOnlineOnly(e.Path) == true) { if (!e.Kept) freed += e.Size; continue; }
            if (DateTimeOffset.TryParse(e.Added, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var added)
                && time.GetUtcNow() - added > GiveUp) continue;
            cloud.MakeOnlineOnly(e.Path);
            keep.Add(e);
        }
        store.SaveRelease(list with { Files = keep, Freed = list.Freed + freed });
        return freed;
    }

    /// <summary>Bytes still waiting for the sync app, for a drive (or all drives).</summary>
    public static long Waiting(MoveStore store, string? driveId = null) =>
        store.Release().Files.Where(f => !f.Kept && (driveId is null || f.DriveId == driveId)).Sum(f => f.Size);
}

/// <summary>What a cloud folder is called on screen, from the name its sync app gave the folder.</summary>
public static class CloudNames
{
    /// <summary>"OneDrive" → "OneDrive"; "OneDrive - Contoso" → "OneDrive (Contoso)"; "OneDrive - Personal" → "OneDrive".</summary>
    public static string OneDrive(string folderPath)
    {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folderPath.Replace('\\', Path.DirectorySeparatorChar)));
        const string prefix = "OneDrive";
        if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return prefix;
        string tail = name[prefix.Length..].Trim(' ', '-', '(', ')');
        return tail.Length == 0 || tail.Equals("Personal", StringComparison.OrdinalIgnoreCase) ? prefix : $"{prefix} ({tail})";
    }
}

/// <summary>Reads Dropbox's own info.json (%APPDATA% or %LOCALAPPDATA%\Dropbox\info.json): {"personal":{"path":"…"},"business":{"path":"…"}}.</summary>
public static class DropboxInfo
{
    public static IReadOnlyList<CloudFolder> Parse(string json)
    {
        var list = new List<CloudFolder>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return list;
            foreach (var account in doc.RootElement.EnumerateObject())
            {
                if (account.Value.ValueKind != JsonValueKind.Object) continue;
                if (!account.Value.TryGetProperty("path", out var p) || p.ValueKind != JsonValueKind.String) continue;
                string? path = p.GetString();
                if (string.IsNullOrWhiteSpace(path)) continue;
                list.Add(new CloudFolder(account.Name == "business" ? "Dropbox (work)" : "Dropbox", path));
            }
        }
        catch (JsonException) { }
        return list;
    }
}
