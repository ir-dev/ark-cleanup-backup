using ArkCleanup.Audit;
using ArkCleanup.Platform;
using ArkCleanup.Policy;
using ArkCleanup.Scanning;

namespace ArkCleanup.Tests;

/// <summary>A Windows-shaped profile in a temp folder, with helpers to put files of a given age in it.</summary>
public sealed class TestTree : IDisposable
{
    public string Base { get; }
    public KnownFolders F { get; private set; }
    public FixedTime Time { get; } = new(new DateTimeOffset(2026, 11, 12, 10, 0, 0, TimeSpan.Zero));
    public FakeShell Shell { get; } = new();
    public PortableFileFacts Facts { get; } = new();

    public TestTree()
    {
        Base = Path.Combine(Path.GetTempPath(), "ark-cleanup-tests", Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(Base);
        F = KnownFolders.Rooted(Base);
        foreach (var d in new[] { F.LocalAppData, F.RoamingAppData, F.LocalLow, F.Temp, F.Downloads, F.Documents, F.Desktop, F.Pictures, F.Videos, F.Music })
            Directory.CreateDirectory(d);
    }

    public void WithAppRoot(string name, string path) => F = F with { AppRoots = new Dictionary<string, string>(F.AppRoots) { [name] = path } };

    /// <summary>Writes a file of <paramref name="bytes"/> real bytes, last changed <paramref name="ageDays"/> ago.</summary>
    public string File(string path, int bytes = 2048, int ageDays = 0, string? content = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (content is not null) System.IO.File.WriteAllText(path, content);
        else
        {
            var data = new byte[bytes];
            new Random(path.GetHashCode(StringComparison.Ordinal)).NextBytes(data);
            System.IO.File.WriteAllBytes(path, data);
        }
        Age(path, ageDays);
        return path;
    }

    /// <summary>A file that reports <paramref name="bytes"/> without writing them (sparse where the file system allows).</summary>
    public string Big(string path, long bytes, int ageDays = 0)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var fs = new FileStream(path, FileMode.Create)) fs.SetLength(bytes);
        Age(path, ageDays);
        return path;
    }

    public void Age(string path, int ageDays)
    {
        var t = Time.GetUtcNow().AddDays(-ageDays).UtcDateTime;
        System.IO.File.SetCreationTimeUtc(path, t);
        System.IO.File.SetLastWriteTimeUtc(path, t);
    }

    /// <summary>A folder holding <paramref name="files"/> files of <paramref name="each"/> bytes.</summary>
    public string Dir(string path, int files = 3, int each = 400_000, int ageDays = 0)
    {
        Directory.CreateDirectory(path);
        for (int i = 0; i < files; i++) File(Path.Combine(path, $"f{i}.bin"), each, ageDays);
        return path;
    }

    public string L(string rel) => KnownFolders.Join(F.LocalAppData, rel);
    public string R(string rel) => KnownFolders.Join(F.RoamingAppData, rel);
    public string H(string rel) => KnownFolders.Join(F.UserProfile, rel);

    public ScanOptions Options(ArkCleanupPolicy? policy = null) =>
        new ScanOptions { IncludeSystem = false, DuplicateMinBytes = 100_000, LargeFileBytes = 3_000_000, AppDataLargeBytes = 2_000_000, OnlineOnlyMinBytes = 500_000 }
            .WithPolicy(policy ?? ArkCleanupPolicy.None);

    public ScanResult Scan(ScanOptions? options = null, ISystemInspector? system = null) =>
        new Scanner(F, Facts, NoProcesses.Instance, system, Time).Scan(options ?? Options());

    public AuditLog Audit() => new(Path.Combine(Base, "audit"));

    public void Dispose()
    {
        try { Directory.Delete(Base, recursive: true); } catch (Exception) { }
    }
}

public sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

public sealed class FakeShell : IShell
{
    public List<string> Recycled { get; } = [];
    public List<string> Opened { get; } = [];
    public bool Emptied { get; private set; }
    public Func<string, long, RecycleCheck> RecycleRule { get; set; } = (_, _) => RecycleCheck.Yes;

    public RecycleCheck CanRecycle(string path, long bytes) => RecycleRule(path, bytes);

    public void Recycle(string path)
    {
        Recycled.Add(path);
        if (Directory.Exists(path)) Directory.Delete(path, true);
        else System.IO.File.Delete(path);
    }

    public void EmptyRecycleBin() => Emptied = true;
    public void Reveal(string path) => Opened.Add("reveal:" + path);
    public void Open(string uri) => Opened.Add(uri);
    public void RunCommandLine(string commandLine) => Opened.Add("run:" + commandLine);
    public void MakeOnlineOnly(string path) => Opened.Add("online-only:" + path);
    public long FreeBytes(string path) => 1_000_000;
}
