using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace ArkCleanup.Moving;

/// <summary>What the person typed (move-spec/SPEC.md, "Finding" step 4).</summary>
public enum AddressKind
{
    /// <summary>"192.168.1.1" or "router/usb": try file sharing, then FTP.</summary>
    Any,
    Smb,
    Ftp,
}

/// <summary>A typed address: host, host/share, smb://host/share, ftp://host[:port]/path or \\host\share.</summary>
public sealed record DriveAddress(AddressKind Kind, string Host, int Port, string? Share, string Path)
{
    public static DriveAddress? Parse(string? text)
    {
        string s = (text ?? "").Trim();
        if (s.Length == 0 || s.Any(char.IsControl)) return null;
        if (s.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var parts = s[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length == 0 || !ValidHost(parts[0]) ? null
                : new DriveAddress(AddressKind.Smb, parts[0], 445, parts.Length > 1 ? parts[1] : null, string.Join('/', parts.Skip(2)));
        }
        if (s.Contains("://", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate(s, UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0) return null;
            string host = uri.Host.Trim('[', ']');
            if (!ValidHost(host)) return null;
            var segs = Uri.UnescapeDataString(uri.AbsolutePath).Split('/', StringSplitOptions.RemoveEmptyEntries);
            return uri.Scheme switch
            {
                "ftp" => new DriveAddress(AddressKind.Ftp, host, uri.IsDefaultPort || uri.Port <= 0 ? 21 : uri.Port, null, string.Join('/', segs)),
                "smb" => new DriveAddress(AddressKind.Smb, host, 445, segs.Length > 0 ? segs[0] : null, string.Join('/', segs.Skip(1))),
                _ => null,
            };
        }
        var p = s.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (p.Length == 0 || !ValidHost(p[0])) return null;
        return new DriveAddress(AddressKind.Any, p[0], 0, p.Length > 1 ? p[1] : null, string.Join('/', p.Skip(2)));
    }

    private static bool ValidHost(string h) => h.Length is > 0 and < 254 && !h.Any(c => char.IsWhiteSpace(c) || c is '/' or '\\' or '@');

    /// <summary>\\host\share for Windows.</summary>
    public string Unc => @"\\" + Host + (Share is null ? "" : @"\" + Share) + (Path.Length == 0 ? "" : @"\" + Path.Replace('/', '\\'));
}

/// <summary>The home-network guard (move-spec/SPEC.md, "Reaching the drive"): every connection ARK Cleanup opens goes through here first.</summary>
public static class HomeGuard
{
    public static Func<string, CancellationToken, Task<IPAddress[]>> Resolver { get; set; } = (h, ct) => Dns.GetHostAddressesAsync(h, ct);

    /// <summary>
    /// The address to connect to. An address must pass <see cref="MoveCore.IsHomeAddress(string)"/>; a name is resolved
    /// and EVERY address it gives must pass (one public answer refuses the lot). Throws <see cref="NotHomeNetworkException"/>,
    /// or SocketException(HostNotFound) when a name gives nothing. Prefers IPv4.
    /// </summary>
    public static async Task<IPAddress> ResolveAsync(string host, CancellationToken ct)
    {
        string h = (host ?? "").Trim();
        if (h.StartsWith('[') && h.EndsWith(']')) h = h[1..^1];
        if (MoveCore.IsHomeAddress(h)) return IPAddress.Parse(h.Split('%')[0]);
        if (IPAddress.TryParse(h, out _) || h.Length == 0) throw new NotHomeNetworkException(h);
        var all = await Resolver(h, ct).ConfigureAwait(false);
        if (all.Length == 0) throw new SocketException((int)SocketError.HostNotFound);
        if (!all.All(MoveCore.IsHomeAddress)) throw new NotHomeNetworkException(h);
        return all.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? all[0];
    }

    /// <summary>Throws unless <paramref name="address"/> is on the home network.</summary>
    public static void Check(IPAddress address)
    {
        if (!MoveCore.IsHomeAddress(address)) throw new NotHomeNetworkException(address.ToString());
    }

    /// <summary>
    /// Is a typed address at home? True when it is a home address, or a name whose EVERY address is one. False when it
    /// is "beyond home" (SPEC.md, "Servers beyond home"). SocketException when a name gives nothing.
    /// </summary>
    public static async Task<bool> IsAtHomeAsync(string host, CancellationToken ct)
    {
        try { await ResolveAsync(host, ct).ConfigureAwait(false); return true; }
        catch (NotHomeNetworkException) { return false; }
    }

    /// <summary>Is a TCP port open? Two ports on the router are all ARK Cleanup ever tries: it never sweeps the network.</summary>
    public static async Task<bool> PortOpenAsync(IPAddress address, int port, TimeSpan timeout, CancellationToken ct)
    {
        Check(address);
        using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            await socket.ConnectAsync(address, port, limit.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
        catch (SocketException) { return false; }
    }

    /// <summary>The routers of the networks this PC is on: the default gateways that are home addresses.</summary>
    public static IReadOnlyList<IPAddress> Gateways()
    {
        var list = new List<IPAddress>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                foreach (var g in ni.GetIPProperties().GatewayAddresses)
                {
                    var a = g.Address;
                    if (a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any) && MoveCore.IsHomeAddress(a) && !list.Contains(a)) list.Add(a);
                }
            }
        }
        catch (NetworkInformationException) { }
        return list;
    }

    /// <summary>The link speed (Mbit/s) of the adapter that carries the default route, for "the drive is the slow part". No WLAN API (on 24H2 it asks for location).</summary>
    public static double? LinkMbps()
    {
        try
        {
            double best = 0;
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                if (!ni.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any))) continue;
                best = Math.Max(best, ni.Speed / 1e6);
            }
            return best > 0 ? best : null;
        }
        catch (Exception) { return null; }
    }
}

/// <summary>Which SMB a server speaks.</summary>
public enum SmbDialect
{
    NoAnswer,
    /// <summary>SMB1 only: ARK Cleanup will not use it (SPEC.md "SMB1 router").</summary>
    Smb1Only,
    Smb2,
}

/// <summary>
/// Asks a file server which SMB it speaks, the way Windows itself starts: one SMB1 NEGOTIATE that also offers the SMB2
/// dialects. A server that can do SMB2 answers in SMB2; an SMB1-only one answers in SMB1. Nothing else is sent.
/// </summary>
public static class SmbProbe
{
    private static readonly string[] Dialects = ["NT LM 0.12", "SMB 2.002", "SMB 2.???"];

    public static async Task<SmbDialect> DialectAsync(IPAddress address, int port, TimeSpan timeout, CancellationToken ct)
    {
        HomeGuard.Check(address);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(address, port, limit.Token).ConfigureAwait(false);
            await using var stream = new NetworkStream(socket, ownsSocket: false);
            await stream.WriteAsync(NegotiateRequest(), limit.Token).ConfigureAwait(false);
            var head = new byte[8];
            int got = 0;
            while (got < head.Length)
            {
                int n = await stream.ReadAsync(head.AsMemory(got), limit.Token).ConfigureAwait(false);
                if (n == 0) break;
                got += n;
            }
            if (got < 8 || head[0] != 0) return SmbDialect.NoAnswer;
            if (head[5] == 'S' && head[6] == 'M' && head[7] == 'B')
                return head[4] == 0xFE ? SmbDialect.Smb2 : head[4] == 0xFF ? SmbDialect.Smb1Only : SmbDialect.NoAnswer;
            return SmbDialect.NoAnswer;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return SmbDialect.NoAnswer; }
        catch (SocketException) { return SmbDialect.NoAnswer; }
        catch (IOException) { return SmbDialect.NoAnswer; }
    }

    internal static byte[] NegotiateRequest()
    {
        var bytes = new List<byte>();
        foreach (var d in Dialects) { bytes.Add(0x02); bytes.AddRange(Encoding.ASCII.GetBytes(d)); bytes.Add(0); }
        var smb = new byte[32 + 1 + 2 + bytes.Count];
        smb[0] = 0xFF; smb[1] = (byte)'S'; smb[2] = (byte)'M'; smb[3] = (byte)'B';
        smb[4] = 0x72;                                              // SMB_COM_NEGOTIATE
        smb[9] = 0x18;                                              // flags: case-insensitive, canonical paths
        BinaryPrimitives.WriteUInt16LittleEndian(smb.AsSpan(10), 0xC801);   // flags2: unicode, NT status, long names
        BinaryPrimitives.WriteUInt16LittleEndian(smb.AsSpan(24), 0xFFFF);   // TID
        BinaryPrimitives.WriteUInt16LittleEndian(smb.AsSpan(26), 0xFEFF);   // PID
        smb[32] = 0;                                                // word count
        BinaryPrimitives.WriteUInt16LittleEndian(smb.AsSpan(33), (ushort)bytes.Count);
        bytes.CopyTo(smb, 35);
        var packet = new byte[4 + smb.Length];
        packet[0] = 0;                                              // NetBIOS session message
        packet[1] = (byte)(smb.Length >> 16); packet[2] = (byte)(smb.Length >> 8); packet[3] = (byte)smb.Length;
        smb.CopyTo(packet, 4);
        return packet;
    }
}

/// <summary>
/// Reconnects to an FTP drive, through the guard every time (the router may have a new address by then). A drive
/// without "beyond" is refused if its name now resolves off the home network; one with it goes by its name and the
/// trust rules (certificate, pin) every time.
/// </summary>
public sealed class FtpSource(string host, FtpSettings settings) : IMoveTargetSource
{
    public string Host { get; } = host;
    public FtpSettings Settings { get; } = settings;

    public async Task<IMoveTarget> OpenAsync(CancellationToken ct)
    {
        if (Settings.Beyond)
        {
            try { return await FtpTarget.ConnectAsync(Settings, ct).ConfigureAwait(false); }
            catch (ServerTrustException ex) { throw new DriveGoneException(MoveWords.ReasonGone, ex); }   // a changed certificate: never carry on by itself
        }
        IPAddress address;
        try { address = await HomeGuard.ResolveAsync(Host, ct).ConfigureAwait(false); }
        catch (SocketException ex) { throw new DriveGoneException(MoveWords.ReasonGone, ex); }
        return await FtpTarget.ConnectAsync(Settings with { Address = address }, ct).ConfigureAwait(false);
    }
}
