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
public sealed class SafeDelete(IFileFacts facts, CancellationToken cancel = default)
{
    private readonly Walker _walker = new(facts, cancel);

    /// <summary>Deletes a file, or a folder with everything in it.</summary>
    public DeleteOutcome Whole(string path)
    {
        FileAttributes attrs;
        try { attrs = File.GetAttributes(path); }
        catch (FileNotFoundException) { return DeleteOutcome.None; }
        catch (DirectoryNotFoundException) { return DeleteOutcome.None; }
        var self = new Entry(path, Path.GetFileName(path), (attrs & FileAttributes.Directory) != 0, 0, attrs, default, default);
        if (_walker.IsLink(self)) return DeleteLinkOnly(self);
        if (!self.IsDirectory)
        {
            long size = SizeOfFile(path, attrs);
            return DeleteFile(path, attrs, size);
        }
        var outcome = Contents(path);
        outcome = outcome.Plus(RemoveEmptyDir(path));
        return outcome;
    }

    /// <summary>Deletes everything inside a folder and keeps the folder.</summary>
    public DeleteOutcome Contents(string dir)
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
                if (!PathUtil.Same(current, dir)) total = total.Plus(RemoveEmptyDir(current));
                continue;
            }
            stack.Push((current, true));
            foreach (var e in _walker.List(current))
            {
                if ((e.Attributes & FileAttributes.ReparsePoint) != 0 && _walker.IsLink(e)) { total = total.Plus(DeleteLinkOnly(e)); continue; }
                if (e.IsDirectory) { stack.Push((e.Path, false)); continue; }
                total = total.Plus(DeleteFile(e.Path, e.Attributes, _walker.SizeOf(e)));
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

    private static DeleteOutcome DeleteFile(string path, FileAttributes attrs, long size)
    {
        try
        {
            if ((attrs & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);     // Go's module cache and git objects are read-only
            File.Delete(path);
            return new DeleteOutcome(size, 1, 0, null, null);
        }
        catch (FileNotFoundException) { return DeleteOutcome.None; }
        catch (DirectoryNotFoundException) { return DeleteOutcome.None; }
        catch (UnauthorizedAccessException) { return new DeleteOutcome(0, 0, 1, path, "Windows refused access"); }
        catch (IOException) { return new DeleteOutcome(0, 0, 1, path, "In use by an app that is open"); }
    }

    private static DeleteOutcome RemoveEmptyDir(string dir)
    {
        try
        {
            var attrs = File.GetAttributes(dir);
            if ((attrs & FileAttributes.ReadOnly) != 0) File.SetAttributes(dir, attrs & ~FileAttributes.ReadOnly);
            Directory.Delete(dir, recursive: false);
        }
        catch (Exception) { /* not empty because something inside was skipped: already counted */ }
        return DeleteOutcome.None;
    }

    /// <summary>Removes a junction or symbolic link itself. The folder it points to is never entered.</summary>
    private static DeleteOutcome DeleteLinkOnly(in Entry e)
    {
        try
        {
            if (e.IsDirectory && OperatingSystem.IsWindows()) Directory.Delete(e.Path, recursive: false);   // RemoveDirectory on a junction removes the junction
            else File.Delete(e.Path);                                                                     // unlink on POSIX removes the link, not the target
            return DeleteOutcome.None;
        }
        catch (Exception) { return new DeleteOutcome(0, 0, 1, e.Path, "A link ARK Cleanup could not remove"); }
    }
}
