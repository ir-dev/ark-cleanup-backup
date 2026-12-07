using System.Security;
using ArkCleanup.Platform;

namespace ArkCleanup.Moving;

/// <summary>The answer to adding a folder or naming its folder on the drive: the new settings, or why not.</summary>
/// <param name="Settings">The settings to save; null when refused.</param>
/// <param name="Problem">"" or a code of <see cref="MoveWords.BackupFolderRefused"/>.</param>
/// <param name="Folder">For "taken_target": the folder that already goes there.</param>
/// <param name="Target">For "taken_target": where it goes.</param>
public sealed record OwnFolderResult(BackupSettings? Settings, string Problem = "", string Folder = "", string Target = "")
{
    public bool Ok => Settings is not null;

    /// <summary>The refusal in the shared words, with {drive} the backup's drive (null: none chosen yet).</summary>
    public string Text(string? drive) => Ok ? "" : MoveWords.BackupFolderRefused(Problem, drive, Folder, Target);
}

/// <summary>
/// Folders of your own (move-spec/SPEC.md): any folder on this PC added to Back up by itself, with the folder below this
/// PC's folder on the drive that its files go to. The Mac's backup.py is the reference. The screen asks for the folder
/// with Windows' own folder chooser, offers <see cref="DefaultTarget"/>, shows each refusal in
/// <see cref="MoveWords.BackupFolderRefused"/>'s words and saves the answer through <see cref="Apply"/>.
/// </summary>
public sealed class OwnFolders(KnownFolders known, IFileFacts? facts = null)
{
    private static readonly char Sep = System.IO.Path.DirectorySeparatorChar;
    private readonly IFileFacts _facts = facts ?? new PortableFileFacts();

    /// <summary>The folders the screen always offers to tick, when this PC has them. Any other folder is "added".</summary>
    public IReadOnlyList<string> Usual() =>
        new[] { known.Pictures, known.Videos, known.Desktop, known.Documents, known.Downloads, known.Music }
            .Where(f => !string.IsNullOrEmpty(f) && Directory.Exists(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// Folders that belong to Windows or to the apps: never a folder to back up, nor anything inside them. In the user
    /// folder that is AppData; elsewhere these.
    /// </summary>
    private IEnumerable<string> SystemFolders() =>
        new[] { known.Windows, known.ProgramFiles, known.ProgramFilesX86, known.ProgramData, known.LocalAppData, known.RoamingAppData, known.LocalLow }
            .Where(f => !string.IsNullOrEmpty(f) && System.IO.Path.IsPathFullyQualified(f));

    /// <summary>
    /// "" when the person may add this folder, else the code: "gone" (not a folder), "hidden" (a link, a hidden
    /// folder, or a name starting with a dot on the way down), "too_big" (a whole disk, the user folder or a folder
    /// above it), "system" (AppData, Windows, Program Files, ProgramData). As on the Mac, the folder above the chosen
    /// one counts by name only: the backup walks down from the chosen folder and never looks above it.
    /// </summary>
    public string FolderProblem(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !System.IO.Path.IsPathFullyQualified(path)) return "gone";
            string full = Norm(path);
            var dir = new DirectoryInfo(full);
            if (!dir.Exists) return "gone";
            if (IsLink(full, dir.Attributes)) return "hidden";
            string root = Norm(System.IO.Path.GetPathRoot(full) ?? full);
            string profile = Norm(known.UserProfile);
            if (Same(full, root) || Inside(profile, full)) return "too_big";
            // After the whole-disk check: Windows marks every drive's root (C:\, D:\) hidden and system.
            if ((dir.Attributes & FileAttributes.Hidden) != 0) return "hidden";
            string top;
            if (Inside(full, profile))
            {
                top = profile;
                string first = full[(profile.Length + 1)..].Split(Sep)[0];
                if (string.Equals(first, "AppData", StringComparison.OrdinalIgnoreCase)) return "system";
            }
            else
            {
                if (SystemFolders().Any(d => Inside(full, Norm(d)))) return "system";
                top = root;
            }
            return full[top.Length..].Split(Sep, StringSplitOptions.RemoveEmptyEntries).Any(p => p.StartsWith('.')) ? "hidden" : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or SecurityException)
        {
            return "gone";
        }
    }

    /// <summary>
    /// "" when the person may add this folder, else the code: <see cref="FolderProblem"/>, "listed" (a usual folder,
    /// ticked or not, or one already in the list) or "on_drive" (on the backup's own drive, where the copies go).
    /// </summary>
    /// <param name="driveRoot">The backup's drive when it is a folder on this PC (<see cref="DriveRoot"/>), else null.</param>
    public string Check(string path, BackupSettings s, string? driveRoot)
    {
        s = Clean(s);
        string code = FolderProblem(path);
        if (code.Length > 0) return code;
        string full = Norm(path);
        if (Usual().Concat(s.Folders).Concat(s.Added.Select(a => a.Path)).Any(f => SamePath(f, full))) return "listed";
        if (!string.IsNullOrEmpty(driveRoot) && SafeInside(full, driveRoot)) return "on_drive";
        return "";
    }

    /// <summary>The backup's drive as a folder on this PC: a drive plugged in, or the whole of a cloud folder. Null for a drive on the network.</summary>
    public static string? DriveRoot(DriveRecord? drive, ICloudFiles cloud) => drive switch
    {
        { Kind: DriveKind.Cloud, Path: { } p } => CloudTarget.FolderOf(p, cloud.Find())?.Path ?? p,
        { Kind: DriveKind.Folder, Path: { } p } => p,
        _ => null,
    };

    /// <summary>
    /// Where an added folder goes unless the person says otherwise: the place a move would give it (its path below the
    /// user folder, made safe), or for a folder outside the user folder its own name. "" when that is not a usable name.
    /// </summary>
    public string DefaultTarget(string path)
    {
        try
        {
            string rel = DriveFiles.Relative(path, known.UserProfile);
            if (rel.Length == 0 || rel.StartsWith("Other/", StringComparison.Ordinal)) rel = System.IO.Path.GetFileName(Norm(path));
            string target = string.Join('/', rel.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(MoveCore.SafeName));
            return MoveCore.TargetProblem(target).Length > 0 ? "" : target;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return ""; }
    }

    /// <summary>Adds a folder of the person's own, ticked at once, with the folder on the drive its files go to.</summary>
    public OwnFolderResult Add(BackupSettings s, string path, string? target, string? driveRoot)
    {
        s = Clean(s);
        string code = Check(path, s, driveRoot);
        if (code.Length > 0) return new OwnFolderResult(null, code);
        string full = Norm(path);
        var (named, refused) = Usable(target, full, s);
        if (refused is not null) return refused;
        return new OwnFolderResult(s with
        {
            Added = [.. s.Added, new AddedFolder { Path = full, Target = named }],
            Folders = [.. s.Folders.Where(f => !SamePath(f, full)), full],
        });
    }

    /// <summary>Another folder on the drive for an added folder. What is already on the drive stays where it is.</summary>
    public OwnFolderResult Retarget(BackupSettings s, string path, string? target)
    {
        s = Clean(s);
        var was = s.Added.FirstOrDefault(a => SamePath(a.Path, path));
        if (was is null) return new OwnFolderResult(null, "not_added");
        var (named, refused) = Usable(target, was.Path, s);
        if (refused is not null) return refused;
        return new OwnFolderResult(s with { Added = s.Added.Select(a => ReferenceEquals(a, was) ? a with { Target = named } : a).ToList() });
    }

    /// <summary>No longer backed up. Its copies stay on the drive, and Make room never touches its files again.</summary>
    public static BackupSettings Remove(BackupSettings s, string path) => s with
    {
        Added = s.Added.Where(a => !SamePath(a.Path, path)).ToList(),
        Folders = s.Folders.Where(f => !SamePath(f, path)).ToList(),
    };

    /// <summary>Changes backup.json with one of the calls above, under the store's lock; nothing is written when it is refused.</summary>
    public static OwnFolderResult Apply(MoveStore store, Func<BackupSettings, OwnFolderResult> change)
    {
        OwnFolderResult answer = new(null, "not_added");
        store.UpdateBackup(b =>
        {
            answer = change(b);
            return answer.Settings ?? b;
        });
        return answer;
    }

    /// <summary>The settings without added folders that are not sound: no full path, a target that cannot be used, or a path twice.</summary>
    public static BackupSettings Clean(BackupSettings s)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var keep = s.Added.Where(a => a is not null && !string.IsNullOrWhiteSpace(a.Path) && System.IO.Path.IsPathFullyQualified(a.Path)
            && MoveCore.TargetProblem(a.Target).Length == 0 && seen.Add(Trim(a.Path))).ToList();
        return keep.Count == s.Added.Count ? s : s with { Added = keep };
    }

    /// <summary>
    /// A file's <c>relative</c> path for the backup (SPEC.md): inside the innermost ticked added folder it lies in, that
    /// folder's target and the path below it; else where a move would put it (<see cref="DriveFiles.Relative"/>).
    /// </summary>
    public static string Relative(string path, BackupSettings s, string profile)
    {
        string top = "", target = "";
        foreach (var a in s.Added)
        {
            string p = Trim(a.Path);
            if (p.Length > top.Length && path.StartsWith(p + Sep, StringComparison.OrdinalIgnoreCase) && s.Folders.Any(f => SamePath(f, a.Path)))
                (top, target) = (p, a.Target);
        }
        return top.Length == 0 ? DriveFiles.Relative(path, profile) : target + "/" + path[(top.Length + 1)..].Replace('\\', '/');
    }

    // ------------------------------------------------------------------------------------------ helpers

    /// <summary>What the person typed as a usable target, or why it cannot be used.</summary>
    private (string Target, OwnFolderResult? Refused) Usable(string? text, string path, BackupSettings s)
    {
        string target = MoveCore.CleanTarget(text);
        string code = MoveCore.TargetProblem(target);
        if (code.Length > 0) return ("", new OwnFolderResult(null, code));
        if (TargetsInUse(s, path).TryGetValue(target, out var other)) return ("", new OwnFolderResult(null, "taken_target", other.Folder, other.Target));
        return (target, null);
    }

    /// <summary>
    /// The folders on the drive that other folders of this backup already go to, ignoring case: target → (folder,
    /// target). The usual folders keep their own (Pictures goes to Pictures), ticked or not.
    /// </summary>
    private Dictionary<string, (string Folder, string Target)> TargetsInUse(BackupSettings s, string skip)
    {
        var used = new Dictionary<string, (string Folder, string Target)>(StringComparer.OrdinalIgnoreCase);
        foreach (string f in Usual().Concat(s.Folders))
        {
            if (SamePath(f, skip) || s.Added.Any(a => SamePath(a.Path, f))) continue;
            try
            {
                string t = DriveFiles.Relative(f, known.UserProfile);
                used.TryAdd(t, (f, t));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { }
        }
        foreach (var a in s.Added)
            if (!SamePath(a.Path, skip)) used.TryAdd(a.Target, (a.Path, a.Target));
        return used;
    }

    private bool IsLink(string path, FileAttributes a) =>
        (a & FileAttributes.ReparsePoint) != 0 && _facts.GetLinkKind(path, a) is LinkKind.Link or LinkKind.Unknown;

    private static string Norm(string path) => System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));

    private static string Trim(string path) => System.IO.Path.TrimEndingDirectorySeparator(path);

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>path is top or inside it (both already full and trimmed; top may be a disk's root).</summary>
    private static bool Inside(string path, string top) =>
        Same(path, top) || path.StartsWith(top.EndsWith(Sep) ? top : top + Sep, StringComparison.OrdinalIgnoreCase);

    private static bool SafeInside(string path, string top)
    {
        try { return Inside(Norm(path), Norm(top)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return false; }
    }

    private static bool SamePath(string a, string b)
    {
        try { return Same(Norm(a), Norm(b)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return Same(a, b); }
    }
}
