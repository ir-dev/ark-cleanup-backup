using System.IO.Enumeration;
using ArkCleanup.Platform;

namespace ArkCleanup.Scanning;

/// <summary>One directory entry, read once from the file system's own listing (no extra calls per file).</summary>
public readonly record struct Entry(string Path, string Name, bool IsDirectory, long Length, FileAttributes Attributes, DateTimeOffset LastWrite, DateTimeOffset Created)
{
    /// <summary>When the entry last changed or arrived here, whichever is later. A file copied in today keeps its old
    /// LastWrite but gets a new creation time, so this is the safer "age" for temporary files.</summary>
    public DateTimeOffset Touched => Created > LastWrite ? Created : LastWrite;
}

/// <summary>The size of a folder as measured: what it occupies on disk, how many files, the newest change.</summary>
public readonly record struct Measure(long Bytes, long Files, DateTimeOffset Newest, bool Partial, bool HasPlaceholders)
{
    public static readonly Measure Empty = new(0, 0, DateTimeOffset.MinValue, false, false);
}

/// <summary>
/// Reads the file system safely: never follows a link (junction, symbolic link, mount point, app alias),
/// never reads a cloud placeholder's content, counts the bytes a file really occupies, and keeps going
/// past folders it may not read (reporting the result as partial instead).
/// </summary>
public sealed class Walker(IFileFacts facts, CancellationToken cancel = default)
{
    private static readonly EnumerationOptions Options = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
        MatchType = MatchType.Simple,
    };

    public IFileFacts Facts => facts;

    /// <summary>The entries of one folder, sorted by name so every run sees the same order. Empty when unreadable.</summary>
    public List<Entry> List(string dir) => List(dir, out _);

    public List<Entry> List(string dir, out bool denied)
    {
        denied = false;
        var list = new List<Entry>();
        try
        {
            var e = new FileSystemEnumerable<Entry>(dir, static (ref FileSystemEntry x) => new Entry(
                x.ToFullPath(), x.FileName.ToString(), x.IsDirectory, x.IsDirectory ? 0 : x.Length, x.Attributes,
                x.LastWriteTimeUtc, x.CreationTimeUtc), Options);
            foreach (var item in e) list.Add(item);
        }
        catch (UnauthorizedAccessException) { denied = true; }
        catch (DirectoryNotFoundException) { }
        catch (IOException) { denied = true; }
        list.Sort(static (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    /// <summary>What a reparse-point entry is; plain entries are <see cref="LinkKind.None"/>.</summary>
    public LinkKind KindOf(in Entry e) =>
        (e.Attributes & FileAttributes.ReparsePoint) == 0 ? LinkKind.None : facts.GetLinkKind(e.Path, e.Attributes);

    /// <summary>True when the walker must not go into (or count) this entry.</summary>
    public bool IsLink(in Entry e)
    {
        var k = KindOf(e);
        return k is LinkKind.Link or LinkKind.Unknown;
    }

    /// <summary>Bytes on disk of one file entry: 0 for a cloud placeholder (its content is not here).</summary>
    public long SizeOf(in Entry e) =>
        facts.IsCloudPlaceholder(e.Attributes) ? 0 : facts.AllocatedSize(e.Path, e.Length, e.Attributes);

    /// <summary>Measures a folder (or a single file) without following links.</summary>
    public Measure MeasurePath(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.Directory) == 0)
            {
                var fi = new FileInfo(path);
                var entry = new Entry(path, fi.Name, false, fi.Length, attrs, fi.LastWriteTimeUtc, fi.CreationTimeUtc);
                if (IsLink(entry)) return Measure.Empty;
                return new Measure(SizeOf(entry), 1, entry.Touched, false, facts.IsCloudPlaceholder(attrs));
            }
            var self = new Entry(path, Path.GetFileName(path), true, 0, attrs, DateTimeOffset.MinValue, DateTimeOffset.MinValue);
            if (IsLink(self)) return Measure.Empty;
        }
        catch (FileNotFoundException) { return Measure.Empty; }
        catch (DirectoryNotFoundException) { return Measure.Empty; }
        catch (UnauthorizedAccessException) { return Measure.Empty with { Partial = true }; }
        catch (IOException) { return Measure.Empty with { Partial = true }; }
        return MeasureDir(path, null);
    }

    /// <summary>Measures a folder tree. <paramref name="onFile"/> sees every counted file (used by the home walk).</summary>
    public Measure MeasureDir(string dir, Action<Entry>? onFile)
    {
        long bytes = 0, files = 0;
        var newest = DateTimeOffset.MinValue;
        bool partial = false, placeholders = false;
        var stack = new Stack<string>();
        stack.Push(dir);
        while (stack.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            string current = stack.Pop();
            var entries = List(current, out bool denied);
            partial |= denied;
            foreach (var e in entries)
            {
                if ((e.Attributes & FileAttributes.ReparsePoint) != 0 && IsLink(e)) continue;
                if (e.IsDirectory)
                {
                    stack.Push(e.Path);
                    continue;
                }
                files++;
                if (facts.IsCloudPlaceholder(e.Attributes)) { placeholders = true; continue; }
                bytes += facts.AllocatedSize(e.Path, e.Length, e.Attributes);
                var t = e.Touched;
                if (t > newest) newest = t;
                onFile?.Invoke(e);
            }
        }
        return new Measure(bytes, files, newest, partial, placeholders);
    }

    /// <summary>Expands a backslash pattern with `*` segments under a base folder, in sorted order.</summary>
    public List<string> Expand(string basePath, string pattern)
    {
        var current = new List<string> { basePath };
        foreach (var seg in PathUtil.Segments(pattern))
        {
            var next = new List<string>();
            foreach (var dir in current)
            {
                if (!seg.Contains('*', StringComparison.Ordinal))
                {
                    string p = Path.Combine(dir, seg);
                    if (File.Exists(p) || Directory.Exists(p)) next.Add(p);
                    continue;
                }
                foreach (var e in List(dir))
                {
                    if (!PathUtil.Like(e.Name, seg)) continue;
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0 && IsLink(e)) continue;
                    next.Add(e.Path);
                }
            }
            current = next;
            if (current.Count == 0) break;
        }
        return string.IsNullOrEmpty(pattern) ? [basePath] : current;
    }
}
