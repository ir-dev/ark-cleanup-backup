using System.Net;
using System.Net.Sockets;
using ArkCleanup.Policy;

namespace ArkCleanup.Moving;

/// <summary>A drive the person can pick.</summary>
public sealed record DriveChoice
{
    public required string Label { get; init; }
    public DriveKind Kind { get; init; }
    /// <summary>Folder drives: E:\, Z:\ or \\host\share.</summary>
    public string? Path { get; init; }
    /// <summary>Network drives: the host as found or typed.</summary>
    public string? Host { get; init; }
    public int Port { get; init; }
    /// <summary>An SMB share Windows connects before use.</summary>
    public string? Share { get; init; }
    public string? FtpPath { get; init; }
    public bool PluggedIn { get; init; }
    public long Free { get; init; } = -1;
    /// <summary>A remembered drive's id.</summary>
    public string? RecordId { get; init; }
    /// <summary>An FTP server the person typed that is not on the home network (SPEC.md, "Servers beyond home").</summary>
    public bool Beyond { get; init; }
    /// <summary>Beyond home: the certificate (SHA-256) the person accepted with "Use it anyway".</summary>
    public string? Pin { get; init; }
    /// <summary>Beyond home: the person accepted that the server does not encrypt.</summary>
    public bool PlainOk { get; init; }

    public bool IsShare => Kind == DriveKind.Folder && Share is not null;
}

public enum DriveProblem
{
    None,
    /// <summary>The drive wants a user name and password.</summary>
    NeedsSignIn,
    WrongPassword,
    Smb1,
    /// <summary>Windows 11 24H2: guest access to shares is blocked.</summary>
    GuestBlocked,
    /// <summary>Windows 11 24H2: SMB signing is required and the router cannot sign.</summary>
    Signing,
    NotHome,
    NotFound,
    /// <summary>Organisation policy: moving, or this drive, is not allowed.</summary>
    NotAllowed,
    NoFtp,
    NeedsFtps,
    /// <summary>Beyond home: the certificate could not be checked. "Use it anyway" pins <see cref="ConnectResult.Fingerprint"/>.</summary>
    AskCert,
    /// <summary>Beyond home: the server does not encrypt. "Use it anyway" keeps plainOk.</summary>
    AskPlain,
    /// <summary>Beyond home: the certificate is not the pinned one. Stop; never offer to continue.</summary>
    CertChanged,
    /// <summary>Organisation policy: servers beyond the home network are off.</summary>
    BeyondNotAllowed,
    /// <summary>Organisation policy: cloud folders are off.</summary>
    CloudNotAllowed,
}

public sealed record DriveSignIn(string? User, string? Password, bool Remember, bool Guest);

public sealed record FindResult(IReadOnlyList<DriveChoice> Drives, DriveProblem Problem = DriveProblem.None, string? Address = null);

/// <summary>A connected drive: the open target, and how to open it again after it is lost.</summary>
public sealed record DriveConnection(IMoveTargetSource Source, IMoveTarget Target, DriveChoice Choice)
{
    public string? User { get; init; }
    public bool Remember { get; init; }
    public bool Plain => Target.IsPlain;
    /// <summary>
    /// SPEC.md "The person chooses the folder": an FTP server that is not yet remembered opens Choose a folder here
    /// before the check (<see cref="DriveService.UseFtpFolderAsync"/>). Null for every other drive, a remembered FTP
    /// drive included: its folder is part of it.
    /// </summary>
    public string? ChooseFolderFrom { get; init; }
}

public sealed record ConnectResult(DriveConnection? Connection, DriveProblem Problem = DriveProblem.None, string? Address = null)
{
    /// <summary>With <see cref="DriveProblem.AskCert"/>: the SHA-256 of the certificate the server showed.</summary>
    public string? Fingerprint { get; init; }
}

/// <summary>
/// Finding and connecting drives (move-spec/SPEC.md, "Reaching the drive"). The portable parts are here: the router at
/// the gateway address (TCP 445, then 21, 1.5 s each; never a sweep), the SMB dialect check, typed addresses, FTP, the
/// home-network guard and organisation policy. Windows adds plugged-in and mapped drives, share listing, connecting a
/// share with the system's credential prompt, Credential Manager, keep-awake and the battery.
/// </summary>
public abstract class DriveService(ArkCleanupPolicy policy, ICredentialStore credentials)
{
    private static readonly TimeSpan PortWait = TimeSpan.FromSeconds(1.5);

    public ArkCleanupPolicy Policy { get; } = policy;
    public ICredentialStore Credentials { get; } = credentials;
    public virtual string DeviceName => Environment.MachineName;
    public virtual IPowerStatus Power => NoPower.Instance;
    public virtual IKeepAwake KeepAwake => NoKeepAwake.Instance;
    public virtual IVolumeInfo Volumes => PortableVolumeInfo.Instance;
    /// <summary>The cloud folders on this PC and what only the platform can do with them.</summary>
    public virtual ICloudFiles Cloud => NoCloudFiles.Instance;
    /// <summary>Battery saver, a metered connection and being online, for Back up by itself.</summary>
    public virtual IBackupConditions Conditions => NoBackupConditions.Instance;
    /// <summary>False when Windows' "Animation effects" are off: the guide then shows its steps without the video.</summary>
    public virtual bool MotionEnabled => true;
    /// <summary>The window the system's credential prompt belongs to.</summary>
    public nint OwnerWindow { get; set; }

    public virtual double? LinkMbps() => HomeGuard.LinkMbps();

    /// <summary>Free and total bytes on the PC's own drive, for "Your PC is almost full".</summary>
    public virtual (long Free, long Total) DeviceSpace(string path)
    {
        var (free, total, _) = Volumes.Query(path);
        return (free, total);
    }

    /// <summary>How originals go: for good (SPEC.md decision 2), or to the Recycle Bin when policy forbids permanent deletion.</summary>
    public virtual ILocalRemover Remover(bool recycle) => new FileRemover();

    /// <summary>USB drives and disks plugged into the PC.</summary>
    public abstract IReadOnlyList<DriveChoice> PluggedIn();

    /// <summary>Network drives Windows has already connected (mapped drive letters): the person's own choice, used as they are.</summary>
    protected virtual IReadOnlyList<DriveChoice> SystemNetworkDrives() => [];

    /// <summary>The disk shares a file server offers.</summary>
    protected virtual Task<IReadOnlyList<string>> ListSharesAsync(string host, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([]);

    /// <summary>Connects \\host\share; returns the folder to use, or what stopped it.</summary>
    protected virtual Task<(string? Path, DriveProblem Problem)> ConnectShareAsync(string host, string share, DriveSignIn? signIn, CancellationToken ct) =>
        Task.FromResult<(string?, DriveProblem)>((null, DriveProblem.NotFound));

    public IReadOnlyList<DriveChoice> PluggedInAllowed() => PluggedIn().Where(Allowed).ToList();

    /// <summary>The cloud folders found on this PC (never typed), when policy allows them.</summary>
    public IReadOnlyList<DriveChoice> CloudFolders()
    {
        if (!Policy.AllowsCloud()) return [];
        var list = new List<DriveChoice>();
        foreach (var f in Cloud.Find())
        {
            if (!Directory.Exists(f.Path) || list.Any(l => string.Equals(l.Path, f.Path, StringComparison.OrdinalIgnoreCase))) continue;
            list.Add(new DriveChoice { Label = f.Label, Kind = DriveKind.Cloud, Path = f.Path });
        }
        return list;
    }

    /// <summary>No network is needed to reach this drive: it is plugged in, or a cloud folder on this PC (its sync app does the uploading).</summary>
    public static bool IsLocal(DriveRecord r) => r.PluggedIn || r.Kind == DriveKind.Cloud;

    /// <summary>Find my drive: the drives Windows has, then the router at each gateway address.</summary>
    public virtual async Task<FindResult> FindAsync(CancellationToken ct)
    {
        var list = new List<DriveChoice>();
        foreach (var d in SystemNetworkDrives().Where(Allowed))
            if (await OnHomeNetworkAsync(d.Host, ct).ConfigureAwait(false)) list.Add(d);
        string? smb1 = null;
        foreach (var gw in HomeGuard.Gateways())
        {
            var (found, old) = await LookAtAsync(gw.ToString(), gw, AddressKind.Any, 21, null, null, ct).ConfigureAwait(false);
            list.AddRange(found.Where(f => !list.Any(l => l.Label == f.Label)));
            if (old) smb1 ??= gw.ToString();
        }
        return list.Count > 0 ? new FindResult(list) : new FindResult([], smb1 is null ? DriveProblem.None : DriveProblem.Smb1, smb1);
    }

    /// <summary>A typed address, checked by the guard before anything is sent.</summary>
    public virtual async Task<FindResult> FindAtAsync(string typed, CancellationToken ct)
    {
        var a = DriveAddress.Parse(typed);
        if (a is null) return new FindResult([], DriveProblem.NotFound, typed.Trim());
        if (!Policy.AllowsDestination(a.Host, false)) return new FindResult([], DriveProblem.NotAllowed, a.Host);
        if (a.Kind == AddressKind.Ftp && !Policy.AllowFtp) return new FindResult([], DriveProblem.NoFtp, a.Host);
        IPAddress ip;
        try { ip = await HomeGuard.ResolveAsync(a.Host, ct).ConfigureAwait(false); }
        catch (NotHomeNetworkException) { return Beyond(a); }
        catch (SocketException) { return new FindResult([], DriveProblem.NotFound, a.Host); }
        var (found, smb1) = await LookAtAsync(a.Host, ip, a.Kind, a.Kind == AddressKind.Ftp ? a.Port : 21, a.Share, a.Path, ct).ConfigureAwait(false);
        if (found.Count > 0) return new FindResult(found);
        return new FindResult([], smb1 ? DriveProblem.Smb1 : DriveProblem.NotFound, a.Host);
    }

    /// <summary>
    /// A typed address that is not on the home network (SPEC.md, "Servers beyond home"): FTP only, and nothing is sent
    /// here. The connection is opened when the person picks it, and <see cref="MoveCore.ServerTrust"/> decides what
    /// they must be told first. File sharing (SMB) never leaves the home network.
    /// </summary>
    protected FindResult Beyond(DriveAddress a)
    {
        if (a.Kind == AddressKind.Smb) return new FindResult([], DriveProblem.NotHome, a.Host);
        if (!Policy.AllowServersBeyondHome) return new FindResult([], DriveProblem.BeyondNotAllowed, a.Host);
        if (!Policy.AllowFtp) return new FindResult([], DriveProblem.NoFtp, a.Host);
        int port = a.Kind == AddressKind.Ftp ? a.Port : 21;
        // "host/folder" typed without ftp:// names a share at home; beyond home it can only be a folder on the server.
        string path = a.Kind == AddressKind.Ftp ? a.Path : string.Join('/', new[] { a.Share, a.Path }.Where(p => !string.IsNullOrEmpty(p)));
        return new FindResult([new DriveChoice
        {
            Label = port == 21 ? $"FTP on {a.Host}" : $"FTP on {a.Host}:{port}", Kind = DriveKind.Ftp, Host = a.Host, Port = port,
            FtpPath = string.IsNullOrEmpty(path) ? "/" : "/" + path, Beyond = true,
        }]);
    }

    private async Task<(List<DriveChoice> Found, bool Smb1)> LookAtAsync(string host, IPAddress ip, AddressKind kind, int ftpPort, string? share, string? path, CancellationToken ct)
    {
        var found = new List<DriveChoice>();
        bool smb1 = false;
        if (kind is AddressKind.Any or AddressKind.Smb && await HomeGuard.PortOpenAsync(ip, 445, PortWait, ct).ConfigureAwait(false))
        {
            var dialect = await SmbProbe.DialectAsync(ip, 445, TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            if (dialect == SmbDialect.Smb1Only) smb1 = true;
            else
            {
                var shares = share is not null ? [share] : await ListSharesAsync(host, ct).ConfigureAwait(false);
                foreach (var s in shares)
                    found.Add(new DriveChoice { Label = $"{s} on {host}", Kind = DriveKind.Folder, Host = host, Share = s, Path = $@"\\{host}\{s}" });
            }
        }
        if (kind is AddressKind.Any or AddressKind.Ftp && Policy.AllowFtp && await HomeGuard.PortOpenAsync(ip, ftpPort, PortWait, ct).ConfigureAwait(false))
            found.Add(new DriveChoice
            {
                Label = ftpPort == 21 ? $"FTP on {host}" : $"FTP on {host}:{ftpPort}", Kind = DriveKind.Ftp, Host = host, Port = ftpPort,
                FtpPath = string.IsNullOrEmpty(path) ? "/" : "/" + path,
            });
        return (found.Where(Allowed).ToList(), smb1);
    }

    /// <summary>
    /// Connects to a picked drive. FTP: a remembered password, else guest; a refusal asks for a user name and password.
    /// A share: Windows connects it (and asks for the password itself).
    /// </summary>
    public virtual async Task<ConnectResult> ConnectAsync(DriveChoice c, DriveSignIn? signIn, CancellationToken ct)
    {
        if (c.Kind == DriveKind.Cloud && Policy.AllowMoveToDrive && !Policy.AllowsCloud()) return new ConnectResult(null, DriveProblem.CloudNotAllowed, c.Label);
        if (!Policy.AllowMoveToDrive || !Allowed(c)) return new ConnectResult(null, DriveProblem.NotAllowed, c.Host ?? c.Path);
        if (c.Kind == DriveKind.Cloud)
        {
            if (c.Path is null || !Directory.Exists(c.Path)) return new ConnectResult(null, DriveProblem.NotFound, c.Label);
            // A remembered cloud drive names the folder ARK Cleanup/ is in; a newly picked one names the cloud folder.
            string root = c.RecordId is null ? CloudTarget.RootFor(c.Path) : c.Path;
            // Found, never typed: the folder must still be one a sync app keeps, or nothing would upload it.
            if (CloudTarget.FolderOf(root, Cloud.Find()) is null) return new ConnectResult(null, DriveProblem.NotFound, c.Label);
            var cloud = new CloudTarget(root, Cloud, Volumes);
            return new ConnectResult(new DriveConnection(cloud, cloud, c with { Path = root }));
        }
        if (c.Kind == DriveKind.Folder && !c.IsShare)
        {
            if (c.Path is null || !Directory.Exists(c.Path)) return new ConnectResult(null, DriveProblem.NotFound, c.Path);
            // A drive letter Windows mapped is used as it is, but only when it, too, is on the home network (SPEC decision 1).
            if (!c.PluggedIn && !await OnHomeNetworkAsync(c.Host, ct).ConfigureAwait(false)) return new ConnectResult(null, DriveProblem.NotHome, c.Host ?? c.Path);
            var folder = new FolderTarget(c.Path, Volumes);
            return new ConnectResult(new DriveConnection(folder, folder, c));
        }
        string host = c.Host ?? "";
        if (c.Beyond) return await ConnectBeyondAsync(c, signIn, ct).ConfigureAwait(false);
        IPAddress ip;
        try { ip = await HomeGuard.ResolveAsync(host, ct).ConfigureAwait(false); }
        catch (NotHomeNetworkException) { return new ConnectResult(null, DriveProblem.NotHome, host); }   // a drive without "beyond" never leaves home
        catch (SocketException) { return new ConnectResult(null, DriveProblem.NotFound, host); }

        if (c.IsShare)
        {
            var (path, problem) = await ConnectShareAsync(host, c.Share!, signIn, ct).ConfigureAwait(false);
            if (path is null) return new ConnectResult(null, problem == DriveProblem.None ? DriveProblem.NotFound : problem, host);
            var share = new FolderTarget(path, Volumes);
            return new ConnectResult(new DriveConnection(share, share, c with { Path = path }));
        }

        if (!Policy.AllowFtp) return new ConnectResult(null, DriveProblem.NoFtp, host);
        string key = CredentialKey(host, c.Port);
        string? user = null, password = null;
        if (signIn is { Guest: false, User.Length: > 0 }) { user = signIn.User; password = signIn.Password ?? ""; }
        else if (signIn is null && Credentials.Read(key) is { } saved) { user = saved.User; password = saved.Password; }
        var settings = new FtpSettings { Address = ip, Port = c.Port, BasePath = c.FtpPath ?? "/", User = user, Password = password, RequireTls = Policy.RequireFtps };
        IMoveTarget target;
        try { target = await OpenFtpAsync(settings, ct).ConfigureAwait(false); }
        catch (UnauthorizedAccessException) { return new ConnectResult(null, user is null ? DriveProblem.NeedsSignIn : DriveProblem.WrongPassword, host); }
        catch (InvalidOperationException) { return new ConnectResult(null, DriveProblem.NeedsFtps, host); }
        catch (NotHomeNetworkException) { return new ConnectResult(null, DriveProblem.NotHome, host); }
        catch (IOException) { return new ConnectResult(null, DriveProblem.NotFound, host); }
        return await SignedInAsync(c, host, key, settings, target, signIn, user, password, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// After an FTP sign-in, at home or beyond: the policy's FTPS rule, the password kept or forgotten as asked, and for
    /// a server not yet remembered where Choose a folder opens (SPEC.md "The person chooses the folder").
    /// </summary>
    private async Task<ConnectResult> SignedInAsync(DriveChoice c, string host, string key, FtpSettings settings, IMoveTarget target, DriveSignIn? signIn,
        string? user, string? password, CancellationToken ct)
    {
        if (Policy.RequireFtps && target.IsPlain)
        {
            await target.DisposeAsync().ConfigureAwait(false);
            return new ConnectResult(null, DriveProblem.NeedsFtps, host);
        }
        string? start = null;
        if (c.RecordId is null && target is IFtpFolders folders)
        {
            try { start = await FtpFolderChoice.StartAsync(folders, c.FtpPath, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await target.DisposeAsync().ConfigureAwait(false);
                return new ConnectResult(null, DriveProblem.NotFound, host);
            }
        }
        bool remember = signIn is { Remember: true, Guest: false } && user is not null;
        if (remember) Credentials.Save(key, user!, password ?? "");
        else if (signIn is not null && !signIn.Remember) Credentials.Delete(key);
        return new ConnectResult(new DriveConnection(new FtpSource(host, settings), target, c)
        {
            User = user, Remember = remember || (signIn is null && user is not null), ChooseFolderFrom = start,
        });
    }

    /// <summary>
    /// Use this folder (SPEC.md "The person chooses the folder"): tested first, by making ARK Cleanup's folder in it or
    /// finding it there (<see cref="FtpFolderChoice.UseAsync"/>); then it is the connection's base, so the check, the
    /// remembered drive and every later connection use it. Throws <see cref="FtpFolderException"/> (Refused) and the
    /// person stays on the screen.
    /// </summary>
    public static async Task<DriveConnection> UseFtpFolderAsync(DriveConnection c, string path, CancellationToken ct)
    {
        if (c.Target is not IFtpFolders folders || c.Source is not FtpSource source)
            throw new InvalidOperationException("only an FTP drive has folders to choose from");
        string used = await FtpFolderChoice.UseAsync(folders, path, ct).ConfigureAwait(false);
        folders.Rebase(used);
        return c with
        {
            Source = new FtpSource(source.Host, source.Settings with { BasePath = used }), Choice = c.Choice with { FtpPath = used }, ChooseFolderFrom = null,
        };
    }

    /// <summary>
    /// A server beyond home: FTP only, by the name the person typed. AUTH TLS first, the certificate checked against the
    /// name and the system's roots; what cannot be checked is asked about (AskCert, AskPlain) and a changed certificate
    /// stops (CertChanged). Passwords are stored and sent exactly as at home, and only to that server.
    /// </summary>
    private async Task<ConnectResult> ConnectBeyondAsync(DriveChoice c, DriveSignIn? signIn, CancellationToken ct)
    {
        string host = c.Host ?? "";
        if (c.Kind != DriveKind.Ftp || host.Length == 0) return new ConnectResult(null, DriveProblem.NotHome, host);
        if (!Policy.AllowServersBeyondHome) return new ConnectResult(null, DriveProblem.BeyondNotAllowed, host);
        if (!Policy.AllowFtp) return new ConnectResult(null, DriveProblem.NoFtp, host);
        string key = CredentialKey(host, c.Port);
        string? user = null, password = null;
        if (signIn is { Guest: false, User.Length: > 0 }) { user = signIn.User; password = signIn.Password ?? ""; }
        else if (signIn is null && Credentials.Read(key) is { } saved) { user = saved.User; password = saved.Password; }
        var settings = new FtpSettings
        {
            Address = IPAddress.None, Beyond = true, HostName = host, Pin = c.Pin, PlainOk = c.PlainOk, Port = c.Port, BasePath = c.FtpPath ?? "/",
            User = user, Password = password, RequireTls = Policy.RequireFtps,
        };
        IMoveTarget target;
        try { target = await OpenFtpAsync(settings, ct).ConfigureAwait(false); }
        catch (ServerTrustException ex)
        {
            if (ex.Code == "ask_plain" && Policy.RequireFtps) return new ConnectResult(null, DriveProblem.NeedsFtps, host);
            var problem = ex.Code switch { "ask_cert" => DriveProblem.AskCert, "ask_plain" => DriveProblem.AskPlain, _ => DriveProblem.CertChanged };
            return new ConnectResult(null, problem, host) { Fingerprint = ex.Fingerprint };
        }
        catch (UnauthorizedAccessException) { return new ConnectResult(null, user is null ? DriveProblem.NeedsSignIn : DriveProblem.WrongPassword, host); }
        catch (InvalidOperationException) { return new ConnectResult(null, DriveProblem.NeedsFtps, host); }
        catch (IOException) { return new ConnectResult(null, DriveProblem.NotFound, host); }
        return await SignedInAsync(c, host, key, settings, target, signIn, user, password, ct).ConfigureAwait(false);
    }

    /// <summary>Opens the FTP connection, at home or beyond (tests of the screens answer here instead of a server).</summary>
    protected virtual async Task<IMoveTarget> OpenFtpAsync(FtpSettings settings, CancellationToken ct) =>
        await FtpTarget.ConnectAsync(settings, ct).ConfigureAwait(false);

    /// <summary>Does <paramref name="host"/> (a mapped drive's server) resolve only to home addresses?</summary>
    protected static async Task<bool> OnHomeNetworkAsync(string? host, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(host)) return false;
        try { await HomeGuard.ResolveAsync(host, ct).ConfigureAwait(false); return true; }
        catch (NotHomeNetworkException) { return false; }
        catch (SocketException) { return false; }
    }

    /// <summary>A remembered drive, again (Bring back, or a move that carries on after the app restarted).</summary>
    public Task<ConnectResult> ReconnectAsync(DriveRecord r, DriveSignIn? signIn, CancellationToken ct) => ConnectAsync(ChoiceOf(r), signIn, ct);

    /// <summary>
    /// Opens the drive a record names and makes sure it is that drive (its marker's id). A plugged-in drive may come
    /// back under another letter, so every plugged-in drive is tried. NotFound when none of them is it.
    /// </summary>
    public async Task<ConnectResult> OpenKnownAsync(DriveRecord r, CancellationToken ct)
    {
        var first = await ReconnectAsync(r, null, ct).ConfigureAwait(false);
        if (first.Connection is { } c)
        {
            if (await IsAsync(c, r.Id, ct).ConfigureAwait(false)) return first;
            await c.Target.DisposeAsync().ConfigureAwait(false);
        }
        if (r.PluggedIn)
        {
            foreach (var d in PluggedInAllowed())
            {
                if (string.Equals(d.Path, r.Path, StringComparison.OrdinalIgnoreCase)) continue;
                var other = await ConnectAsync(d, null, ct).ConfigureAwait(false);
                if (other.Connection is not { } oc) continue;
                if (await IsAsync(oc, r.Id, ct).ConfigureAwait(false)) return other;
                await oc.Target.DisposeAsync().ConfigureAwait(false);
            }
        }
        if (r.Kind == DriveKind.Cloud && r.Path is not null && CloudTarget.FolderOf(r.Path, Cloud.Find()) is { } folder)
        {
            // The ARK Cleanup folder may be in the cloud folder itself or in its Apps folder (a phone made that one).
            foreach (string root in new[] { folder.Path, System.IO.Path.Combine(folder.Path, "Apps") })
            {
                if (string.Equals(System.IO.Path.TrimEndingDirectorySeparator(root), System.IO.Path.TrimEndingDirectorySeparator(r.Path), StringComparison.OrdinalIgnoreCase)) continue;
                if (!Directory.Exists(root)) continue;
                var other = await ConnectAsync(ChoiceOf(r) with { Path = root }, null, ct).ConfigureAwait(false);
                if (other.Connection is not { } oc) continue;
                if (await IsAsync(oc, r.Id, ct).ConfigureAwait(false)) return other;
                await oc.Target.DisposeAsync().ConfigureAwait(false);
            }
        }
        return first.Connection is null && first.Problem != DriveProblem.None ? first : new ConnectResult(null, DriveProblem.NotFound, r.Host ?? r.Path);
    }

    private static async Task<bool> IsAsync(DriveConnection c, string id, CancellationToken ct)
    {
        try { return (await DriveFiles.ReadMarkerAsync(c.Target, ct).ConfigureAwait(false))?.Id == id; }
        catch (IOException) { return false; }
    }

    public static DriveChoice ChoiceOf(DriveRecord r)
    {
        if (r.Kind == DriveKind.Ftp)
            return new DriveChoice
            {
                Label = r.Label, Kind = DriveKind.Ftp, Host = r.Host, Port = r.Port == 0 ? 21 : r.Port, FtpPath = r.FtpPath, RecordId = r.Id,
                Beyond = r.Beyond, Pin = r.Pin, PlainOk = r.PlainOk,
            };
        if (r.Kind == DriveKind.Cloud) return new DriveChoice { Label = r.Label, Kind = DriveKind.Cloud, Path = r.Path, RecordId = r.Id };
        var unc = r.Path is not null && r.Path.StartsWith(@"\\", StringComparison.Ordinal) ? DriveAddress.Parse(r.Path) : null;
        return new DriveChoice
        {
            Label = r.Label, Kind = DriveKind.Folder, Path = r.Path, Host = unc?.Host ?? r.Host, Share = unc?.Share, PluggedIn = r.PluggedIn, RecordId = r.Id,
        };
    }

    /// <summary>The drive record kept after the check (no password in it).</summary>
    public static DriveRecord RecordOf(DriveConnection conn, DriveMarker marker, SpeedProfile? speed, string? fs) => new()
    {
        Id = marker.Id, Label = conn.Choice.Label, Kind = conn.Choice.Kind, Path = conn.Choice.Kind is DriveKind.Folder or DriveKind.Cloud ? conn.Choice.Path : null,
        Host = conn.Choice.Host, Port = conn.Choice.Port, FtpPath = conn.Choice.FtpPath, User = conn.User, Remember = conn.Remember,
        Plain = conn.Plain, PluggedIn = conn.Choice.PluggedIn, FileSystem = fs, Speed = speed,
        Beyond = conn.Choice.Beyond, Pin = conn.Choice.Beyond ? conn.Choice.Pin : null, PlainOk = conn.Choice.Beyond && conn.Choice.PlainOk,
    };

    /// <summary>
    /// Do two drive records name the same place (SPEC.md "The backup's id at another place")? The same kind and: for
    /// FTP, the same host (letter case aside), port and folder (a trailing "/" aside); for a drive plugged into this PC,
    /// any drive plugged in, since Windows may give it another letter and <see cref="OpenKnownAsync"/> already finds a
    /// plugged-in drive by its marker wherever it is; for a shared folder, a mapped drive or a cloud folder, the same
    /// path (letter case and a trailing separator aside).
    /// </summary>
    public static bool SamePlace(DriveRecord a, DriveRecord b)
    {
        if (a.Kind != b.Kind) return false;
        if (a.Kind == DriveKind.Ftp)
            return string.Equals(a.Host ?? "", b.Host ?? "", StringComparison.OrdinalIgnoreCase)
                && (a.Port == 0 ? 21 : a.Port) == (b.Port == 0 ? 21 : b.Port)
                && string.Equals(FtpFolder(a.FtpPath), FtpFolder(b.FtpPath), StringComparison.Ordinal);
        if (a.Kind == DriveKind.Folder && a.PluggedIn && b.PluggedIn) return true;
        return string.Equals(Trimmed(a.Path), Trimmed(b.Path), StringComparison.OrdinalIgnoreCase);

        static string FtpFolder(string? p) => string.IsNullOrEmpty(p) ? "/" : p.TrimEnd('/') is { Length: > 0 } t ? t : "/";
        static string Trimmed(string? p) => string.IsNullOrEmpty(p) ? "" : System.IO.Path.TrimEndingDirectorySeparator(p);
    }

    /// <summary>
    /// A drive chosen for a move or for Bring everything back that carries the backup drive's id at another place than
    /// the remembered drive (a copy of its ARK Cleanup folder, or the same drive at another address): the remembered
    /// drive, so the sheet can refuse it with <see cref="MoveWords.HoldsBackupTitle"/> before anything is written there
    /// (SPEC.md "The backup's id at another place"). Null when the drive may be used: no backup, no marker, another id,
    /// or the backup's drive at its own place. Only reads the marker.
    /// </summary>
    public static async Task<DriveRecord?> HoldsBackupAsync(DriveConnection c, MoveStore store, CancellationToken ct)
    {
        string backupId = store.Backup().DriveId;
        if (backupId.Length == 0) return null;
        var marker = await DriveFiles.ReadMarkerAsync(c.Target, ct).ConfigureAwait(false);
        if (marker is null || !string.Equals(marker.Id, backupId, StringComparison.Ordinal)) return null;
        var known = store.Drive(backupId);
        return known is not null && !SamePlace(known, RecordOf(c, marker, null, null)) ? known : null;
    }

    /// <summary>Forget this drive: its record and its password.</summary>
    public void Forget(DriveRecord r, MoveStore store)
    {
        if (r.Kind == DriveKind.Ftp && r.Host is not null) Credentials.Delete(CredentialKey(r.Host, r.Port == 0 ? 21 : r.Port));
        store.ForgetDrive(r.Id);
    }

    public static string CredentialKey(string host, int port) => $"ARK Cleanup drive: ftp://{host}:{port}";

    private bool Allowed(DriveChoice c)
    {
        if (c.Kind == DriveKind.Cloud) return Policy.AllowsCloud();
        if (c.PluggedIn) return Policy.AllowsDestination(null, true);
        string? host = c.Host;
        if (host is null && c.Path is not null && c.Path.StartsWith(@"\\", StringComparison.Ordinal)) host = DriveAddress.Parse(c.Path)?.Host;
        return Policy.AllowsDestination(host ?? "", false);
    }
}
