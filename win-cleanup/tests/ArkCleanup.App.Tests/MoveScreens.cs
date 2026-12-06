using Avalonia.Headless.XUnit;
using Avalonia.Platform;
using ArkCleanup.App.Controls;
using ArkCleanup.App.ViewModels;
using ArkCleanup.Model;
using ArkCleanup.Moving;
using ArkCleanup.Policy;
using ArkCleanup.Sample;
using SkiaSharp;

namespace ArkCleanup.App.Tests;

/// <summary>"Move to a drive" on the sample PC: its pretend USB stick and router drive are folders inside the sample.</summary>
public class MoveScreenTests
{
    private static FindingViewModel Holiday(TierListViewModel list) =>
        list.Groups.SelectMany(g => g.Items).First(i => i.Finding.Paths.Any(p => p.Path.EndsWith(Path.Combine("Videos", "holiday.mp4"), StringComparison.Ordinal)));

    [AvaloniaFact]
    public async Task Move_to_a_drive_copies_checks_removes_and_brings_back()
    {
        using var s = new Screen();
        await s.ScanAsync();
        s.Vm.OpenTier(Tier.Review);
        var item = Holiday(s.Vm.OpenList!);
        string source = item.Finding.Paths[0].Path;
        byte[] bytes = File.ReadAllBytes(source);
        item.IsSelected = true;
        Assert.True(s.Vm.CanMove);
        Assert.True(s.Vm.CanMoveSelected);
        s.Shot("01-bar", "move");

        s.Vm.MoveSelectedCommand.Execute(null);
        var mv = Assert.IsType<MoveViewModel>(s.Vm.Move);
        Assert.True(mv.IsPick);
        Assert.False(s.Vm.ShowSelectionBar);
        var usb = Assert.Single(mv.PluggedIn);
        Assert.Equal("SAMPLE USB (E:)", usb.Label);
        await mv.FindCommand.ExecuteAsync(null);
        Assert.Contains(mv.Network, n => n.Label == "USB_Storage on 192.168.1.1");
        s.Shot("02-pick", "move");

        // A typed file share off the home network is refused before anything connects (SPEC "Reaching the drive":
        // file sharing never leaves the home network)…
        mv.Address = @"\\8.8.8.8\share";
        await mv.FindCommand.ExecuteAsync(null);
        Assert.Equal(MoveWords.NotHome("8.8.8.8"), mv.ProblemText);
        Assert.DoesNotContain(mv.Network, n => n.Choice.Beyond);
        // …while any other typed address off the home network goes the "Servers beyond home" way: it is offered as an
        // FTP server and nothing connects until it is picked.
        mv.Address = "8.8.8.8";
        await mv.FindCommand.ExecuteAsync(null);
        Assert.Equal("", mv.ProblemText);
        var beyond = Assert.Single(mv.Network, n => n.Choice.Beyond);
        Assert.Equal("FTP on 8.8.8.8", beyond.Label);
        Assert.Equal(DriveKind.Ftp, beyond.Choice.Kind);
        Assert.True(mv.IsPick);
        Assert.Empty(s.Vm.Services.Moves.Drives());
        mv.Address = "";

        await mv.PickCommand.ExecuteAsync(usb);
        Screen.Pump();
        Assert.True(mv.IsReady, mv.ProblemText);
        Assert.Equal(MoveWords.Found("SAMPLE USB (E:)"), mv.CheckLines[0]);
        Assert.Contains(mv.CheckLines, l => l.StartsWith("Writes about ", StringComparison.Ordinal));
        Assert.True(mv.CanStart);
        Assert.Equal("Move 1 file", mv.StartText);
        Assert.NotEqual("", mv.EstimateText);
        s.Shot("03-ready", "move");

        await mv.StartCommand.ExecuteAsync(null);
        Screen.Pump();
        Assert.True(mv.IsDone, mv.ProblemText);
        Assert.Equal("Moved 1 file", mv.DoneTitle);
        Assert.Empty(mv.Stayed);
        Assert.False(File.Exists(source));
        var drives = Assert.IsType<SampleDriveService>(s.Vm.Services.Drives);
        string copy = Path.Combine(drives.UsbFolder, "ARK Cleanup", "SAMPLE-PC", "Videos", "holiday.mp4");
        Assert.Equal(bytes, File.ReadAllBytes(copy));
        Assert.True(File.Exists(Path.Combine(drives.UsbFolder, "ARK Cleanup", MoveCore.Marker)));
        Assert.True(File.Exists(Path.Combine(drives.UsbFolder, "ARK Cleanup", "SAMPLE-PC", MoveCore.Index)));
        Assert.DoesNotContain(s.Vm.Result!.Findings, f => f.Paths.Any(p => p.Path == source));
        Assert.Contains(s.Vm.Services.Audit.Recent(20), r => r.Action == "move" && r.Path == source && r.Outcome == "done" && r.Destination!.Contains("holiday.mp4", StringComparison.Ordinal));
        s.Shot("04-done", "move");
        await mv.CloseCommand.ExecuteAsync(null);
        Assert.Null(s.Vm.Move);
        Assert.False(s.Vm.HasMoveBanner);

        s.Vm.ShowSettingsCommand.Execute(null);
        var row = Assert.Single(s.Vm.Settings.Moved);
        Assert.StartsWith("holiday.mp4 · ", row.Text, StringComparison.Ordinal);
        Assert.EndsWith(" · SAMPLE USB (E:) · " + DateTime.Now.ToString("d MMM yyyy", System.Globalization.CultureInfo.CurrentCulture), row.Text, StringComparison.Ordinal);
        s.Shot("05-moved-list", "move");
        await s.Vm.Settings.BringBackCommand.ExecuteAsync(row);
        Assert.Equal(MoveWords.BroughtBack(Path.GetDirectoryName(source)!), s.Vm.Settings.MovedStatus);
        Assert.Equal(bytes, File.ReadAllBytes(source));
        Assert.True(File.Exists(copy));                       // the copy on the drive stays
        Assert.Empty(s.Vm.Settings.Moved);
        s.Shot("06-brought-back", "move");
    }

    [AvaloniaFact]
    public async Task While_a_move_runs_its_items_leave_the_lists_and_those_that_stay_come_back()
    {
        using var s = new Screen();
        await s.ScanAsync();
        s.Vm.OpenTier(Tier.Review);
        var item = Holiday(s.Vm.OpenList!);
        string source = item.Finding.Paths[0].Path;
        item.IsSelected = true;
        s.Vm.MoveSelectedCommand.Execute(null);
        var mv = s.Vm.Move!;
        s.Vm.MoveStarted(mv, [source]);
        Assert.DoesNotContain(s.Vm.Result!.Findings, f => f.Paths.Any(p => p.Path == source));
        Assert.DoesNotContain(s.Vm.OpenList!.Groups.SelectMany(g => g.Items), i => i.Finding.Paths.Any(p => p.Path == source));
        s.Vm.MoveFinished(mv);                                // the file is still here (it stayed): it comes back
        Assert.Contains(s.Vm.Result!.Findings, f => f.Paths.Any(p => p.Path == source));
    }

    [AvaloniaFact]
    public async Task A_move_the_app_quit_during_offers_carry_on_and_stop_cleans_up()
    {
        using var s = new Screen();
        await s.ScanAsync();
        s.Vm.OpenTier(Tier.Review);
        var item = Holiday(s.Vm.OpenList!);
        string source = item.Finding.Paths[0].Path;
        item.IsSelected = true;
        s.Vm.MoveSelectedCommand.Execute(null);
        var mv = s.Vm.Move!;
        await mv.PickCommand.ExecuteAsync(mv.PluggedIn[0]);
        Assert.True(mv.IsReady, mv.ProblemText);
        await mv.CloseCommand.ExecuteAsync(null);

        // What a quit leaves: a running journal and a part file on the drive.
        var store = s.Vm.Services.Moves;
        var drive = Assert.Single(store.Drives());
        var job = MoveEngine.Plan(drive, "SAMPLE-PC", [(source, item.Finding.Id)], p => DriveFiles.Relative(p, s.Vm.Services.Folders.UserProfile), s.Vm.Services.Time, recycle: false);
        job.Files[0].State = MoveState.Copying;
        store.SaveJob(job);
        var drives = Assert.IsType<SampleDriveService>(s.Vm.Services.Drives);
        string part = Path.Combine(drives.UsbFolder, "ARK Cleanup", "SAMPLE-PC", "Videos", MoveCore.PartName("holiday.mp4"));
        Directory.CreateDirectory(Path.GetDirectoryName(part)!);
        File.WriteAllText(part, "half");

        // The next start: a new window over the same data offers Carry on.
        var next = ((App)Avalonia.Application.Current!).CreateViewModel(s.Vm.Services);
        s.Window.DataContext = next;
        Assert.True(next.HasMoveBanner);
        Assert.Equal(MoveWords.CarryOn, next.MoveBannerButton);
        next.OpenMoveCommand.Execute(null);
        var again = Assert.IsType<MoveViewModel>(next.Move);
        Assert.True(again.IsMoving);
        Assert.True(again.CanCarryOn);
        s.Shot("09-unfinished", "move");
        await again.StopCommand.ExecuteAsync(null);
        Assert.False(File.Exists(part));                      // Stop deletes the unfinished copy…
        Assert.True(File.Exists(source));                     // …and the file stays on this PC
        Assert.Equal("stopped", store.Job(job.Id)!.Status);
        Assert.Null(store.Unfinished());
        Assert.Null(next.Move);
        Assert.False(next.HasMoveBanner);
    }

    [AvaloniaFact]
    public async Task The_confirmation_offers_moving_them_to_a_drive_instead()
    {
        using var s = new Screen();
        await s.ScanAsync();
        s.Vm.OpenTier(Tier.Review);
        Holiday(s.Vm.OpenList!).IsSelected = true;
        s.Vm.FreeUpSelectedCommand.Execute(null);
        var sheet = Assert.IsType<ConfirmViewModel>(s.Vm.Sheet);
        Assert.True(sheet.CanMoveInstead);
        Assert.True(sheet.UseRecycleBin);
        Assert.False(sheet.CanConfirm);                       // "Worth a look" needs the tick to remove…
        sheet.UseMove = true;
        Assert.False(sheet.UseRecycleBin);
        Assert.True(sheet.CanConfirm);                        // …but moving keeps a checked copy
        Assert.Equal(MoveWords.Action, sheet.ConfirmText);
        s.Shot("07-confirm-move", "move");
        await sheet.ConfirmCommand.ExecuteAsync(null);
        Screen.Pump();
        Assert.Null(s.Vm.Sheet);
        Assert.IsType<MoveViewModel>(s.Vm.Move);
    }

    [AvaloniaFact]
    public async Task The_guide_has_six_numbered_steps()
    {
        using var s = new Screen();
        await s.ScanAsync();
        s.Vm.OpenTier(Tier.Review);
        Holiday(s.Vm.OpenList!).IsSelected = true;
        s.Vm.MoveSelectedCommand.Execute(null);
        var mv = s.Vm.Move!;
        mv.ShowGuideCommand.Execute(null);
        Assert.True(mv.IsGuide);
        Assert.Equal(6, mv.GuideSteps.Count);
        Assert.Equal("1", mv.GuideSteps[0].Number);
        Assert.Equal("Then click Find my drive.", mv.GuideSteps[3].Text);   // "tap" reads "click" on Windows
        if (mv.HasVideo)
        {
            mv.WatchVideoCommand.Execute(null);
            Assert.True(mv.ShowVideo);
        }
        s.Shot("08-guide", "move");
        mv.BackCommand.Execute(null);
        Assert.True(mv.IsPick);
    }

    [AvaloniaFact]
    public async Task Policy_can_turn_moving_off()
    {
        using var s = new Screen(policy: new ArkCleanupPolicy { AllowMoveToDrive = false, Managed = true });
        await s.ScanAsync();
        Assert.False(s.Vm.CanMove);
        s.Vm.OpenTier(Tier.Review);
        Holiday(s.Vm.OpenList!).IsSelected = true;
        Assert.False(s.Vm.CanMoveSelected);
        s.Vm.FreeUpSelectedCommand.Execute(null);
        Assert.False(s.Vm.Sheet!.CanMoveInstead);
        s.Vm.ShowSettingsCommand.Execute(null);
        Assert.Contains(MoveWords.PolicyNoMove, s.Vm.Settings.PolicyRows);
    }

    /// <summary>
    /// SPEC.md "The person chooses the folder", on the screens: a router's FTP server (pretend: <see cref="RouterFtp"/>)
    /// is found, signed in to, and a folder chosen on it before the check. Its top lists the drive's partitions and
    /// takes no new folder, as many routers' do.
    /// </summary>
    [AvaloniaFact]
    public async Task A_new_FTP_server_asks_for_a_folder_between_sign_in_and_the_check()
    {
        RouterFtp? router = null;
        using var s = new Screen(drives: dir => router = new RouterFtp(dir));
        await s.ScanAsync();
        s.Vm.OpenTier(Tier.Review);
        Holiday(s.Vm.OpenList!).IsSelected = true;
        s.Vm.MoveSelectedCommand.Execute(null);
        var mv = s.Vm.Move!;
        await mv.FindCommand.ExecuteAsync(null);
        var ftp = Assert.Single(mv.Network);
        Assert.Equal(RouterFtp.Label, ftp.Label);

        await mv.PickCommand.ExecuteAsync(ftp);
        Assert.True(mv.IsSignIn, mv.ProblemText);
        mv.User = "ark";
        mv.Password = "ark-test-1";
        await mv.SignInCommand.ExecuteAsync(null);
        Screen.Pump();

        // Signed in: the folder step, at the top of the server (no folder was typed), before anything is written.
        Assert.True(mv.IsFolder, mv.SignInError);
        Assert.Equal("Choose a folder on FTP on 192.168.1.1", mv.FolderTitle);
        Assert.Equal(RouterFtp.Label, mv.FolderWhere);
        Assert.True(mv.Folders.SequenceEqual(["sda1", "sdb1"]), mv.FolderError);
        Assert.False(mv.CanGoUp);                              // no Up one folder at the top
        Assert.Empty(s.Vm.Services.Moves.Drives());
        s.Shot("10-folder-top", "move");

        // The top takes no new folder: Use this folder keeps the person here, and nothing was made.
        await mv.UseFolderCommand.ExecuteAsync(null);
        Assert.True(mv.IsFolder);
        Assert.Equal(MoveWords.FolderRefused, mv.FolderError);
        Assert.Equal("/", mv.FolderPath);
        Assert.False(Directory.Exists(router!.Local("/ARK Cleanup")));
        s.Shot("11-folder-refused", "move");

        await mv.OpenFolderCommand.ExecuteAsync("sda1");
        Assert.Equal("FTP on 192.168.1.1 › sda1", mv.FolderWhere);
        Assert.Equal(["Backups", "films"], mv.Folders);       // ignoring case; .Trash-1000 is hidden
        Assert.True(mv.CanGoUp);
        Assert.Equal("", mv.FolderError);
        await mv.UpFolderCommand.ExecuteAsync(null);
        Assert.Equal(("/", false), (mv.FolderPath, mv.CanGoUp));
        await mv.OpenFolderCommand.ExecuteAsync("sda1");

        // A folder that went away meanwhile: said, and the person stays where they were.
        Directory.Delete(router.Local("/sda1/films"));
        await mv.OpenFolderCommand.ExecuteAsync("films");
        Assert.Equal(MoveWords.FolderGone(RouterFtp.Label), mv.FolderError);
        Assert.Equal("/sda1", mv.FolderPath);

        // New folder: a bad name is refused; a good one is made and opened.
        mv.NewFolderCommand.Execute(null);
        Assert.True(mv.IsNewFolder);
        mv.NewFolderName = "a/b";
        await mv.CreateFolderCommand.ExecuteAsync(null);
        Assert.Equal(MoveWords.FolderBadName, mv.FolderError);
        Assert.True(mv.IsNewFolder);
        mv.NewFolderName = "ARK moves";
        await mv.CreateFolderCommand.ExecuteAsync(null);
        Assert.False(mv.IsNewFolder);
        Assert.Equal(("/sda1/ARK moves", "FTP on 192.168.1.1 › sda1 › ARK moves", true), (mv.FolderPath, mv.FolderWhere, mv.NoFolders));
        Assert.True(Directory.Exists(router.Local("/sda1/ARK moves")));
        s.Shot("12-folder-new", "move");
        mv.NewFolderCommand.Execute(null);
        mv.NewFolderName = "Not wanted";
        s.Shot("13-folder-naming", "move");
        mv.CancelNewFolderCommand.Execute(null);
        Assert.False(Directory.Exists(router.Local("/sda1/ARK moves/Not wanted")));

        // Use this folder: tested (ARK Cleanup's folder made there), then the usual check, with that folder as the base.
        await mv.UseFolderCommand.ExecuteAsync(null);
        Screen.Pump();
        Assert.True(mv.IsReady, mv.FolderError + mv.ProblemText);
        Assert.Equal(MoveWords.Found(RouterFtp.Label), mv.CheckLines[0]);
        Assert.Contains(MoveWords.SignedIn, mv.CheckLines);
        Assert.Contains(MoveWords.PlainFtp, mv.Notes);
        Assert.True(File.Exists(router.Local("/sda1/ARK moves/ARK Cleanup/" + MoveCore.Marker)));
        var drive = Assert.Single(s.Vm.Services.Moves.Drives());
        Assert.Equal("/sda1/ARK moves", drive.FtpPath);
        await mv.CloseCommand.ExecuteAsync(null);

        // Next time the remembered drive shows its folder and goes straight to the check…
        s.Vm.MoveSelectedCommand.Execute(null);
        var again = s.Vm.Move!;
        var remembered = Assert.Single(again.Network);
        Assert.Equal("ftp://192.168.1.1 · sda1 › ARK moves", remembered.Detail);
        s.Shot("14-folder-remembered", "move");
        await again.PickCommand.ExecuteAsync(remembered);
        Screen.Pump();
        Assert.True(again.IsReady, again.ProblemText);
        Assert.Equal("/sda1/ARK moves", Assert.Single(s.Vm.Services.Moves.Drives()).FtpPath);   // the same drive, not a second one
        again.BackCommand.Execute(null);

        // …while the server found again is another way in: another folder there would be another drive. The folder in
        // use says ARK Cleanup is already there.
        await again.FindCommand.ExecuteAsync(null);
        var found = Assert.Single(again.Network, n => !n.Remembered);
        await again.PickCommand.ExecuteAsync(found);
        Assert.True(again.IsFolder, again.ProblemText);
        await again.OpenFolderCommand.ExecuteAsync("sda1");
        await again.OpenFolderCommand.ExecuteAsync("ARK moves");
        Assert.True(again.FolderHasArk);
        Assert.Empty(again.Folders);                           // ARK Cleanup itself is never listed
        s.Shot("15-folder-ark-here", "move");
        again.BackCommand.Execute(null);
        Assert.True(again.IsPick);
    }

    [AvaloniaFact]
    public void The_guide_video_is_an_app_asset()
    {
        Assert.True(AssetLoader.Exists(MoveViewModel.GuideVideo));
    }

    /// <summary>The installed guide video (an animated WebP of partial frames) decodes frame by frame, in order.</summary>
    [Fact]
    public void The_guide_video_decodes_every_frame_in_order()
    {
        string path = GuideFile();
        Assert.True(File.Exists(path), path);
        using var stream = File.OpenRead(path);
        using var frames = WebpFrames.Load(stream);
        Assert.NotNull(frames);
        Assert.True(frames.Count > 1, $"{frames.Count} frames");
        Assert.True(frames.Width > 0 && frames.Height > 0);
        var total = TimeSpan.Zero;
        uint previous = 0;
        int changed = 0;
        for (int i = 0; i < frames.Count; i++)
        {
            var bmp = frames.Decode(i);
            Assert.True(frames.LastResult is SKCodecResult.Success or SKCodecResult.IncompleteInput, $"frame {i}: {frames.LastResult}");
            Assert.True(frames.Duration(i) > TimeSpan.Zero);
            total += frames.Duration(i);
            uint sum = Checksum(bmp);
            if (i > 0 && sum != previous) changed++;
            previous = sum;
        }
        Assert.True(changed > 0, "every frame looked the same");
        Assert.True(total > TimeSpan.FromSeconds(1), total.ToString());
    }

    private static uint Checksum(SKBitmap bmp)
    {
        uint h = 2166136261;
        var span = bmp.GetPixelSpan();
        for (int i = 0; i < span.Length; i += 61) h = (h ^ span[i]) * 16777619;
        return h;
    }

    private static string GuideFile()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ArkCleanup.slnx"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir.FullName, "src", "ArkCleanup.App", "Assets", "Guide", "drive-guide.webp");
    }
}

/// <summary>
/// A router at 192.168.1.1 with an FTP server and nothing else, for the choose-a-folder screen. The server is a folder
/// (<c>ftp-server</c> in the sample's folder): its top lists the USB drive's partitions sda1 and sdb1 and refuses new
/// folders, as many routers' do; it takes the user name ark and the password ark-test-1. The connection goes through
/// the real drive service (sign-in, remembered password, Choose a folder, Use this folder); only the server is pretend.
/// </summary>
internal sealed class RouterFtp : DriveService
{
    public const string Label = "FTP on 192.168.1.1";
    private readonly string _root;

    public RouterFtp(string sampleDir) : base(ArkCleanupPolicy.None, new MemoryCredentialStore()) => _root = Path.Combine(sampleDir, "ftp-server");

    /// <summary>Made when the router is first looked for: the sample PC clears its folder when it is built, after this.</summary>
    private void SwitchOn()
    {
        if (Directory.Exists(_root)) return;
        foreach (string d in new[] { "sda1/Backups", "sda1/films", "sda1/.Trash-1000", "sdb1" }) Directory.CreateDirectory(Path.Combine(_root, d));
    }

    public override string DeviceName => "SAMPLE-PC";
    public override (long Free, long Total) DeviceSpace(string path) => (96L << 30, 476L << 30);

    /// <summary>The folder on this Mac that stands for <paramref name="path"/> on the server.</summary>
    public string Local(string path) => Path.Combine(_root, path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));

    public override IReadOnlyList<DriveChoice> PluggedIn() => [];

    public override Task<FindResult> FindAsync(CancellationToken ct)
    {
        SwitchOn();
        return Task.FromResult(new FindResult([new DriveChoice { Label = Label, Kind = DriveKind.Ftp, Host = "192.168.1.1", Port = 21, FtpPath = "/" }]));
    }

    protected override Task<IMoveTarget> OpenFtpAsync(FtpSettings settings, CancellationToken ct)
    {
        if (settings.User != "ark" || settings.Password != "ark-test-1") throw new UnauthorizedAccessException(MoveWords.WrongPassword);
        return Task.FromResult<IMoveTarget>(new Server(this, settings.BasePath));
    }

    /// <summary>One signed-in connection: the folder commands on the server's folders, and files below the base like a folder drive.</summary>
    private sealed class Server(RouterFtp router, string basePath) : IMoveTarget, IFtpFolders
    {
        private FolderTarget _files = new(router.Local(basePath));

        public string Home => "/";
        public string? FileSystem => null;
        public bool CanRewriteInPlace => false;
        public bool IsPlain => true;

        public Task<bool> IsFolderAsync(string path, CancellationToken ct) => Task.FromResult(Directory.Exists(router.Local(path)));

        public Task<IReadOnlyList<string>> FolderNamesAsync(string path, CancellationToken ct)
        {
            if (!Directory.Exists(router.Local(path))) throw new FtpFolderException(FtpFolderProblem.Gone);
            return Task.FromResult<IReadOnlyList<string>>([.. Directory.GetDirectories(router.Local(path)).Select(d => Path.GetFileName(d)!)]);
        }

        public Task<bool> MakeFolderAsync(string path, CancellationToken ct)
        {
            string local = router.Local(path), parent = Path.GetDirectoryName(local.TrimEnd(Path.DirectorySeparatorChar))!;
            bool top = string.Equals(Path.TrimEndingDirectorySeparator(parent), Path.TrimEndingDirectorySeparator(router._root), StringComparison.Ordinal);
            if (top || Directory.Exists(local) || !Directory.Exists(parent)) return Task.FromResult(false);
            Directory.CreateDirectory(local);
            return Task.FromResult(true);
        }

        public void Rebase(string path) => _files = new FolderTarget(router.Local(path));

        public Task EnsureFolderAsync(string path, CancellationToken ct) => _files.EnsureFolderAsync(path, ct);
        public Task<long> SizeAsync(string path, CancellationToken ct) => _files.SizeAsync(path, ct);
        public Task<TargetWriter> OpenWriteAsync(string path, long offset, CancellationToken ct) => _files.OpenWriteAsync(path, offset, ct);
        public Task<Stream> OpenReadAsync(string path, long offset, CancellationToken ct) => _files.OpenReadAsync(path, offset, ct);
        public Task<bool> RenameAsync(string from, string to, CancellationToken ct) => _files.RenameAsync(from, to, ct);
        public Task DeleteAsync(string path, CancellationToken ct) => _files.DeleteAsync(path, ct);
        public Task<bool> SetModifiedAsync(string path, DateTime utc, CancellationToken ct) => _files.SetModifiedAsync(path, utc, ct);
        public Task<long> FreeBytesAsync(CancellationToken ct) => Task.FromResult(-1L);
        public Task<bool> IsReachableAsync(CancellationToken ct) => Task.FromResult(true);
        public Task<IReadOnlyList<string>> ListFoldersAsync(string path, CancellationToken ct) => _files.ListFoldersAsync(path, ct);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
