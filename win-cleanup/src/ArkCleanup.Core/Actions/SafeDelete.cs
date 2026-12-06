using ArkCleanup.Platform;
using ArkCleanup.Scanning;

namespace ArkCleanup.Actions;

/// <summary>What one delete did.</summary>
public readonly record struct DeleteOutcome(long BytesFreed, long FilesDeleted, long FilesSkipped, string? FirstSkipped, string? Reason)
{
    public static readonly DeleteOutcome None = new(0, 0, 0, null, null);
    public DeleteOutcome Plus(DeleteOutcome o) => new(BytesFreed + o.BytesFreed, FilesDeleted + o.FilesDeleted, FilesSkipped + o.FilesSkipped,
        FirstSkipped ?? o.FirstSkipped, Reason ?? o.Reason);
}

/// <summary>
/// Permanent deletion that cannot escape the folder it was given: a link inside is removed as a link
/// (its target is never touched), read-only files are made writable first, files in use are skipped
/// and counted, and the walk keeps going after any single failure.
/// </summary>
/// <remarks>
/// It runs elevated and as SYSTEM too (Windows temporary files, error reports), over folders where anyone may create
/// things. So nothing is deleted by a path alone: the folder's real place is read from the folder itself first
/// (<see cref="IFileFacts.RealFolder"/>), and every file, link and emptied folder is deleted only when what is actually
/// opened still lies inside it (<see cref="IFileFacts.DeleteInside"/>). A folder switched for a junction half-way
/// through therefore leads nowhere: what lies behind it is outside, and is left alone.
/// </remarks>
public sealed class SafeDelete(IFileFacts facts, CancellationToken cancel = default)
{
    internal const string ReasonChanged = "It changed while ARK Cleanup was removing it, so it was left alone";
    private readonly Walker _walker = new(facts, cancel);

    /// <summary>Deletes a file, or a folder with everything in it. A link is removed as a link, never followed.</summary>
    public DeleteOutcome Whole(string path)
    {
        FileAttributes attrs;
        try { attrs = File.GetAttributes(path); }
        catch (FileNotFoundException) { return DeleteOutcome.None; }
        catch (DirectoryNotFoundException) { return DeleteOutcome.None; }
        var self = new Entry(path, Path.GetFileName(path), (attrs & FileAttributes.Directory) != 0, 0, attrs, default, default);
        if (_walker.IsLink(self) || !self.IsDirectory)
        {
            // One entry: it must still be in the folder it was found in.
            string? parent = Path.GetDirectoryName(path);
            string? inside = parent is null ? null : facts.RealFolder(parent, followLink: true);
            if (inside is null) return Changed(path);
            return _walker.IsLink(self) ? DeleteLinkOnly(self, inside) : DeleteFile(path, SizeOfFile(path, attrs), inside);
        }
        // The folder's own real place, never through a link at its end (it may be anyone's folder in Windows\Temp).
        string? root = facts.RealFolder(path, followLink: false);
        if (root is null) return Directory.Exists(path) ? Changed(path) : DeleteOutcome.None;
        var outcome = Walk(path, root);
        outcome = outcome.Plus(RemoveEmptyDir(path, root));
        return outcome;
    }

    /// <summary>
    /// Deletes everything inside a folder and keeps the folder. A link given here is followed once, to the folder the
    /// caller named; no link below it ever is.
    /// </summary>
    public DeleteOutcome Contents(string dir)
    {
        string? root = facts.RealFolder(dir, followLink: true);
        return root is null ? DeleteOutcome.None : Walk(dir, root);
    }

    private DeleteOutcome Walk(string dir, string root)
    {
        var total = DeleteOutcome.None;
        // Post-order without recursion: (dir, entered?) pairs.
        var stack = new Stack<(string Dir, bool Visited)>();
        stack.Push((dir, false));
        while (stack.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            var (current, visited) = stack.Pop();
            if (visited)
            {
                if (!PathUtil.Same(current, dir)) total = total.Plus(RemoveEmptyDir(current, root));
                continue;
            }
            if (!PathUtil.Same(current, dir))
            {
                // Listed only while it is still a real folder inside root: one switched for a link since it was found
                // is left alone, and what it leads to is never entered.
                string? real = facts.RealFolder(current, followLink: false);
                if (real is null || !PathUtil.IsUnder(real, root, allowSame: false)) { total = total.Plus(Changed(current)); continue; }
            }
            stack.Push((current, true));
            foreach (var e in _walker.List(current))
            {
                if ((e.Attributes & FileAttributes.ReparsePoint) != 0 && _walker.IsLink(e)) { total = total.Plus(DeleteLinkOnly(e, root)); continue; }
                if (e.IsDirectory) { stack.Push((e.Path, false)); continue; }
                total = total.Plus(DeleteFile(e.Path, _walker.SizeOf(e), root));
            }
        }
        return total;
    }

    private long SizeOfFile(string path, FileAttributes attrs)
    {
        try
        {
            if (facts.IsCloudPlaceholder(attrs)) return 0;
            var fi = new FileInfo(path);
            return facts.AllocatedSize(path, fi.Length, attrs);
        }
        catch (Exception) { return 0; }
    }

    private DeleteOutcome DeleteFile(string path, long size, string root)
    {
        try
        {
            if (!facts.DeleteInside(path, root, folder: false)) return Changed(path);
            return new DeleteOutcome(size, 1, 0, null, null);
        }
        catch (FileNotFoundException) { return DeleteOutcome.None; }
        catch (DirectoryNotFoundException) { return DeleteOutcome.None; }
        catch (UnauthorizedAccessException) { return new DeleteOutcome(0, 0, 1, path, "Windows refused access"); }
        catch (IOException) { return new DeleteOutcome(0, 0, 1, path, "In use by an app that is open"); }
    }

    private DeleteOutcome RemoveEmptyDir(string dir, string root)
    {
        try { facts.DeleteInside(dir, root, folder: true); }
        catch (Exception) { /* not empty because something inside was skipped: already counted */ }
        return DeleteOutcome.None;
    }

    /// <summary>Removes a junction or symbolic link itself. The folder it points to is never entered.</summary>
    private DeleteOutcome DeleteLinkOnly(in Entry e, string root)
    {
        try
        {
            if (!facts.DeleteInside(e.Path, root, folder: e.IsDirectory)) return Changed(e.Path);
            return DeleteOutcome.None;
        }
        catch (FileNotFoundException) { return DeleteOutcome.None; }
        catch (DirectoryNotFoundException) { return DeleteOutcome.None; }
        catch (Exception) { return new DeleteOutcome(0, 0, 1, e.Path, "A link ARK Cleanup could not remove"); }
    }

    private static DeleteOutcome Changed(string path) => new(0, 0, 1, path, ReasonChanged);
}
