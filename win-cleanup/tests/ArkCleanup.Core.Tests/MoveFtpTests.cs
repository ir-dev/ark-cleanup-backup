using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using ArkCleanup.Moving;

namespace ArkCleanup.Tests;

/// <summary>
/// FTP and SMB against the test drive (move-spec/test-drive: vsftpd on 127.0.0.1:2121, Samba on 1445 and an SMB1-only
/// Samba on 1446). Each test works in its own drive/win-&lt;random&gt; folder. Skipped when the test drive is not running.
/// Interruptions are made in-process (the connection is really closed mid-transfer), not with toxiproxy.
/// </summary>
public sealed class MoveFtpTests : IDisposable
{
    private const int MiB = 1024 * 1024;
    private static readonly IPAddress Loopback = IPAddress.Loopback;
    private readonly string _folder = "/drive/win-" + Guid.NewGuid().ToString("N")[..8];
    private readonly string _base = Path.Combine(Path.GetTempPath(), "ark-ftp-tests", Guid.NewGuid().ToString("N")[..10]);
    private readonly string _profile;
    private readonly MoveStore _store;

    public MoveFtpTests()
    {
        _profile = Path.Combine(_base, "Users", "ada");
        Directory.CreateDirectory(_profile);
        _store = new MoveStore(Path.Combine(_base, "data"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_base, recursive: true); } catch (IOException) { }
        if (Up(2121)) { try { Cleanup().GetAwaiter().GetResult(); } catch (Exception) { } }
    }

    private async Task Cleanup()
    {
        await using var c = new FluentFTP.AsyncFtpClient("127.0.0.1", "ark", "ark-test-1", 2121);
        c.Config.EncryptionMode = FluentFTP.FtpEncryptionMode.Auto;
        c.Config.ValidateAnyCertificate = true;
        c.Config.DataConnectionType = FluentFTP.FtpDataConnectionType.EPSV;
        c.Encoding = Encoding.UTF8;                                  // the folder tests make "Älbum"
        await c.Connect();
        foreach (var dir in new[] { _folder, _folder.Replace("/drive/", "/small/", StringComparison.Ordinal) })
            if (await c.DirectoryExists(dir)) await DeleteTree(c, dir);
    }

    /// <summary>Deletes a folder with everything in it, dot files included (vsftpd lists them only with LIST -a).</summary>
    internal static async Task DeleteTree(FluentFTP.AsyncFtpClient c, string dir)
    {
        foreach (var item in await c.GetListing(dir, FluentFTP.FtpListOption.AllFiles))
        {
            if (item.Name is "." or "..") continue;
            if (item.Type == FluentFTP.FtpObjectType.Directory) await DeleteTree(c, item.FullName);
            else await c.DeleteFile(item.FullName);
        }
        await c.Execute("RMD " + dir);
    }

    private static bool Up(int port)
    {
        try
        {
            using var s = new TcpClient();
            return s.ConnectAsync(Loopback, port).Wait(TimeSpan.FromSeconds(1)) && s.Connected;
        }
        catch (Exception) { return false; }
    }

    private static void NeedRig(int port = 2121)
    {
        if (!Up(port)) Assert.Skip($"The test drive is not running on 127.0.0.1:{port} (move-spec/test-drive/rig.sh up).");
    }

    private FtpSettings Settings(string? folder = null, string user = "ark", string password = "ark-test-1") =>
        new() { Address = Loopback, Port = 2121, BasePath = folder ?? _folder, User = user, Password = password };

    private string Local(string rel, int bytes, int seed)
    {
        string path = Path.Combine(_profile, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var data = new byte[bytes];
        new Random(seed).NextBytes(data);
        File.WriteAllBytes(path, data);
        File.SetLastWriteTimeUtc(path, new DateTime(2025, 6, 7, 8, 9, 10, DateTimeKind.Utc));
        return path;
    }

    private static string Sha(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    private async Task<DriveRecord> Drive(IMoveTarget t) =>
        new() { Id = (await DriveFiles.EnsureMarkerAsync(t, TimeProvider.System, default)).Id, Label = "Router FTP", Kind = DriveKind.Ftp, Host = "127.0.0.1", Port = 2121 };

    private MoveJob Plan(DriveRecord d, params string[] files) =>
        MoveEngine.Plan(d, "WIN-TEST", files.Select(f => (f, (string?)null)), p => DriveFiles.Relative(p, _profile), TimeProvider.System);

    [Fact]
    public async Task Connects_with_TLS_and_passive_mode()
    {
        NeedRig();
        await using var t = await FtpTarget.ConnectAsync(Settings(), TestContext.Current.CancellationToken);
        Assert.False(t.IsPlain);                                 // the test drive accepts AUTH TLS
        Assert.Null(t.FileSystem);
        Assert.Equal(-1, await t.FreeBytesAsync(TestContext.Current.CancellationToken));
        await t.EnsureFolderAsync("ARK Cleanup/x y", TestContext.Current.CancellationToken);
        Assert.Equal(-1, await t.SizeAsync("ARK Cleanup/x y/missing.bin", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_wrong_password_is_refused_as_such()
    {
        NeedRig();
        await Assert.ThrowsAsync<DriveSignInException>(() => FtpTarget.ConnectAsync(Settings(password: "not-it"), TestContext.Current.CancellationToken));     // an UnauthorizedAccessException that asks for a sign-in
    }

    [Fact]
    public async Task REST_and_STOR_inside_a_file_overwrite_without_cutting_it_short()
    {
        NeedRig();
        await using var t = await FtpTarget.ConnectAsync(Settings(), TestContext.Current.CancellationToken);
        await t.EnsureFolderAsync("ARK Cleanup", TestContext.Current.CancellationToken);
        await DriveFiles.WriteAllAsync(t, "ARK Cleanup/r.bin", Encoding.ASCII.GetBytes("0123456789"), TestContext.Current.CancellationToken);
        var w = await t.OpenWriteAsync("ARK Cleanup/r.bin", 4, TestContext.Current.CancellationToken);
        await using (w)
        {
            await w.WriteAsync(Encoding.ASCII.GetBytes("AB"), TestContext.Current.CancellationToken);
            await w.CommitAsync(TestContext.Current.CancellationToken);
            await w.CompleteAsync(10, TestContext.Current.CancellationToken);
        }
        Assert.Equal("0123AB6789", Encoding.ASCII.GetString(await DriveFiles.ReadAllAsync(t, "ARK Cleanup/r.bin", 100, TestContext.Current.CancellationToken)));
        Assert.True(await t.RenameAsync("ARK Cleanup/r.bin", "ARK Cleanup/s.bin", TestContext.Current.CancellationToken));
        await DriveFiles.WriteAllAsync(t, "ARK Cleanup/r.bin", [1], TestContext.Current.CancellationToken);
        Assert.False(await t.RenameAsync("ARK Cleanup/r.bin", "ARK Cleanup/s.bin", TestContext.Current.CancellationToken));   // never replaces
        Assert.True(await t.SetModifiedAsync("ARK Cleanup/s.bin", new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_move_over_FTP_and_bring_back()
    {
        NeedRig();
        var source = new FtpSource("127.0.0.1", Settings());
        await using var t = await source.OpenAsync(TestContext.Current.CancellationToken);
        var d = await Drive(t);
        var speed = await DriveFiles.ProbeAsync(t, TimeProvider.System, TestContext.Current.CancellationToken, maxBytes: 4L * MiB, maxSeconds: 3);
        Assert.True(speed.WriteBps > 0 && speed.ReadBps > 0);
        string big = Local("Videos/holiday.mp4", 9 * MiB + 77, 1);
        string small = Local("Documents/a b.txt", 1000, 2);
        var sums = new[] { big, small }.ToDictionary(p => p, Sha);
        var job = Plan(d, big, small);
        var summary = await new MoveEngine(new MoveOptions { Source = source, Store = _store, Probe = speed })
            .RunAsync(job, new MoveControl(), null, TestContext.Current.CancellationToken);

        Assert.Equal(2, summary.Moved);
        Assert.False(File.Exists(big));
        Assert.False(File.Exists(small));
        Assert.Equal(sums[big], await DriveFiles.HashAsync(t, "ARK Cleanup/WIN-TEST/Videos/holiday.mp4", TestContext.Current.CancellationToken));
        Assert.Equal(sums[small], await DriveFiles.HashAsync(t, "ARK Cleanup/WIN-TEST/Documents/a b.txt", TestContext.Current.CancellationToken));
        Assert.Equal(-1, await t.SizeAsync("ARK Cleanup/WIN-TEST/Videos/.holiday.mp4.ark-part", TestContext.Current.CancellationToken));
        var index = await DriveFiles.ReadIndexAsync(t, "WIN-TEST", TestContext.Current.CancellationToken);
        Assert.Equal(2, index.Files.Count);

        var record = _store.Moved().Single(m => m.Name == "holiday.mp4");
        string back = await BringBack.RunAsync(t, record, _store, null, TestContext.Current.CancellationToken);
        Assert.Equal(sums[big], Sha(back));
    }

    [Fact]
    public async Task A_move_cut_halfway_is_resumed_with_SIZE_REST_STOR()
    {
        NeedRig();
        var source = new CuttingSource(new FtpSource("127.0.0.1", Settings()), cutAt: 2L * MoveCore.Chunk + 300_000);
        await using var t = await source.Inner.OpenAsync(TestContext.Current.CancellationToken);
        var d = await Drive(t);
        string file = Local("Videos/cut.mp4", 13 * MiB + 5, 3);
        string sum = Sha(file);
        var summary = await new MoveEngine(new MoveOptions { Source = source, Store = _store, Delay = (_, _) => Task.CompletedTask })
            .RunAsync(Plan(d, file), new MoveControl(), null, TestContext.Current.CancellationToken);

        Assert.True(source.Cut);
        Assert.Equal(1, summary.Moved);
        Assert.Equal(sum, await DriveFiles.HashAsync(t, "ARK Cleanup/WIN-TEST/Videos/cut.mp4", TestContext.Current.CancellationToken));
        Assert.True(source.Written < 2L * (13 * MiB + 5), "resumed, not started again");
        Assert.Equal(-1, await t.SizeAsync("ARK Cleanup/WIN-TEST/Videos/cut (2).mp4", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_full_FTP_drive_stops_cleanly()
    {
        NeedRig();
        string folder = _folder.Replace("/drive/", "/small/", StringComparison.Ordinal);
        var source = new FtpSource("127.0.0.1", Settings(folder));
        await using var t = await source.OpenAsync(TestContext.Current.CancellationToken);
        var d = await Drive(t);
        string file = Local("Videos/too-big.mp4", 72 * MiB, 4);
        var job = Plan(d, file);
        var summary = await new MoveEngine(new MoveOptions { Source = source, Store = _store, Delay = (_, _) => Task.CompletedTask })
            .RunAsync(job, new MoveControl(), null, TestContext.Current.CancellationToken);

        Assert.True(summary.DriveFull, job.Files[0].Reason);
        Assert.Equal(MoveWords.ReasonFull, job.Files[0].Reason);
        Assert.True(File.Exists(file));
        Assert.Equal(-1, await t.SizeAsync("ARK Cleanup/WIN-TEST/Videos/.too-big.mp4.ark-part", TestContext.Current.CancellationToken));
    }

    // ------------------------------------------------------------------------------------------ choosing the folder
    // SPEC.md "The person chooses the folder" and "What every port tests". The test drive's vsftpd has no MLSD, so the
    // LIST way is the one exercised here.

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A plain client for setting up, sending names as UTF-8 as the Mac's ftplib does.</summary>
    private static async Task<FluentFTP.AsyncFtpClient> RawAsync()
    {
        var c = new FluentFTP.AsyncFtpClient("127.0.0.1", "ark", "ark-test-1", 2121);
        c.Config.EncryptionMode = FluentFTP.FtpEncryptionMode.Auto;
        c.Config.ValidateAnyCertificate = true;
        c.Config.DataConnectionType = FluentFTP.FtpDataConnectionType.EPSV;
        c.Encoding = Encoding.UTF8;
        await c.Connect(Ct);
        return c;
    }

    /// <summary>_folder with Photos, b-second, .hidden, ARK Cleanup, "two  spaces", Älbum and a file.</summary>
    private async Task MakeFoldersAsync()
    {
        await using var c = await RawAsync();
        foreach (string d in new[] { "", "/Photos", "/b-second", "/.hidden", "/ARK Cleanup", "/two  spaces", "/Älbum" })
            Assert.True((await c.Execute("MKD " + _folder + d, Ct)).Success, d);
        await c.UploadBytes(Encoding.ASCII.GetBytes("not a folder"), _folder + "/a-file.txt", token: Ct);
    }

    private static TestDrives Drives(string dir) => new(ArkCleanup.Policy.ArkCleanupPolicy.None, dir, new TestTarget(dir));

    private static DriveChoice Rig(string? folder) =>
        new() { Label = "FTP on 127.0.0.1:2121", Kind = DriveKind.Ftp, Host = "127.0.0.1", Port = 2121, FtpPath = folder ?? "/" };

    /// <summary>Remembered, so the drive service can open the remembered drive again afterwards.</summary>
    private static readonly DriveSignIn Ark = new("ark", "ark-test-1", true, false);

    [Fact]
    public async Task Choose_a_folder_lists_folders_without_dot_names_or_ARK_Cleanup_and_says_it_is_there()
    {
        NeedRig();
        await MakeFoldersAsync();
        await using var t = await FtpTarget.ConnectAsync(Settings("/"), Ct);
        Assert.Equal("/", t.Home);                              // vsftpd puts the person at the top of their (chrooted) home
        var here = await FtpFolderChoice.ListAsync(t, _folder, Ct);
        Assert.Equal(_folder, here.Path);
        Assert.Equal(["b-second", "Photos", "two  spaces", "Älbum"], here.Folders);   // ignoring case (Ä after z, as on the Mac); no file, no .hidden, no ARK Cleanup
        Assert.True(here.Here);
        var photos = await FtpFolderChoice.ListAsync(t, _folder + "/Photos/", Ct);
        Assert.Equal((_folder + "/Photos", 0, false), (photos.Path, photos.Folders.Count, photos.Here));
        var gone = await Assert.ThrowsAsync<FtpFolderException>(() => FtpFolderChoice.ListAsync(t, _folder + "/not-here", Ct));
        Assert.Equal(FtpFolderProblem.Gone, gone.Problem);
        Assert.Equal("That folder is not on FTP on 127.0.0.1 any more.", FtpFolderException.Words(gone.Problem, "FTP on 127.0.0.1"));
        // A listed name opens; Up one folder climbs to the top and no further.
        string? opened = MoveCore.FtpFolder(here.Path, here.Folders[^1]);
        Assert.Equal(_folder + "/Älbum", opened);
        Assert.Empty((await FtpFolderChoice.ListAsync(t, opened!, Ct)).Folders);
        string up = MoveCore.FtpFolder(MoveCore.FtpFolder(opened, "..")!, "..")!;
        Assert.Equal("/drive", up);
        string top = MoveCore.FtpFolder(up, "..")!;
        Assert.Equal("/", top);
        Assert.Equal("/", MoveCore.FtpFolder(top, ".."));
        Assert.Contains("drive", (await FtpFolderChoice.ListAsync(t, top, Ct)).Folders);
    }

    [Fact]
    public async Task New_folder_is_made_and_opened_and_a_bad_name_is_refused()
    {
        NeedRig();
        await MakeFoldersAsync();
        await using var t = await FtpTarget.ConnectAsync(Settings("/"), Ct);
        string made = await FtpFolderChoice.MakeAsync(t, _folder + "/Photos", "Holiday 2026", Ct);
        Assert.Equal(_folder + "/Photos/Holiday 2026", made);
        Assert.Equal(["Holiday 2026"], (await FtpFolderChoice.ListAsync(t, _folder + "/Photos", Ct)).Folders);
        Assert.Empty((await FtpFolderChoice.ListAsync(t, made, Ct)).Folders);                       // it opens
        Assert.Equal(made, await FtpFolderChoice.MakeAsync(t, _folder + "/Photos", "Holiday 2026", Ct));   // there already: opened, not an error
        foreach (string bad in new[] { "", ".x", "a/b", "ARK Cleanup", "end.", " lead" })
            Assert.Equal(FtpFolderProblem.BadName, (await Assert.ThrowsAsync<FtpFolderException>(() => FtpFolderChoice.MakeAsync(t, _folder, bad, Ct))).Problem);
        Assert.Equal(["b-second", "Photos", "two  spaces", "Älbum"], (await FtpFolderChoice.ListAsync(t, _folder, Ct)).Folders);   // nothing else was made
    }

    [Fact]
    public async Task Use_this_folder_where_nothing_may_be_written_keeps_the_person_there()
    {
        NeedRig();
        await MakeFoldersAsync();
        string locked = _folder + "/Photos";
        await using var raw = await RawAsync();
        if (!(await raw.Execute("SITE CHMOD 555 " + locked, Ct)).Success) Assert.Skip("this FTP server does not allow SITE CHMOD");
        try
        {
            await using var t = await FtpTarget.ConnectAsync(Settings("/"), Ct);
            var refused = await Assert.ThrowsAsync<FtpFolderException>(() => FtpFolderChoice.UseAsync(t, locked, Ct));
            Assert.Equal(FtpFolderProblem.Refused, refused.Problem);
            Assert.Equal(MoveWords.FolderRefused, refused.Message);
            Assert.Equal(FtpFolderProblem.Refused, (await Assert.ThrowsAsync<FtpFolderException>(() => FtpFolderChoice.MakeAsync(t, locked, "Inside", Ct))).Problem);
            var still = await FtpFolderChoice.ListAsync(t, locked, Ct);
            Assert.Equal((0, false), (still.Folders.Count, still.Here));                              // nothing was made

            // Through the drive service, as the screen does it: the connection is still the one being chosen on.
            var conn = (await Drives(_base).ConnectAsync(Rig(_folder), Ark, Ct)).Connection!;
            await using (conn.Target)
            {
                await Assert.ThrowsAsync<FtpFolderException>(() => DriveService.UseFtpFolderAsync(conn, locked, Ct));
                Assert.Equal(_folder, conn.ChooseFolderFrom);
                Assert.Equal(_folder, conn.Choice.FtpPath);
            }
        }
        finally
        {
            await raw.Execute("SITE CHMOD 755 " + locked, Ct);
        }
    }

    [Fact]
    public async Task A_new_server_opens_the_chooser_and_the_folder_used_becomes_the_drives_base()
    {
        NeedRig();
        await MakeFoldersAsync();
        var drives = Drives(_base);
        // A new server opens at the typed folder when it is there, else where the server put the person.
        var elsewhere = (await drives.ConnectAsync(Rig("/no/such/folder"), Ark, Ct)).Connection!;
        await elsewhere.Target.DisposeAsync();
        Assert.Equal("/", elsewhere.ChooseFolderFrom);
        var conn = (await drives.ConnectAsync(Rig(_folder), Ark, Ct)).Connection!;
        Assert.Equal(_folder, conn.ChooseFolderFrom);
        // Looking around wrote nothing: ARK Cleanup's folder is not in b-second until it is used.
        string folder = _folder + "/b-second";
        var folders = (IFtpFolders)conn.Target;
        Assert.False((await FtpFolderChoice.ListAsync(folders, folder, Ct)).Here);

        var used = await DriveService.UseFtpFolderAsync(conn, folder, Ct);
        Assert.Null(used.ChooseFolderFrom);
        Assert.Equal(folder, used.Choice.FtpPath);
        Assert.Equal(folder, Assert.IsType<FtpSource>(used.Source).Settings.BasePath);
        Assert.True((await FtpFolderChoice.ListAsync(folders, folder, Ct)).Here);                   // it holds ARK Cleanup now
        Assert.Equal(folder, await FtpFolderChoice.UseAsync(folders, folder, Ct));                  // a second time: found, not made again

        // The check writes into it, and the remembered drive keeps it.
        var marker = await DriveFiles.EnsureMarkerAsync(used.Target, TimeProvider.System, Ct);
        await used.Target.DisposeAsync();
        await using (var raw = await RawAsync())
            Assert.True(await raw.FileExists(folder + "/ARK Cleanup/" + MoveCore.Marker, Ct));
        var record = DriveService.RecordOf(used, marker, null, null);
        Assert.Equal(folder, record.FtpPath);
        await using (var again = await used.Source.OpenAsync(Ct))
            Assert.Equal(marker.Id, (await DriveFiles.ReadMarkerAsync(again, Ct))!.Id);

        // A remembered drive goes straight on: no chooser, and it is the same drive.
        var known = await drives.OpenKnownAsync(record, Ct);
        Assert.NotNull(known.Connection);
        await using (known.Connection.Target)
        {
            Assert.Null(known.Connection.ChooseFolderFrom);
            Assert.Equal(folder, known.Connection.Choice.FtpPath);
        }
    }

    [Fact]
    public async Task The_SMB_check_tells_SMB2_from_an_SMB1_only_router()
    {
        NeedRig(1445);
        NeedRig(1446);
        Assert.Equal(SmbDialect.Smb2, await SmbProbe.DialectAsync(Loopback, 1445, TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Equal(SmbDialect.Smb1Only, await SmbProbe.DialectAsync(Loopback, 1446, TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.True(await HomeGuard.PortOpenAsync(Loopback, 2121, TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
    }

    /// <summary>Closes the real FTP connection once, mid-STOR, after <paramref name="cutAt"/> bytes of a file.</summary>
    private sealed class CuttingSource(IMoveTargetSource inner, long cutAt) : IMoveTargetSource
    {
        public IMoveTargetSource Inner => inner;
        public bool Cut { get; private set; }
        public long Written;

        public async Task<IMoveTarget> OpenAsync(CancellationToken ct) => new Cutting(this, await inner.OpenAsync(ct));

        private sealed class Cutting(CuttingSource s, IMoveTarget t) : IMoveTarget
        {
            public string? FileSystem => t.FileSystem;
            public bool CanRewriteInPlace => t.CanRewriteInPlace;
            public bool IsPlain => t.IsPlain;
            public Task EnsureFolderAsync(string path, CancellationToken ct) => t.EnsureFolderAsync(path, ct);
            public Task<long> SizeAsync(string path, CancellationToken ct) => t.SizeAsync(path, ct);
            public async Task<TargetWriter> OpenWriteAsync(string path, long offset, CancellationToken ct) => new W(s, t, path, offset, await t.OpenWriteAsync(path, offset, ct));
            public Task<Stream> OpenReadAsync(string path, long offset, CancellationToken ct) => t.OpenReadAsync(path, offset, ct);
            public Task<bool> RenameAsync(string from, string to, CancellationToken ct) => t.RenameAsync(from, to, ct);
            public Task DeleteAsync(string path, CancellationToken ct) => t.DeleteAsync(path, ct);
            public Task<bool> SetModifiedAsync(string path, DateTime utc, CancellationToken ct) => t.SetModifiedAsync(path, utc, ct);
            public Task<long> FreeBytesAsync(CancellationToken ct) => t.FreeBytesAsync(ct);
            public Task<bool> IsReachableAsync(CancellationToken ct) => t.IsReachableAsync(ct);
            public Task<IReadOnlyList<string>> ListFoldersAsync(string path, CancellationToken ct) => t.ListFoldersAsync(path, ct);
            public ValueTask DisposeAsync() => t.DisposeAsync();
        }

        private sealed class W(CuttingSource s, IMoveTarget t, string path, long pos, TargetWriter inner) : TargetWriter
        {
            public override async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
            {
                if (!s.Cut && path.EndsWith(".ark-part", StringComparison.Ordinal) && pos + data.Length > s.CutAt)
                {
                    s.Cut = true;
                    await t.DisposeAsync();                    // the Wi-Fi drops: control and data connections close
                    throw new DriveGoneException();
                }
                await inner.WriteAsync(data, ct);
                pos += data.Length;
                Interlocked.Add(ref s.Written, data.Length);
            }
            public override ValueTask CommitAsync(CancellationToken ct) => inner.CommitAsync(ct);
            public override ValueTask CompleteAsync(long length, CancellationToken ct) => inner.CompleteAsync(length, ct);
            public override async ValueTask DisposeAsync() { try { await inner.DisposeAsync(); } catch (Exception) { } }
        }

        public long CutAt => cutAt;
    }
}
