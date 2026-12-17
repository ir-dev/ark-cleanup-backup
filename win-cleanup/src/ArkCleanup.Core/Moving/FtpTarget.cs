using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using FluentFTP;
using FluentFTP.Exceptions;

namespace ArkCleanup.Moving;

/// <summary>
/// How to reach a drive over FTP. At home, <see cref="Address"/> is an IP address that passed the home-network guard.
/// A server the person typed that is not at home has <see cref="Beyond"/> set and is reached by <see cref="HostName"/>.
/// </summary>
public sealed record FtpSettings
{
    public required IPAddress Address { get; init; }
    /// <summary>
    /// Servers beyond home (SPEC.md): the only way a connection may leave the home network. The certificate is then
    /// checked against <see cref="HostName"/> and the system's trusted roots, and <see cref="MoveCore.ServerTrust"/> decides.
    /// </summary>
    public bool Beyond { get; init; }
    /// <summary>Beyond home: the name (or address) the person typed.</summary>
    public string? HostName { get; init; }
    /// <summary>Beyond home: the SHA-256 of the certificate the person accepted, when its certificate cannot be checked.</summary>
    public string? Pin { get; init; }
    /// <summary>Beyond home: the person accepted a server that does not encrypt.</summary>
    public bool PlainOk { get; init; }
    public int Port { get; init; } = 21;
    /// <summary>The folder on the server that ARK Cleanup/ goes into ("/" or "/usb1").</summary>
    public string BasePath { get; init; } = "/";
    /// <summary>Null for "Try as guest" (anonymous).</summary>
    public string? User { get; init; }
    public string? Password { get; init; }
    /// <summary>Organisation policy RequireFtps: refuse a server that does not accept AUTH TLS.</summary>
    public bool RequireTls { get; init; }
    public int TimeoutMs { get; init; } = 15000;
}

/// <summary>
/// The router's drive over FTP (move-spec/SPEC.md, "FTP"): passive mode only, so no firewall ever prompts, binary type;
/// AUTH TLS whenever the server accepts it, else plain FTP. The data connection always goes to the control
/// connection's address: EPSV first, then PASV with the server's address ignored (FluentFTP's PASVEX).
/// Resumes with SIZE + REST + STOR, renames with RNFR/RNTO, and sets dates with MFMT or MDTM.
/// </summary>
public sealed class FtpTarget : IMoveTarget, IFtpFolders
{
    private readonly ArkFtpClient _client;
    private string _base;
    private bool _usePasvEx;

    private FtpTarget(ArkFtpClient client, string basePath)
    {
        _client = client;
        _base = basePath;
    }

    public string? FileSystem => null;
    public bool CanRewriteInPlace => false;
    public bool IsPlain => !_client.IsEncrypted;
    public string Home { get; private set; } = "/";

    /// <summary>
    /// Connects and signs in. Throws <see cref="NotHomeNetworkException"/> before any packet for an address off the home
    /// network, unless the settings are marked <see cref="FtpSettings.Beyond"/>. Beyond home it throws
    /// <see cref="ServerTrustException"/> (ask_cert, ask_plain, changed) before any user name or password is sent.
    /// </summary>
    public static async Task<FtpTarget> ConnectAsync(FtpSettings s, CancellationToken ct)
    {
        if (!s.Beyond && !MoveCore.IsHomeAddress(s.Address)) throw new NotHomeNetworkException(s.Address.ToString());
        if (s.Beyond && string.IsNullOrWhiteSpace(s.HostName)) throw new NotHomeNetworkException(s.Address.ToString());
        var client = new ArkFtpClient(s.Beyond ? s.HostName! : s.Address.ToString(), s.Port);
        client.Credentials = new NetworkCredential(string.IsNullOrEmpty(s.User) ? "anonymous" : s.User, s.User is null ? "ark-cleanup@" : s.Password ?? "");
        // Names travel as UTF-8, as the Mac (ftplib) and Android (controlEncoding) send them. FluentFTP would otherwise
        // fall back to ASCII on a server whose FEAT does not list UTF8 (vsftpd, many routers): a folder "Älbum" would be
        // listed as "??lbum" and could not be opened, and a file "Café.jpg" would be written as "Caf?.jpg".
        client.Encoding = System.Text.Encoding.UTF8;
        var c = client.Config;
        string? trust = null, fingerprint = null;
        if (s.Beyond)
        {
            // Beyond home the sign-in never travels unprotected unless the person agreed to that: without plainOk the
            // server must accept AUTH TLS, or nothing is sent. The certificate is checked against the name and the
            // system's trusted roots; one that cannot be checked needs the pin the person accepted.
            c.EncryptionMode = s.RequireTls || !s.PlainOk ? FtpEncryptionMode.Explicit : FtpEncryptionMode.Auto;
            c.ValidateAnyCertificate = false;
            client.ValidateCertificate += (_, e) =>
            {
                fingerprint = e.Certificate is null ? null : Convert.ToHexStringLower(SHA256.HashData(e.Certificate.GetRawCertData()));
                trust = MoveCore.ServerTrust(false, true, e.PolicyErrors == SslPolicyErrors.None, fingerprint, s.Pin, s.PlainOk);
                e.Accept = trust == "ok";
            };
        }
        else
        {
            c.EncryptionMode = s.RequireTls ? FtpEncryptionMode.Explicit : FtpEncryptionMode.Auto;
            // A router's certificate is self-signed and names no host anyone could check: TLS here keeps the password
            // and the files from being read off the Wi-Fi, which is what it is for at home.
            c.ValidateAnyCertificate = true;
        }
        c.DataConnectionEncryption = true;
        c.DataConnectionType = FtpDataConnectionType.EPSV;
        c.ConnectTimeout = s.TimeoutMs;
        c.ReadTimeout = s.TimeoutMs;
        c.DataConnectionConnectTimeout = s.TimeoutMs;
        c.DataConnectionReadTimeout = s.TimeoutMs;
        c.RetryAttempts = 1;
        c.Noop = false;
        c.SocketKeepAlive = true;
        try
        {
            await client.Connect(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await client.DisposeAsync().ConfigureAwait(false);
            if (s.Beyond && trust is "ask_cert" or "changed") throw new ServerTrustException(trust, fingerprint, ex);
            if (s.Beyond && !s.PlainOk && !s.RequireTls && ex is FtpSecurityNotAvailableException) throw new ServerTrustException("ask_plain", null, ex);
            throw Map(ex, connected: false);
        }
        if (s.Beyond && !client.IsEncrypted && (trust is not null || !s.PlainOk))
        {
            // Never plain by accident: an encrypted connection that was refused, or one nobody agreed to do without.
            await client.DisposeAsync().ConfigureAwait(false);
            throw new ServerTrustException(trust is "changed" ? "changed" : trust is "ask_cert" ? "ask_cert" : "ask_plain", fingerprint);
        }
        var t = new FtpTarget(client, NormaliseBase(s.BasePath)) { _usePasvEx = !client.HasFeature(FtpCapability.EPSV) };
        if (t._usePasvEx) c.DataConnectionType = FtpDataConnectionType.PASVEX;
        // Where the server put the person after sign-in (PWD): Choose a folder opens there when no folder was typed.
        try { t.Home = MoveCore.FtpFolder(await client.GetWorkingDirectory(ct).ConfigureAwait(false)) ?? "/"; }
        catch (Exception ex) when (ex is not OperationCanceledException) { t.Home = "/"; }
        return t;
    }

    private static string NormaliseBase(string p)
    {
        string b = "/" + string.Join('/', (p ?? "").Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries));
        return b == "/" ? "" : b;
    }

    public string Full(string path) => _base + "/" + path.TrimStart('/');

    public Task EnsureFolderAsync(string path, CancellationToken ct) => Do(() => _client.CreateDirectory(Full(path), true, ct));

    public Task<long> SizeAsync(string path, CancellationToken ct) => Do(() => _client.GetFileSize(Full(path), -1, ct));

    public Task<TargetWriter> OpenWriteAsync(string path, long offset, CancellationToken ct) =>
        WithDataFallback<TargetWriter>(async () => new Writer(this, await _client.OpenStoreAsync(Full(path), offset, ct).ConfigureAwait(false), offset));

    public Task<Stream> OpenReadAsync(string path, long offset, CancellationToken ct) =>
        WithDataFallback<Stream>(async () =>
        {
            var s = await _client.OpenRead(Full(path), FtpDataType.Binary, offset, false, ct).ConfigureAwait(false);
            return new Reader(this, s);
        });

    public Task<bool> RenameAsync(string from, string to, CancellationToken ct) => Do(async () =>
    {
        if (await _client.GetFileSize(Full(to), -1, ct).ConfigureAwait(false) >= 0) return false;
        await _client.Rename(Full(from), Full(to), ct).ConfigureAwait(false);
        return true;
    });

    public Task DeleteAsync(string path, CancellationToken ct) => Do(async () =>
    {
        try { await _client.DeleteFile(Full(path), ct).ConfigureAwait(false); }
        catch (FtpCommandException ex) when (ex.CompletionCode is "550" or "450") { /* not there */ }
        return true;
    });

    /// <summary>MFMT when the server lists it, else MDTM with a time when it lists MDTM; false when neither works.</summary>
    public async Task<bool> SetModifiedAsync(string path, DateTime utc, CancellationToken ct)
    {
        string stamp = utc.ToUniversalTime().ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
        try
        {
            if (_client.HasFeature(FtpCapability.MFMT)) return (await _client.Execute($"MFMT {stamp} {Full(path)}", ct).ConfigureAwait(false)).Success;
            if (_client.HasFeature(FtpCapability.MDTM)) return (await _client.Execute($"MDTM {stamp} {Full(path)}", ct).ConfigureAwait(false)).Success;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { }
        return false;
    }

    public Task<long> FreeBytesAsync(CancellationToken ct) => Task.FromResult(-1L);

    public Task<IReadOnlyList<string>> ListFoldersAsync(string path, CancellationToken ct) =>
        WithDataFallback<IReadOnlyList<string>>(async () =>
        {
            try
            {
                var items = await _client.GetListing(Full(path), ct).ConfigureAwait(false);
                return items.Where(i => i.Type == FtpObjectType.Directory && i.Name is not ("." or "..")).Select(i => i.Name).Order(StringComparer.Ordinal).ToList();
            }
            catch (FtpCommandException ex) when (ex.CompletionCode is "550" or "450") { return []; }
        });

    // -- choosing the folder (SPEC.md "The person chooses the folder"). Paths are absolute on the server, not below the base.

    public async Task<bool> IsFolderAsync(string path, CancellationToken ct)
    {
        try
        {
            await _client.SetWorkingDirectory(path, ct).ConfigureAwait(false);
            return true;
        }
        catch (FtpCommandException ex) when (ex.CompletionCode is { Length: > 0 } code && code[0] == '5') { return false; }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw Map(ex, _client.IsConnected); }
    }

    public async Task<IReadOnlyList<string>> FolderNamesAsync(string path, CancellationToken ct)
    {
        if (!await IsFolderAsync(path, ct).ConfigureAwait(false)) throw new FtpFolderException(FtpFolderProblem.Gone);
        // The folder just entered, with no path after the command: many servers read LIST's argument as ls options and
        // patterns, so a folder named "-x" or "a [b]" would list something else. MLSD when the server has it, else LIST.
        async Task<FtpListItem[]> List(FtpListOption how)
        {
            try { return await _client.GetListing("", how | FtpListOption.NoPath, ct).ConfigureAwait(false); }
            catch (FtpCommandException ex) when (ex.CompletionCode is "550" or "450") { return []; }   // some servers say "no files" for an empty folder
        }
        FtpListItem[] items;
        try { items = await WithDataFallback(() => List(FtpListOption.Auto)).ConfigureAwait(false); }
        catch (IOException ex) when (ex is not DriveGoneException && _client.HasFeature(FtpCapability.MLST))
        {
            items = await WithDataFallback(() => List(FtpListOption.ForceList)).ConfigureAwait(false);    // MLSD (FEAT says MLST) refused: LIST, as the Mac does
        }
        return items.Where(i => i.Type == FtpObjectType.Directory && i.Name is not ("." or "..")).Select(i => i.Name).ToList();
    }

    public async Task<bool> MakeFolderAsync(string path, CancellationToken ct)
    {
        FtpReply reply;
        try { reply = await _client.Execute("MKD " + path, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw Map(ex, _client.IsConnected); }
        if (reply.Success) return true;
        if (reply.Code is "421") throw new DriveGoneException();
        if (reply.Code is { Length: > 0 } code && code[0] == '5') return false;
        throw new IOException(reply.Code + " " + reply.Message);
    }

    public void Rebase(string path) => _base = NormaliseBase(path);

    public async Task<bool> IsReachableAsync(CancellationToken ct)
    {
        try { return _client.IsConnected && (await _client.Execute("NOOP", ct).ConfigureAwait(false)).Success; }
        catch (Exception ex) when (ex is not OperationCanceledException) { return false; }
    }

    public ValueTask DisposeAsync() => _client.DisposeAsync();

    private async Task<T> Do<T>(Func<Task<T>> work)
    {
        try { return await work().ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException and not DriveFullException and not DriveGoneException) { throw Map(ex, _client.IsConnected); }
    }

    private async Task Do(Func<Task> work) => await Do(async () => { await work().ConfigureAwait(false); return true; }).ConfigureAwait(false);

    /// <summary>A server that refuses EPSV gets PASV with its address ignored, once.</summary>
    private async Task<T> WithDataFallback<T>(Func<Task<T>> open)
    {
        try { return await open().ConfigureAwait(false); }
        catch (FtpCommandException ex) when (!_usePasvEx && ex.CompletionCode is "500" or "501" or "502" or "504" && ex.Message.Contains("EPSV", StringComparison.OrdinalIgnoreCase))
        {
            _usePasvEx = true;
            _client.Config.DataConnectionType = FtpDataConnectionType.PASVEX;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw Map(ex, _client.IsConnected); }
        try { return await open().ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw Map(ex, _client.IsConnected); }
    }

    /// <summary>
    /// 452/552 mean the drive is full; a lost connection means the drive is gone; 530 (also when the client signs in
    /// again by itself after a lost connection) means it asks to be signed in again; the rest is the drive refusing.
    /// </summary>
    internal static Exception Map(Exception ex, bool connected)
    {
        if (ex is DriveFullException or DriveGoneException or NotHomeNetworkException or ServerTrustException or DriveSignInException) return ex;
        if (ex is FtpCommandException fc)
        {
            if (fc.CompletionCode is "452" or "552") return new DriveFullException(MoveWords.ReasonFull, ex);
            if (fc.CompletionCode is "530") return new DriveSignInException(MoveWords.WrongPassword, ex);
            if (fc.CompletionCode is "421") return new DriveGoneException(MoveWords.ReasonGone, ex);
            return new IOException(fc.Message, ex);
        }
        if (ex is FtpAuthenticationException) return new DriveSignInException(MoveWords.WrongPassword, ex);
        if (ex is SocketException or TimeoutException or FtpMissingSocketException || (ex is IOException && !connected))
            return new DriveGoneException(MoveWords.ReasonGone, ex);
        if (ex is FtpSecurityNotAvailableException || ex is System.Security.Authentication.AuthenticationException)
            return new InvalidOperationException(MoveWords.PolicyNeedsFtps, ex);
        return ex is IOException ? ex : new IOException(ex.Message, ex);
    }

    private sealed class Writer(FtpTarget t, Stream data, long start) : TargetWriter
    {
        private long _pos = start;
        private bool _done;

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken ct)
        {
            try { await data.WriteAsync(bytes, ct).ConfigureAwait(false); _pos += bytes.Length; }
            catch (Exception ex) when (ex is not OperationCanceledException) { throw await FailAsync(ex).ConfigureAwait(false); }
        }

        public override async ValueTask CommitAsync(CancellationToken ct)
        {
            try { await data.FlushAsync(ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException) { throw await FailAsync(ex).ConfigureAwait(false); }
        }

        public override async ValueTask CompleteAsync(long length, CancellationToken ct)
        {
            _done = true;
            FtpReply reply;
            try
            {
                await data.DisposeAsync().ConfigureAwait(false);
                reply = await t._client.GetReply(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { throw Map(ex, t._client.IsConnected); }
            if (!reply.Success) throw Classify(reply);
        }

        public override async ValueTask DisposeAsync()
        {
            if (_done) return;
            _done = true;
            try
            {
                await data.DisposeAsync().ConfigureAwait(false);
                using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await t._client.GetReply(quick.Token).ConfigureAwait(false);
            }
            catch (Exception) { /* abandoning: what the drive has is kept and asked for with SIZE next time */ }
        }

        /// <summary>The server closed the data connection: its reply on the control connection says why.</summary>
        private async Task<Exception> FailAsync(Exception ex)
        {
            _done = true;
            try
            {
                await data.DisposeAsync().ConfigureAwait(false);
                using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var reply = await t._client.GetReply(quick.Token).ConfigureAwait(false);
                if (!reply.Success && reply.Code is { Length: > 0 }) return Classify(reply);
            }
            catch (Exception) { }
            return Map(ex, t._client.IsConnected);
        }

        /// <summary>vsftpd and most router servers answer 451 "Failure writing" for a full disk; at 4 GiB it is FAT32's limit.</summary>
        private Exception Classify(FtpReply reply)
        {
            if (reply.Code is "452" or "552" or "451")
                return _pos >= MoveCore.FatLimit - MoveCore.Chunk ? new FileTooBigForDriveException() : new DriveFullException(MoveWords.ReasonFull);
            if (reply.Code is "421" or "426") return new DriveGoneException();
            return new IOException(reply.Code + " " + reply.Message);
        }
    }

    private sealed class Reader(FtpTarget t, Stream inner) : Stream
    {
        private bool _closed;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => Wrap(() => inner.Read(buffer, offset, count));
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            try { return await inner.ReadAsync(buffer, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException) { throw Map(ex, t._client.IsConnected); }
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private int Wrap(Func<int> f)
        {
            try { return f(); }
            catch (Exception ex) { throw Map(ex, t._client.IsConnected); }
        }

        public override async ValueTask DisposeAsync()
        {
            if (!_closed)
            {
                _closed = true;
                try
                {
                    await inner.DisposeAsync().ConfigureAwait(false);
                    using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    await t._client.GetReply(quick.Token).ConfigureAwait(false);
                }
                catch (Exception) { /* a read stopped early gets 426; nothing to do */ }
            }
            await base.DisposeAsync().ConfigureAwait(false);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_closed) { _closed = true; inner.Dispose(); }
            base.Dispose(disposing);
        }
    }
}

/// <summary>
/// The few FTP commands that choosing a folder needs (SPEC.md "The person chooses the folder"): <see cref="FtpTarget"/>,
/// or the screen tests' pretend server. Paths are absolute on the server, "/"-separated, as <see cref="MoveCore.FtpFolder"/>
/// gives them. Only <see cref="MakeFolderAsync"/> writes anything. The rules on top are in <see cref="FtpFolderChoice"/>.
/// </summary>
public interface IFtpFolders
{
    /// <summary>The folder the server put the person in when they signed in (PWD), tidied; "/" when it did not say.</summary>
    string Home { get; }
    /// <summary>CWD: true when the server enters it, false when it refuses (5xx).</summary>
    Task<bool> IsFolderAsync(string path, CancellationToken ct);
    /// <summary>The names of the folders in <paramref name="path"/>, as the server lists them (MLSD, else LIST). <see cref="FtpFolderProblem.Gone"/> when it is not a folder.</summary>
    Task<IReadOnlyList<string>> FolderNamesAsync(string path, CancellationToken ct);
    /// <summary>MKD: true when the server made it, false when it refuses (5xx: there already, or no new folder allowed).</summary>
    Task<bool> MakeFolderAsync(string path, CancellationToken ct);
    /// <summary>The folder ARK Cleanup/ goes into from now on.</summary>
    void Rebase(string path);
}

/// <summary>One folder on the screen: where it is, the folders a person may open there, and whether ARK Cleanup already has a folder there.</summary>
public sealed record FtpFolderList(string Path, IReadOnlyList<string> Folders, bool Here);

public enum FtpFolderProblem
{
    /// <summary>"That folder is not on {drive} any more."</summary>
    Gone,
    /// <summary>"This folder does not take new files. Open a folder inside it, or choose another."</summary>
    Refused,
    /// <summary>"Use a name without / or \ that does not start with a dot."</summary>
    BadName,
}

/// <summary>Why a folder on an FTP server could not be opened, made or used. The screen says it in SPEC.md's words and the person stays where they are.</summary>
public sealed class FtpFolderException : IOException
{
    public FtpFolderException() : this(FtpFolderProblem.Refused) { }
    public FtpFolderException(string message) : base(message) { }
    public FtpFolderException(string message, Exception inner) : base(message, inner) { }
    public FtpFolderException(FtpFolderProblem problem) : base(Words(problem, "the drive")) => Problem = problem;
    public FtpFolderProblem Problem { get; } = FtpFolderProblem.Refused;

    public static string Words(FtpFolderProblem problem, string drive) => problem switch
    {
        FtpFolderProblem.Gone => MoveWords.FolderGone(drive),
        FtpFolderProblem.BadName => MoveWords.FolderBadName,
        _ => MoveWords.FolderRefused,
    };
}

/// <summary>
/// Choose a folder on an FTP server (SPEC.md "Reaching the drive" › "The person chooses the folder"), the rules of
/// mac-cleanup/ark_cleanup/dest.py (FtpDest.folders, use_ftp_folder, make_ftp_folder) and web/__init__.py
/// (drives_connect). Nothing is written while the person looks around: only New folder makes one, and Use this folder
/// makes ARK Cleanup's folder in the folder chosen. ARK Cleanup never picks a folder by itself.
/// </summary>
public static class FtpFolderChoice
{
    /// <summary>Where the screen opens: the folder in the typed address when it is there, else where the server put the person (PWD), else "/".</summary>
    public static async Task<string> StartAsync(IFtpFolders server, string? typed, CancellationToken ct)
    {
        string start = MoveCore.FtpFolder(typed) ?? "/";
        return start != "/" && await server.IsFolderAsync(start, ct).ConfigureAwait(false) ? start : server.Home;
    }

    /// <summary>
    /// The folders a person may open in <paramref name="path"/>, sorted by name ignoring case, without hidden ones (a
    /// name starting with a dot) and without ARK Cleanup itself, which <see cref="FtpFolderList.Here"/> says instead.
    /// </summary>
    public static async Task<FtpFolderList> ListAsync(IFtpFolders server, string path, CancellationToken ct)
    {
        string p = MoveCore.FtpFolder(path) ?? "/";
        var names = await server.FolderNamesAsync(p, ct).ConfigureAwait(false);
        bool here = names.Any(n => string.Equals(n, MoveCore.Root, StringComparison.OrdinalIgnoreCase));
        // Lower case, then as listed: the Mac's order (casefold, then the name), so "_old" comes before "Album" as it does there.
        var shown = names.Where(n => MoveCore.FtpFolder(p, n) is not null).Distinct(StringComparer.Ordinal)
            .OrderBy(n => n.ToLowerInvariant(), StringComparer.Ordinal).ThenBy(n => n, StringComparer.Ordinal).ToList();
        return new FtpFolderList(p, shown, here);
    }

    /// <summary>New folder: <paramref name="name"/> must pass <see cref="MoveCore.FolderNameOk"/>. Made in <paramref name="cwd"/> (or there already); its path is returned, for the screen to open.</summary>
    public static async Task<string> MakeAsync(IFtpFolders server, string cwd, string? name, CancellationToken ct)
    {
        string? path = MoveCore.FolderNameOk(name) ? MoveCore.FtpFolder(cwd, name) : null;
        if (path is null) throw new FtpFolderException(FtpFolderProblem.BadName);
        if (!await server.MakeFolderAsync(path, ct).ConfigureAwait(false) && !await server.IsFolderAsync(path, ct).ConfigureAwait(false))
            throw new FtpFolderException(FtpFolderProblem.Refused);
        return path;
    }

    /// <summary>
    /// Use this folder, tested before it is kept: ARK Cleanup's folder is made in it (MKD), or found there already (CWD).
    /// Refused when the folder takes no new folder: a router's FTP top often lists the drive's partitions and refuses
    /// files there. Nothing else is written.
    /// </summary>
    public static async Task<string> UseAsync(IFtpFolders server, string path, CancellationToken ct)
    {
        string p = MoveCore.FtpFolder(path) ?? "/";
        string probe = (p == "/" ? "" : p) + "/" + MoveCore.Root;
        if (await server.MakeFolderAsync(probe, ct).ConfigureAwait(false) || await server.IsFolderAsync(probe, ct).ConfigureAwait(false)) return p;
        throw new FtpFolderException(FtpFolderProblem.Refused);
    }
}

/// <summary>
/// A server beyond home that may not be used as it is (SPEC.md, "Servers beyond home"): <see cref="Code"/> is ask_cert
/// (its certificate could not be checked; <see cref="Fingerprint"/> is what "Use it anyway" would pin), ask_plain (it
/// does not encrypt) or changed (its certificate is not the pinned one: stop, never offer to continue).
/// </summary>
public sealed class ServerTrustException : Exception
{
    public ServerTrustException() : this("ask_cert", (string?)null) { }
    public ServerTrustException(string message) : this(message, (string?)null) { }
    public ServerTrustException(string message, Exception inner) : this(message, (string?)null, inner) { }
    public ServerTrustException(string code, string? fingerprint, Exception? inner = null) : base(code, inner)
    {
        Code = code;
        Fingerprint = fingerprint;
    }
    public string Code { get; }
    public string? Fingerprint { get; }
}

/// <summary>The drive's file system cannot hold a file this big (FAT32 over FTP, where the format is not known in advance).</summary>
public sealed class FileTooBigForDriveException : IOException
{
    public FileTooBigForDriveException() : base(MoveWords.ReasonFat) { }
    public FileTooBigForDriveException(string message) : base(message) { }
    public FileTooBigForDriveException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>FluentFTP's client with one addition: STOR at an offset (REST + STOR) as a stream, which it keeps protected.</summary>
internal sealed class ArkFtpClient(string host, int port) : AsyncFtpClient(host, port)
{
    public async Task<Stream> OpenStoreAsync(string path, long offset, CancellationToken ct)
    {
        var type = await Execute("TYPE I", ct).ConfigureAwait(false);
        if (!type.Success) throw new FtpCommandException(type);
        return await OpenDataStreamAsync("STOR " + path, offset, ct).ConfigureAwait(false);
    }
}
