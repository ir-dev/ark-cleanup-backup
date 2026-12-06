using System.Net.Sockets;
using ArkCleanup.Moving;
using ArkCleanup.Policy;

namespace ArkCleanup.Sample;

/// <summary>
/// The sample PC's drives: a pretend USB stick (E:) and a pretend router drive, both folders inside the sample. "Find my
/// drive" never touches the network here; typed addresses still go through the home-network guard.
/// </summary>
public sealed class SampleDriveService : DriveService
{
    private const long GB = 1L << 30;
    private readonly string _usb;
    private readonly string _router;
    private readonly SampleVolumes _volumes;

    public SampleDriveService(string baseDir, ArkCleanupPolicy policy) : base(policy, new MemoryCredentialStore())
    {
        _usb = Path.Combine(baseDir, "drives", "E");
        _router = Path.Combine(baseDir, "drives", "router-usb");
        Directory.CreateDirectory(_usb);
        Directory.CreateDirectory(_router);
        _volumes = new SampleVolumes(_usb, _router);
    }

    public override string DeviceName => "SAMPLE-PC";
    public override IVolumeInfo Volumes => _volumes;
    public override double? LinkMbps() => 866;
    public override (long Free, long Total) DeviceSpace(string path) => (96 * GB, 476 * GB);
    public string RouterFolder => _router;
    public string UsbFolder => _usb;

    public override IReadOnlyList<DriveChoice> PluggedIn() =>
        [new DriveChoice { Label = "SAMPLE USB (E:)", Kind = DriveKind.Folder, Path = _usb, PluggedIn = true, Free = _volumes.Query(_usb).Free }];

    public override async Task<FindResult> FindAsync(CancellationToken ct)
    {
        await Task.Delay(400, ct).ConfigureAwait(false);
        return new FindResult(Router().Where(c => Policy.AllowsDestination(c.Host, false)).ToList());
    }

    public override async Task<FindResult> FindAtAsync(string typed, CancellationToken ct)
    {
        var a = DriveAddress.Parse(typed);
        if (a is null) return new FindResult([], DriveProblem.NotFound, typed.Trim());
        try { await HomeGuard.ResolveAsync(a.Host, ct).ConfigureAwait(false); }
        catch (NotHomeNetworkException) { return Beyond(a); }      // a typed server beyond home: offered, connected only when picked
        catch (SocketException) { return new FindResult([], DriveProblem.NotFound, a.Host); }
        return await FindAsync(ct).ConfigureAwait(false);
    }

    private List<DriveChoice> Router() =>
        [new DriveChoice { Label = "USB_Storage on 192.168.1.1", Kind = DriveKind.Folder, Path = _router, Host = "192.168.1.1", Free = _volumes.Query(_router).Free }];

    private sealed class SampleVolumes(string usb, string router) : IVolumeInfo
    {
        public (long Free, long Total, string? FileSystem) Query(string path) =>
            path.StartsWith(usb, StringComparison.Ordinal) ? (57 * GB, 64 * GB, "exFAT")
            : path.StartsWith(router, StringComparison.Ordinal) ? (812 * GB, 931 * GB, "NTFS")
            : PortableVolumeInfo.Instance.Query(path);
    }
}
