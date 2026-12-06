using ArkCleanup.Actions;
using ArkCleanup.Platform;

namespace ArkCleanup.Tests;

/// <summary>
/// SafeDelete runs elevated and as SYSTEM over Windows\Temp, where anyone may create folders. A folder switched for a
/// link in the middle of the walk (what an oplock lets a local user do) must lead nowhere: nothing behind the link is
/// deleted. These run with the portable facts; Windows checks the handle it deletes through instead.
/// </summary>
public sealed class SafeDeleteTests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "ark-safedelete-tests", Guid.NewGuid().ToString("N")[..10]);

    public void Dispose()
    {
        try { Directory.Delete(_base, recursive: true); } catch (IOException) { }
    }

    private string Dir(string rel)
    {
        string path = Path.Combine(_base, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(path);
        return path;
    }

    private string FileAt(string rel)
    {
        string path = Path.Combine(_base, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, rel);
        return path;
    }

    /// <summary>Real facts, plus one switch made at the first deletion whose path matches.</summary>
    private sealed class SwitchingFacts(Func<string, bool> when, Action switchNow) : IFileFacts
    {
        private readonly PortableFileFacts _real = new();
        private bool _switched;

        public long AllocatedSize(string path, long length, FileAttributes attributes) => _real.AllocatedSize(path, length, attributes);
        public LinkKind GetLinkKind(string path, FileAttributes attributes) => _real.GetLinkKind(path, attributes);
        public bool IsCloudPlaceholder(FileAttributes attributes) => _real.IsCloudPlaceholder(attributes);
        public bool IsPinned(FileAttributes attributes) => _real.IsPinned(attributes);
        public string? HardLinkIdentity(string path) => null;
        public string? RealFolder(string path, bool followLink) => _real.RealFolder(path, followLink);

        public bool DeleteInside(string path, string realRoot, bool folder)
        {
            if (!_switched && when(path)) { _switched = true; switchNow(); }
            return _real.DeleteInside(path, realRoot, folder);
        }
    }

    [Fact]
    public void A_folder_switched_for_a_link_before_it_is_walked_is_never_entered()
    {
        TestEnv.RequireLinks();
        string x = Dir("Windows/Temp/x");
        FileAt("Windows/Temp/x/a.tmp");                      // deleted first ("a" before "s")
        string s = Dir("Windows/Temp/x/s");
        FileAt("Windows/Temp/x/s/inner.tmp");
        string keep = FileAt("Windows/System32/config/SAM");
        string outside = Path.GetDirectoryName(keep)!;
        var facts = new SwitchingFacts(_ => true, () =>
        {
            Directory.Move(s, s + "-old");
            Directory.CreateSymbolicLink(s, outside);
        });

        var outcome = new SafeDelete(facts).Whole(x);

        Assert.True(File.Exists(keep), "a file behind the switched folder was deleted");
        Assert.True(outcome.FilesSkipped >= 1);
        Assert.Equal(SafeDelete.ReasonChanged, outcome.Reason);
    }

    [Fact]
    public void A_folder_switched_for_a_link_while_it_is_being_emptied_leads_nowhere()
    {
        TestEnv.RequireLinks();
        string x = Dir("Windows/Temp/x");
        string s = Dir("Windows/Temp/x/s");
        FileAt("Windows/Temp/x/s/one.tmp");
        FileAt("Windows/Temp/x/s/two.tmp");
        string outside = Dir("Windows/System32/config");
        string keep = FileAt("Windows/System32/config/two.tmp");      // the same name as the file still to go
        var facts = new SwitchingFacts(p => p.EndsWith("one.tmp", StringComparison.Ordinal), () =>
        {
            Directory.Move(s, s + "-old");
            Directory.CreateSymbolicLink(s, outside);
        });

        var outcome = new SafeDelete(facts).Whole(x);

        Assert.True(File.Exists(keep), "the delete went through the switched folder");
        Assert.True(outcome.FilesSkipped >= 1);
    }

    [Fact]
    public void A_link_inside_is_removed_as_a_link_and_its_target_is_kept()
    {
        TestEnv.RequireLinks();
        string x = Dir("Temp/x");
        string keep = FileAt("Documents/keep.txt");
        Directory.CreateSymbolicLink(Path.Combine(x, "docs"), Path.GetDirectoryName(keep)!);
        FileAt("Temp/x/old.tmp");

        var outcome = new SafeDelete(new PortableFileFacts()).Whole(x);

        Assert.True(File.Exists(keep));
        Assert.False(Directory.Exists(x));
        Assert.Equal(1, outcome.FilesDeleted);
    }

    [Fact]
    public void Contents_follows_the_folder_it_was_given_but_no_link_below_it()
    {
        TestEnv.RequireLinks();
        string real = Dir("D/npm-cache");
        FileAt("D/npm-cache/a.tgz");
        string keep = FileAt("Documents/keep.txt");
        Directory.CreateSymbolicLink(Path.Combine(real, "docs"), Path.GetDirectoryName(keep)!);
        string named = Path.Combine(Dir("AppData/Local"), "npm-cache");
        Directory.CreateSymbolicLink(named, real);           // a cache moved to another drive with a link

        var outcome = new SafeDelete(new PortableFileFacts()).Contents(named);

        Assert.Equal(1, outcome.FilesDeleted);
        Assert.False(File.Exists(Path.Combine(real, "a.tgz")));
        Assert.True(File.Exists(keep));
        Assert.True(Directory.Exists(real));
    }
}
