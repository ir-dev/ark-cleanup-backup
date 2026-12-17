using System.Collections.ObjectModel;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ArkCleanup.Model;
using ArkCleanup.Moving;
using ArkCleanup.Reporting;

namespace ArkCleanup.App.ViewModels;

public enum MoveStep { Pick, SignIn, Folder, Checking, Ready, Moving, Done, Guide, Restore }

/// <summary>What the drive picker is for: a move, Back up by itself's drive, or Bring everything back.</summary>
public enum MovePurpose { Move, Backup, Restore }

/// <summary>One file the person chose to move.</summary>
public sealed record MoveFile(string Path, string? FindingId, long Size);

/// <summary>A drive in the picker.</summary>
public sealed class DriveChoiceViewModel(DriveChoice choice, string detail, bool remembered = false)
{
    public DriveChoice Choice { get; } = choice;
    public string Label => Choice.Label;
    public string Detail { get; } = detail;
    public bool Remembered { get; } = remembered;
}

/// <summary>A device folder on the drive in Bring everything back: "{device folder} · {n} files · {size}" (from this PC: "· from this PC").</summary>
public sealed record RestoreRowViewModel(RestoreFolder Folder, string Text);

/// <summary>A numbered step of the set-up guide.</summary>
public sealed record GuideStepViewModel(string Number, string Step, string Text);

/// <summary>One file while moving: its name, size and state in SPEC.md's words.</summary>
public sealed partial class MoveRowViewModel(string name, long size) : ObservableObject
{
    public string Name { get; } = name;
    public string SizeText { get; } = Format.Bytes(size);
    [ObservableProperty] public partial string StateText { get; set; } = MoveWords.StateWaiting;
    [ObservableProperty] public partial bool IsProblem { get; set; }
    [ObservableProperty] public partial bool IsMoved { get; set; }
}

/// <summary>
/// "Move to a drive" (move-spec/SPEC.md): pick a drive → sign in → (a new FTP server: choose its folder) → check (room,
/// speed, time) → moving (per file, time left, speed, advice, Pause / Carry on / Stop) → done. Also the set-up guide,
/// and carrying on a move that did not finish. The same picker, sign-in and check choose Back up by itself's drive
/// (<see cref="ForDrive"/>: no speed test, then the drive goes back to the backup) and the drive to bring everything
/// back from (the device folders on it, then Bring everything back).
/// </summary>
public sealed partial class MoveViewModel : ObservableObject
{
    public static readonly Uri GuideVideo = new("avares://ArkCleanup/Assets/Guide/drive-guide.webp");

    private readonly MainViewModel _main;
    private List<MoveFile> _files;
    private DriveChoice? _choice;
    private DriveConnection? _connection;
    private DriveRecord? _drive;
    private FitResult? _fit;
    private MoveJob? _resume;
    private MoveControl? _control;
    private readonly CancellationTokenSource _cancel = new();
    private MoveStep _beforeGuide = MoveStep.Pick;
    private MovePurpose _purpose = MovePurpose.Move;
    private Action<DriveRecord>? _chosen;
    /// <summary>Signing in again to the backup's drive: its marker id, which the check must find there (<see cref="ForSignIn"/>).</summary>
    private string? _expect;

    public MoveViewModel(MainViewModel main, IReadOnlyList<MoveFile> files)
    {
        _main = main;
        _files = [.. files];
        foreach (var d in Drives.PluggedInAllowed()) PluggedIn.Add(new DriveChoiceViewModel(d, d.Free >= 0 ? MoveWords.Free(d.Free) : ""));
        foreach (var r in _main.Services.Moves.Drives().Where(r => !r.PluggedIn))
            Network.Add(new DriveChoiceViewModel(DriveService.ChoiceOf(r), Detail(DriveService.ChoiceOf(r), remembered: true), remembered: true));
        GuideSteps = [.. MoveWords.GuideSteps.Select((s, i) => new GuideStepViewModel((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), s.Step, s.Text))];
        HasVideo = Drives.MotionEnabled && Exists(GuideVideo);
        SelectionText = Selection(_files);
    }

    /// <summary>A move that did not finish (the app closed, the PC restarted): it carries on from its journal.</summary>
    public static MoveViewModel ForUnfinished(MainViewModel main, MoveJob job)
    {
        var vm = new MoveViewModel(main, []) { _resume = job };
        vm.MovingTitle = MoveWords.MovingTitle(job.DriveLabel);
        vm.FillRows(job);
        vm.Step = MoveStep.Moving;
        vm.IsPaused = true;
        vm.CanCarryOn = true;
        return vm;
    }

    /// <summary>
    /// The picker alone: for Back up by itself (<paramref name="chosen"/> gets the drive once it passed its check) or
    /// Bring everything back (the device folders on the drive follow the check).
    /// </summary>
    public static MoveViewModel ForDrive(MainViewModel main, MovePurpose purpose, Action<DriveRecord>? chosen) =>
        new(main, []) { _purpose = purpose, _chosen = chosen };

    /// <summary>
    /// The backup's answer "Sign in": straight to the sign-in for its drive, then the check, then <paramref name="chosen"/>.
    /// Whatever answers at the drive's address asked for the password, so the check must find the drive's own marker
    /// there and never makes one (SPEC.md "Signing in again proves the drive"); another drive picked in the same
    /// window is Change, and gets the usual check.
    /// </summary>
    public static MoveViewModel ForSignIn(MainViewModel main, DriveRecord drive, Action<DriveRecord> chosen)
    {
        var vm = ForDrive(main, MovePurpose.Backup, chosen);
        vm._expect = drive.Id;
        vm._choice = DriveService.ChoiceOf(drive);
        vm.SignInTitle = MoveWords.SignInTitle(drive.Label);
        vm.IsFtpSignIn = drive.Kind == DriveKind.Ftp;
        vm.User = drive.User ?? "";
        vm.Step = MoveStep.SignIn;
        return vm;
    }

    public MovePurpose Purpose => _purpose;

    private DriveService Drives => _main.Services.Drives;

    /// <summary>
    /// The address under a network drive's name: ftp://host[:port], \\host\share, or the drive's own path. A remembered
    /// FTP drive adds the folder chosen for it when that is not the top ("ftp://192.168.1.1 · sda1 › Backups"): another
    /// folder on the same server is another drive (SPEC.md "The person chooses the folder").
    /// </summary>
    private static string Detail(DriveChoice d, bool remembered = false)
    {
        if (d.Kind != DriveKind.Ftp)
            return d.Host is not null && d.Share is not null ? $@"\\{d.Host}\{d.Share}" : d.Host ?? d.Path ?? "";
        string address = $"ftp://{d.Host}{(d.Port is 0 or 21 ? "" : ":" + d.Port.ToString(System.Globalization.CultureInfo.InvariantCulture))}";
        string folder = MoveCore.FtpFolder(d.FtpPath) ?? "/";
        return remembered && folder != "/" ? address + " · " + string.Join(" › ", folder.Split('/', StringSplitOptions.RemoveEmptyEntries)) : address;
    }

    private static bool Exists(Uri uri)
    {
        try { return AssetLoader.Exists(uri); }
        catch (Exception) { return false; }
    }

    private static string Selection(IReadOnlyCollection<MoveFile> files) =>
        $"{files.Count:N0} {(files.Count == 1 ? "file" : "files")} · {Format.Bytes(files.Sum(f => f.Size))}";

    // ------------------------------------------------------------------------------------------ steps

    [ObservableProperty] public partial MoveStep Step { get; set; } = MoveStep.Pick;
    [ObservableProperty] public partial bool IsBusy { get; set; }
    public bool IsPick => Step == MoveStep.Pick;
    public bool IsSignIn => Step == MoveStep.SignIn;
    public bool IsFolder => Step == MoveStep.Folder;
    public bool IsChecking => Step == MoveStep.Checking;
    public bool IsReady => Step == MoveStep.Ready;
    public bool IsMoving => Step == MoveStep.Moving;
    public bool IsDone => Step == MoveStep.Done;
    public bool IsGuide => Step == MoveStep.Guide;
    public bool IsRestore => Step == MoveStep.Restore;
    public bool IsRunning { get; private set; }

    partial void OnStepChanged(MoveStep value)
    {
        foreach (var p in new[] { nameof(IsPick), nameof(IsSignIn), nameof(IsFolder), nameof(IsChecking), nameof(IsReady), nameof(IsMoving), nameof(IsDone), nameof(IsGuide), nameof(IsRestore) })
            OnPropertyChanged(p);
    }

    // ------------------------------------------------------------------------------------------ pick

    public string SelectionText { get; }
    /// <summary>The line under the picker's title: the files to move, or what the drive is for.</summary>
    public string PickText => _purpose switch
    {
        MovePurpose.Backup => MoveWords.BackupChoosingText,
        MovePurpose.Restore => MoveWords.RestoreChoose,
        _ => SelectionText,
    };
    public ObservableCollection<DriveChoiceViewModel> PluggedIn { get; } = [];
    public ObservableCollection<DriveChoiceViewModel> Network { get; } = [];
    public bool HasPluggedIn => PluggedIn.Count > 0;
    [ObservableProperty] public partial string Address { get; set; } = "";
    [ObservableProperty] public partial bool IsSearching { get; set; }
    [ObservableProperty] public partial bool NothingFound { get; set; }
    [ObservableProperty] public partial string ProblemTitle { get; set; } = "";
    [ObservableProperty] public partial string ProblemText { get; set; } = "";
    public bool HasProblem => ProblemTitle.Length > 0 || ProblemText.Length > 0;
    public bool HasProblemTitle => ProblemTitle.Length > 0;
    partial void OnProblemTitleChanged(string value) { OnPropertyChanged(nameof(HasProblem)); OnPropertyChanged(nameof(HasProblemTitle)); }
    partial void OnProblemTextChanged(string value) => OnPropertyChanged(nameof(HasProblem));

    private void Problem(DriveProblem problem, string? address)
    {
        string a = address ?? "";
        (ProblemTitle, ProblemText) = problem switch
        {
            DriveProblem.Smb1 => (MoveWords.Smb1Title, MoveWords.Smb1Text(a)),
            DriveProblem.NotHome => ("", MoveWords.NotHome(a)),
            DriveProblem.GuestBlocked => (MoveWords.GuestBlockedTitle, MoveWords.GuestBlockedText(a)),
            DriveProblem.Signing => (MoveWords.SigningTitle, MoveWords.SigningText(a)),
            DriveProblem.NotAllowed => ("", _main.Services.Policy.AllowMoveToDrive ? MoveWords.PolicyNotListed(a) : MoveWords.PolicyNoMove),
            DriveProblem.NoFtp => ("", MoveWords.PolicyNoFtp),
            DriveProblem.NeedsFtps => ("", MoveWords.PolicyNeedsFtps),
            DriveProblem.WrongPassword => ("", MoveWords.WrongPassword),
            DriveProblem.NotFound => ("", MoveWords.NotFound),
            _ => ("", ""),
        };
    }

    private void ClearProblem() { ProblemTitle = ""; ProblemText = ""; NothingFound = false; }

    [RelayCommand]
    private async Task FindAsync()
    {
        if (IsSearching) return;
        ClearProblem();
        IsSearching = true;
        try
        {
            var r = Address.Trim().Length > 0 ? await Drives.FindAtAsync(Address, _cancel.Token) : await Drives.FindAsync(_cancel.Token);
            foreach (var old in Network.Where(n => !n.Remembered).ToList()) Network.Remove(old);
            // A server found over FTP is listed even when a drive on it is remembered: it leads to choosing a folder, and
            // another folder on the same server is another drive (SPEC.md "The person chooses the folder").
            foreach (var d in r.Drives.Where(d => !Network.Any(n => n.Label == d.Label && !(n.Remembered && d.Kind == DriveKind.Ftp))))
                Network.Add(new DriveChoiceViewModel(d, Detail(d)));
            if (r.Problem != DriveProblem.None) Problem(r.Problem, r.Address);
            else NothingFound = r.Drives.Count == 0;
        }
        catch (OperationCanceledException) { }
        finally { IsSearching = false; }
    }

    [RelayCommand]
    private async Task PickAsync(DriveChoiceViewModel? item)
    {
        if (item is null || IsBusy) return;
        ClearProblem();
        _choice = item.Choice;
        IsBusy = true;
        try
        {
            var r = await Drives.ConnectAsync(item.Choice, null, _cancel.Token);
            await AfterConnectAsync(r);
        }
        catch (OperationCanceledException) { }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void Forget(DriveChoiceViewModel? item)
    {
        if (item?.Choice.RecordId is not { } id || _main.Services.Moves.Drive(id) is not { } r) return;
        Drives.Forget(r, _main.Services.Moves);
        Network.Remove(item);
    }

    private async Task AfterConnectAsync(ConnectResult r)
    {
        if (r.Connection is { } c)
        {
            _connection = c;
            if (_resume is not null) { await StartRunAsync(_resume); return; }
            if (c.ChooseFolderFrom is { } start) { await ChooseFolderAsync(c, start); return; }
            await CheckAsync(c);
            return;
        }
        if (r.Problem == DriveProblem.NeedsSignIn || (r.Problem == DriveProblem.WrongPassword && Step == MoveStep.SignIn))
        {
            SignInTitle = MoveWords.SignInTitle(_choice?.Label ?? "");
            IsFtpSignIn = _choice?.Kind == DriveKind.Ftp;
            SignInError = r.Problem == DriveProblem.WrongPassword ? MoveWords.WrongPassword : "";
            Step = MoveStep.SignIn;
            return;
        }
        Problem(r.Problem, r.Address);
        if (Step == MoveStep.SignIn && r.Problem != DriveProblem.None) { SignInError = ProblemText; return; }
        if (_resume is null) Step = MoveStep.Pick;
    }

    // ------------------------------------------------------------------------------------------ sign in

    [ObservableProperty] public partial string SignInTitle { get; set; } = "";
    [ObservableProperty] public partial bool IsFtpSignIn { get; set; }
    [ObservableProperty] public partial string User { get; set; } = "";
    [ObservableProperty] public partial string Password { get; set; } = "";
    [ObservableProperty] public partial bool Remember { get; set; } = true;
    [ObservableProperty] public partial string SignInError { get; set; } = "";
    public bool HasSignInError => SignInError.Length > 0;
    partial void OnSignInErrorChanged(string value) => OnPropertyChanged(nameof(HasSignInError));

    [RelayCommand]
    private async Task SignInAsync()
    {
        if (_choice is null || IsBusy) return;
        IsBusy = true;
        SignInError = "";
        try
        {
            // A share: Windows' own prompt asks (and keeps the password if asked to). FTP: the fields here.
            var signIn = IsFtpSignIn ? new DriveSignIn(User.Trim(), Password, Remember, false) : new DriveSignIn(null, null, Remember, false);
            await AfterConnectAsync(await Drives.ConnectAsync(_choice, signIn, _cancel.Token));
        }
        catch (OperationCanceledException) { }
        finally
        {
            IsBusy = false;
            Password = "";
        }
    }

    [RelayCommand]
    private async Task GuestAsync()
    {
        if (_choice is null || IsBusy) return;
        IsBusy = true;
        SignInError = "";
        try { await AfterConnectAsync(await Drives.ConnectAsync(_choice, new DriveSignIn(null, null, false, true), _cancel.Token)); }
        catch (OperationCanceledException) { }
        finally { IsBusy = false; }
    }

    // ------------------------------------------------------------------------------------------ choose a folder (FTP)
    // SPEC.md "Reaching the drive" › "The person chooses the folder": after signing in to an FTP server that is not yet
    // remembered. Nothing is written while the person looks around: only New folder makes one, and Use this folder
    // makes ARK Cleanup's folder in the folder chosen (or finds it there) before the usual check. A remembered FTP drive
    // goes straight to the check, and ARK Cleanup never picks a folder by itself.

    public ObservableCollection<string> Folders { get; } = [];
    [ObservableProperty] public partial string FolderTitle { get; set; } = "";
    [ObservableProperty] public partial string FolderWhere { get; set; } = "";
    /// <summary>The folder the screen shows, absolute on the server ("/" at the top).</summary>
    [ObservableProperty] public partial string FolderPath { get; set; } = "/";
    [ObservableProperty] public partial bool CanGoUp { get; set; }
    [ObservableProperty] public partial bool NoFolders { get; set; }
    [ObservableProperty] public partial bool FolderHasArk { get; set; }
    [ObservableProperty] public partial bool IsNewFolder { get; set; }
    [ObservableProperty] public partial string NewFolderName { get; set; } = "";
    [ObservableProperty] public partial string FolderError { get; set; } = "";
    public bool HasFolderError => FolderError.Length > 0;
    partial void OnFolderErrorChanged(string value) => OnPropertyChanged(nameof(HasFolderError));

    private async Task ChooseFolderAsync(DriveConnection c, string start)
    {
        FolderTitle = MoveWords.FolderTitle(c.Choice.Label);
        FolderWhere = MoveWords.FolderWhere(c.Choice.Label, start);
        FolderPath = start;
        Folders.Clear();
        CanGoUp = NoFolders = FolderHasArk = IsNewFolder = false;
        NewFolderName = "";
        FolderError = "";
        Step = MoveStep.Folder;
        await ShowFolderAsync(start);
    }

    /// <summary>Lists <paramref name="path"/> and shows it. On a problem the person stays where they were, told why.</summary>
    private async Task<bool> ShowFolderAsync(string path)
    {
        if (_connection?.Target is not IFtpFolders server) return false;
        try
        {
            var list = await FtpFolderChoice.ListAsync(server, path, _cancel.Token);
            FolderPath = list.Path;
            FolderWhere = MoveWords.FolderWhere(_connection.Choice.Label, list.Path);
            CanGoUp = list.Path != "/";
            Folders.Clear();
            foreach (string name in list.Folders) Folders.Add(name);
            NoFolders = list.Folders.Count == 0;
            FolderHasArk = list.Here;
            FolderError = "";
            return true;
        }
        catch (Exception ex) when (IsDriveError(ex))
        {
            FolderError = FolderProblem(ex);
            return false;
        }
    }

    private static bool IsDriveError(Exception ex) => ex is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException;

    private string FolderProblem(Exception ex) => ex switch
    {
        FtpFolderException f => FtpFolderException.Words(f.Problem, _connection?.Choice.Label ?? ""),
        UnauthorizedAccessException => MoveWords.WrongPassword,
        _ => MoveWords.Advice("stalled"),
    };

    private async Task FolderWorkAsync(Func<Task> work)
    {
        if (IsBusy) return;
        IsBusy = true;
        try { await work(); }
        catch (OperationCanceledException) { }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private Task OpenFolderAsync(string? name)
    {
        // Only names the server listed are offered, and every one of them passed MoveCore.FtpFolder.
        if (name is null || MoveCore.FtpFolder(FolderPath, name) is not { } path) return Task.CompletedTask;
        IsNewFolder = false;
        return FolderWorkAsync(() => ShowFolderAsync(path));
    }

    [RelayCommand]
    private Task UpFolderAsync()
    {
        IsNewFolder = false;
        return FolderWorkAsync(() => ShowFolderAsync(MoveCore.FtpFolder(FolderPath, "..") ?? "/"));
    }

    [RelayCommand]
    private void NewFolder()
    {
        FolderError = "";
        NewFolderName = "";
        IsNewFolder = true;
    }

    [RelayCommand]
    private void CancelNewFolder() => IsNewFolder = false;

    [RelayCommand]
    private Task CreateFolderAsync()
    {
        if (_connection?.Target is not IFtpFolders server || NewFolderName.Trim().Length == 0) return Task.CompletedTask;
        string name = NewFolderName, cwd = FolderPath;
        return FolderWorkAsync(async () =>
        {
            string made;
            try { made = await FtpFolderChoice.MakeAsync(server, cwd, name, _cancel.Token); }
            catch (Exception ex) when (IsDriveError(ex)) { FolderError = FolderProblem(ex); return; }
            if (await ShowFolderAsync(made)) IsNewFolder = false;
        });
    }

    [RelayCommand]
    private Task UseFolderAsync()
    {
        if (_connection is not { } c) return Task.CompletedTask;
        return FolderWorkAsync(async () =>
        {
            FolderError = "";
            DriveConnection used;
            try { used = await DriveService.UseFtpFolderAsync(c, FolderPath, _cancel.Token); }
            catch (Exception ex) when (IsDriveError(ex)) { FolderError = FolderProblem(ex); return; }   // refused: the person stays here
            _connection = used;
            IsNewFolder = false;
            await CheckAsync(used);
        });
    }

    // ------------------------------------------------------------------------------------------ check

    public ObservableCollection<string> CheckLines { get; } = [];
    public ObservableCollection<string> Notes { get; } = [];
    [ObservableProperty] public partial string EstimateText { get; set; } = "";
    [ObservableProperty] public partial bool TooSmall { get; set; }
    [ObservableProperty] public partial string TooSmallText { get; set; } = "";
    [ObservableProperty] public partial bool DeviceFull { get; set; }
    [ObservableProperty] public partial string StartText { get; set; } = "";
    [ObservableProperty] public partial bool CanStart { get; set; }

    private async Task CheckAsync(DriveConnection c)
    {
        Step = MoveStep.Checking;
        CheckLines.Clear();
        CheckLines.Add(MoveWords.Found(c.Choice.Label));
        var t = c.Target;
        var time = _main.Services.Time;
        try
        {
            // A move or Bring everything back: a drive that holds the backup drive's id at another place is refused
            // before anything is written there (SPEC.md "The backup's id at another place"). Only the backup's own
            // choice (setting it up, Change) may take the backup to such a drive.
            if (_purpose != MovePurpose.Backup && await DriveService.HoldsBackupAsync(c, _main.Services.Moves, _cancel.Token) is { } known)
            {
                ProblemTitle = MoveWords.HoldsBackupTitle(c.Choice.Label);
                ProblemText = MoveWords.HoldsBackupText(known.Label);
                await CloseConnectionAsync();
                Step = MoveStep.Pick;
                return;
            }
            var marker = _expect is { Length: > 0 } want && c.Choice.RecordId == want
                ? await DriveFiles.ExpectMarkerAsync(t, want, _cancel.Token)
                : await DriveFiles.EnsureMarkerAsync(t, time, _cancel.Token);
            if (c.User is not null || c.Choice.IsShare) CheckLines.Add(MoveWords.SignedIn);
            long free = await t.FreeBytesAsync(_cancel.Token);
            if (free >= 0) CheckLines.Add(MoveWords.Free(free));
            // Only a move measures the drive: choosing the backup's drive, or the one to bring files back from, does not
            // (as on the Mac); what an earlier move measured is kept.
            SpeedProfile? speed;
            if (_purpose == MovePurpose.Move)
            {
                var probed = await Task.Run(() => DriveFiles.ProbeAsync(t, time, _cancel.Token));
                CheckLines.Add(MoveWords.Speeds(probed.WriteBps, probed.ReadBps));
                speed = probed;
            }
            else speed = _main.Services.Moves.Drive(marker.Id)?.Speed;
            string? fs = t.FileSystem;
            _drive = DriveService.RecordOf(c, marker, speed, fs);
            _main.Services.Moves.SaveDrive(_drive);
            if (_purpose == MovePurpose.Backup) { await ChosenAsync(_drive); return; }
            if (_purpose == MovePurpose.Restore) { await ListRestoreAsync(c); return; }
            Ready(free, fs, c);
        }
        catch (OperationCanceledException) { }
        catch (NotTheDriveException)
        {
            // Nothing was written there and nothing is remembered: the backup keeps its drive.
            ProblemTitle = MoveWords.NotTheDriveTitle(c.Choice.Label);
            ProblemText = MoveWords.NotTheDriveText(c.Choice.Label);
            await CloseConnectionAsync();
            Step = MoveStep.Pick;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException)
        {
            ProblemTitle = "";
            ProblemText = MoveWords.Advice("stalled");
            await CloseConnectionAsync();
            Step = MoveStep.Pick;
        }
    }

    private long _free = -1;
    private string? _fs;

    /// <summary>The backup's drive passed its check: the sheet closes and the backup takes it.</summary>
    private async Task ChosenAsync(DriveRecord drive)
    {
        await CloseConnectionAsync();
        _main.CloseMove(this);
        _chosen?.Invoke(drive);
    }

    private void Ready(long free, string? fs, DriveConnection c)
    {
        _free = free;
        _fs = fs;
        Notes.Clear();
        _fit = MoveCore.FitCheck(free, _files.Select(f => (f.Path, f.Size)), fs);
        if (_fit.TooBig.Count > 0) Notes.Add(MoveWords.TooBigForFat(_fit.TooBig.Count));
        if (_fit.Unknown) Notes.Add(MoveWords.FreeUnknown);
        if (c.Choice.Kind == DriveKind.Ftp && c.Plain) Notes.Add(MoveWords.PlainFtp);
        if (!_main.Services.Policy.AllowPermanentDelete) Notes.Add(MoveWords.RecycledNote);
        var eligible = Eligible();
        TooSmall = !_fit.Unknown && _fit.OverBy > 0;
        TooSmallText = TooSmall ? MoveWords.TooSmall(free, _fit.Needed) : "";
        var (devFree, devTotal) = Drives.DeviceSpace(_main.Services.Folders.UserProfile);
        DeviceFull = devFree >= 0 && MoveCore.DeviceSpaceTight(devFree, devTotal);
        StartText = MoveWords.StartButton(eligible.Count);
        CanStart = eligible.Count > 0 && !TooSmall;
        var speed = _drive?.Speed;
        var e = speed is null ? null : MoveCore.Estimate(eligible.Sum(f => f.Size), eligible.Count, speed.WriteBps, speed.ReadBps, speed.PerFileS);
        EstimateText = e is null ? "" : MoveCore.EtaBefore(e.Low, e.High);
        Step = MoveStep.Ready;
    }

    private List<MoveFile> Eligible() => _fit is null ? _files : _files.Where(f => !_fit.TooBig.Contains(f.Path)).ToList();

    [RelayCommand]
    private void ChooseBiggest()
    {
        if (_fit is null || _connection is null) return;
        var pick = _fit.Pick.ToHashSet(StringComparer.Ordinal);
        _files = _files.Where(f => pick.Contains(f.Path)).ToList();
        Ready(_free, _fs, _connection);
    }

    [RelayCommand]
    private async Task PickAgainAsync()
    {
        await CloseConnectionAsync();
        _main.CloseMove(this);
    }

    [RelayCommand]
    private async Task CleanScrapsAsync()
    {
        await CloseConnectionAsync();
        _main.CloseMove(this);
        _main.OpenTier(Tier.Safe);
    }

    // ------------------------------------------------------------------------------------------ moving

    public ObservableCollection<MoveRowViewModel> Rows { get; } = [];
    public ObservableCollection<string> Advice { get; } = [];
    [ObservableProperty] public partial string MovingTitle { get; set; } = "";
    [ObservableProperty] public partial string EtaText { get; set; } = "";
    [ObservableProperty] public partial string SpeedText { get; set; } = "";
    [ObservableProperty] public partial double ProgressValue { get; set; }
    [ObservableProperty] public partial bool WaitingForDrive { get; set; }
    [ObservableProperty] public partial bool IsPaused { get; set; }
    [ObservableProperty] public partial bool CanCarryOn { get; set; }
    public bool CanPause => IsRunning && !IsPaused;
    partial void OnIsPausedChanged(bool value) => OnPropertyChanged(nameof(CanPause));

    [RelayCommand]
    private async Task StartAsync()
    {
        if (!CanStart || _drive is null || _connection is null) return;
        string profile = _main.Services.Folders.UserProfile;
        var job = MoveEngine.Plan(_drive, Drives.DeviceName, Eligible().Select(f => (f.Path, f.FindingId)), p => DriveFiles.Relative(p, profile),
            _main.Services.Time, recycle: !_main.Services.Policy.AllowPermanentDelete);
        await StartRunAsync(job);
    }

    private void FillRows(MoveJob job)
    {
        Rows.Clear();
        foreach (var f in job.Files)
        {
            var row = new MoveRowViewModel(Path.GetFileName(f.Source), f.Size);
            SetState(row, f.State, f.Size == 0 ? 0 : (int)(f.Offset * 100 / f.Size), f.Reason);
            Rows.Add(row);
        }
    }

    private static void SetState(MoveRowViewModel row, MoveState state, int percent, string? reason)
    {
        row.StateText = state switch
        {
            MoveState.Waiting => MoveWords.StateWaiting,
            MoveState.Copying => MoveWords.StateCopying(percent),
            MoveState.Copied or MoveState.Checking or MoveState.Safe => MoveWords.StateChecking,
            MoveState.Removed or MoveState.Done => MoveWords.StateMoved,
            MoveState.Failed => MoveWords.StateFailed(reason ?? MoveWords.ReasonRejected),
            _ => MoveWords.StateSkipped(reason ?? MoveWords.ReasonRejected),
        };
        row.IsProblem = state is MoveState.Failed or MoveState.Skipped;
        row.IsMoved = state is MoveState.Removed or MoveState.Done;
    }

    private async Task StartRunAsync(MoveJob job)
    {
        var conn = _connection!;
        var drive = _drive ?? _main.Services.Moves.Drive(job.DriveId);
        MovingTitle = MoveWords.MovingTitle(job.DriveLabel);
        if (Rows.Count != job.Files.Count) FillRows(job);
        Step = MoveStep.Moving;
        IsRunning = true;
        IsPaused = false;
        CanCarryOn = false;
        OnPropertyChanged(nameof(CanPause));
        _control = new MoveControl();
        // The engine opens its own connection (and opens it again whenever the drive comes back).
        await conn.Target.DisposeAsync();
        var engine = new MoveEngine(new MoveOptions
        {
            Source = conn.Source, Store = _main.Services.Moves, Remover = Drives.Remover(job.Recycle), Power = Drives.Power, KeepAwake = Drives.KeepAwake,
            Time = _main.Services.Time, LinkMbps = Drives.LinkMbps, Probe = drive?.Speed, Audit = _main.Services.Audit.Write,
        });
        var progress = new Progress<MoveSnapshot>(Show);
        _main.MoveStarted(this, job.Files.Select(f => f.Source));
        MoveSummary? summary = null;
        try { summary = await Task.Run(() => engine.RunAsync(job, _control, progress, _cancel.Token)); }
        catch (OperationCanceledException) { }
        catch (MoveNeedsSignInException)
        {
            // The drive no longer takes the remembered password: the move waits, paused, and asks for it again.
            IsRunning = false;
            _resume = job;
            _choice = drive is null ? _choice : DriveService.ChoiceOf(drive);
            _connection = null;
            IsPaused = true;
            CanCarryOn = true;
            SignInTitle = MoveWords.SignInTitle(job.DriveLabel);
            IsFtpSignIn = _choice?.Kind == DriveKind.Ftp;
            SignInError = MoveWords.WrongPassword;
            Step = MoveStep.SignIn;
            _main.MoveProgress(this);
            return;
        }
        catch (Exception ex)
        {
            ProblemText = ex.Message;
        }
        finally
        {
            IsRunning = false;
            OnPropertyChanged(nameof(CanPause));
        }
        if (summary is not null) Done(summary);
        _main.MoveFinished(this);
    }

    private void Show(MoveSnapshot s)
    {
        for (int i = 0; i < s.Files.Count && i < Rows.Count; i++)
        {
            var f = s.Files[i];
            SetState(Rows[i], f.State, f.Percent, f.Reason);
        }
        EtaText = s.Eta is { } e ? MoveCore.EtaText(e.Low, e.High) : "";
        SpeedText = s.ThroughputBps > 0 ? MoveWords.Speed(s.ThroughputBps) : "";
        ProgressValue = s.BytesTotal == 0 ? 0 : (double)s.BytesDone / s.BytesTotal;
        WaitingForDrive = s.Phase == MovePhase.WaitingForDrive;
        Advice.Clear();
        if (s.Phase == MovePhase.PausedForBattery) Advice.Add(MoveWords.PausedForBattery);
        foreach (var code in s.Advice) Advice.Add(MoveWords.Advice(code));
        _main.MoveProgress(this);
    }

    [RelayCommand]
    private void Pause()
    {
        _control?.Pause();
        IsPaused = true;
        CanCarryOn = true;
    }

    [RelayCommand]
    private async Task CarryOnAsync()
    {
        if (IsRunning)
        {
            _control?.Resume();
            IsPaused = false;
            CanCarryOn = false;
            return;
        }
        if (_resume is null || IsBusy) return;
        // A move from before the app closed: connect to its drive again first.
        var record = _main.Services.Moves.Drive(_resume.DriveId);
        if (record is null) { ProblemText = MoveWords.NotFound; return; }
        _choice = DriveService.ChoiceOf(record);
        _drive = record;
        IsBusy = true;
        try { await AfterConnectAsync(await Drives.ReconnectAsync(record, null, _cancel.Token)); }
        catch (OperationCanceledException) { }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task StopAsync()
    {
        if (IsRunning) { _control?.Stop(); _control?.Resume(); return; }
        if (_resume is null || IsBusy) return;
        // Nothing is running (the app quit mid-move): Stop is what cleans up. Delete the unfinished copies when the
        // drive answers, close the journal either way; the files stay on this PC.
        IsBusy = true;
        IMoveTarget? target = _connection?.Target;
        try
        {
            if (target is null && _main.Services.Moves.Drive(_resume.DriveId) is { } record)
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(_cancel.Token);
                limit.CancelAfter(TimeSpan.FromSeconds(20));
                try { target = (await Drives.ReconnectAsync(record, null, limit.Token)).Connection?.Target; }
                catch (OperationCanceledException) { }
            }
            await MoveEngine.StopUnfinishedAsync(_resume, target, _main.Services.Moves, _cancel.Token);
        }
        finally
        {
            if (target is not null) { try { await target.DisposeAsync(); } catch (Exception) { } }
            _connection = null;
            IsBusy = false;
        }
        _main.CloseMove(this);
        _main.MoveFinished(this);
    }

    // ------------------------------------------------------------------------------------------ done

    public ObservableCollection<string> Stayed { get; } = [];
    [ObservableProperty] public partial string DoneTitle { get; set; } = "";
    [ObservableProperty] public partial string DoneText { get; set; } = "";
    public MoveSummary? Summary { get; private set; }

    private void Done(MoveSummary s)
    {
        Summary = s;
        DoneTitle = MoveWords.DoneTitle(s.Moved);
        DoneText = s.Moved == 0 ? ""
            : s.Recycled ? $"They are in ARK Cleanup › {s.Folder} on {s.Drive}. {MoveWords.RecycledNote}"
            : MoveWords.DoneText(s.BytesFreed, s.Folder, s.Drive);
        Stayed.Clear();
        foreach (var (reason, count) in s.Stayed) Stayed.Add(MoveWords.Stayed(count, reason));
        Step = MoveStep.Done;
    }

    // ------------------------------------------------------------------------------------------ Bring everything back
    // SPEC.md "Bring everything back": every device folder on the drive with a readable index, this PC's first; room
    // first; then the files go back where they were, holding the drive like any other work (RestoreAll.RunHoldingAsync).

    public ObservableCollection<RestoreRowViewModel> RestoreRows { get; } = [];
    [ObservableProperty] public partial string RestoreTitle { get; set; } = "";
    [ObservableProperty] public partial string RestoreText { get; set; } = "";
    [ObservableProperty] public partial string RestoreWarn { get; set; } = "";
    [ObservableProperty] public partial bool IsListing { get; set; }
    [ObservableProperty] public partial bool RestoreEmpty { get; set; }
    /// <summary>A row is another device's folder: where its files go (<see cref="MoveWords.RestoreOther"/>).</summary>
    [ObservableProperty] public partial bool RestoreHasOther { get; set; }
    [ObservableProperty] public partial bool IsRestoring { get; set; }
    [ObservableProperty] public partial bool RestoreEnded { get; set; }
    [ObservableProperty] public partial double RestoreValue { get; set; }
    public RestoreResult? Restored { get; private set; }
    public bool HasRestoreText => RestoreText.Length > 0;
    public bool HasRestoreWarn => RestoreWarn.Length > 0;
    partial void OnRestoreTextChanged(string value) => OnPropertyChanged(nameof(HasRestoreText));
    partial void OnRestoreWarnChanged(string value) => OnPropertyChanged(nameof(HasRestoreWarn));

    private async Task ListRestoreAsync(DriveConnection c)
    {
        RestoreTitle = MoveWords.RestoreTitle(c.Choice.Label);
        RestoreText = MoveWords.RestoreText;
        RestoreWarn = "";
        RestoreRows.Clear();
        RestoreEmpty = RestoreEnded = RestoreHasOther = false;
        IsListing = true;
        Step = MoveStep.Restore;
        try
        {
            string device = Drives.DeviceName;
            var folders = await Task.Run(() => RestoreAll.ListAsync(c.Target, device, _cancel.Token));
            foreach (var f in folders)
                RestoreRows.Add(new RestoreRowViewModel(f, MoveWords.RestoreRow(f.Folder, f.Files.Count, f.Bytes) + (f.Own ? " · " + MoveWords.RestoreOwn : "")));
            RestoreEmpty = folders.Count == 0;
            RestoreHasOther = folders.Any(f => !f.Own);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (IsDriveError(ex)) { RestoreWarn = MoveWords.Advice("stalled"); }
        finally { IsListing = false; }
    }

    [RelayCommand]
    private async Task BringBackAsync(RestoreRowViewModel? row)
    {
        if (row is null || IsRestoring || RestoreEnded || _connection is not { } c || _drive is not { } drive) return;
        var folder = row.Folder;
        string profile = _main.Services.Folders.UserProfile;
        var room = RestoreAll.Check(folder, profile, Drives.DeviceSpace(profile).Free);
        if (!room.Fits) { RestoreWarn = MoveWords.RestoreNoRoom(room.Free, room.Needed); return; }
        RestoreWarn = "";
        RestoreRows.Clear();
        RestoreHasOther = false;
        RestoreValue = 0;
        RestoreText = MoveWords.RestoreProgress(0, folder.Files.Count);
        IsRestoring = true;
        var progress = new Progress<RestoreProgress>(p =>
        {
            if (!IsRestoring) return;
            RestoreText = MoveWords.RestoreProgress(p.Done, p.Total);
            RestoreValue = p.Total == 0 ? 1 : (double)p.Done / p.Total;
        });
        var store = _main.Services.Moves;
        var audit = _main.Services.Audit;
        RestoreResult? r = null;
        try { r = await Task.Run(() => RestoreAll.RunHoldingAsync(c.Target, folder, profile, drive, store, progress, audit.Write, _cancel.Token)); }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (IsDriveError(ex)) { RestoreWarn = MoveWords.Advice("stalled"); }
        finally { IsRestoring = false; }
        Restored = r;
        RestoreEnded = true;
        if (r is null || r.Error.Length > 0)
        {
            RestoreTitle = MoveWords.RestoreNothingBack;
            RestoreText = "";
            if (r is not null) RestoreWarn = r.Error + ".";         // a move or the backup keeps the drive: the busy words
        }
        else
        {
            RestoreTitle = MoveWords.RestoreDone(r.Restored);
            var parts = new List<string>();
            if (r.AlreadyHere > 0) parts.Add(MoveWords.RestoreAlreadyHere(r.AlreadyHere));
            if (r.Failed > 0) parts.Add(MoveWords.RestoreFailed(r.Failed));
            RestoreText = string.Join(' ', parts);
        }
        await CloseConnectionAsync();
        if (_main.Move != this) _main.ShowToast(RestoreText.Length > 0 ? RestoreTitle + ". " + RestoreText : RestoreTitle + ".");
    }

    // ------------------------------------------------------------------------------------------ guide

    public IReadOnlyList<GuideStepViewModel> GuideSteps { get; }
    public bool HasVideo { get; }
    [ObservableProperty] public partial bool ShowVideo { get; set; }

    [RelayCommand]
    private void ShowGuide()
    {
        if (Step != MoveStep.Guide) _beforeGuide = Step;
        Step = MoveStep.Guide;
    }

    [RelayCommand] private void WatchVideo() => ShowVideo = HasVideo;

    [RelayCommand]
    private void Back()
    {
        if (Step == MoveStep.Guide) { ShowVideo = false; Step = _beforeGuide; return; }
        if (Step == MoveStep.SignIn && _resume is not null) { Step = MoveStep.Moving; return; }
        if (IsRestoring) return;
        if (Step is MoveStep.SignIn or MoveStep.Folder or MoveStep.Ready or MoveStep.Restore) { _ = CloseConnectionAsync(); Step = MoveStep.Pick; }
    }

    [RelayCommand]
    private async Task CloseAsync()
    {
        // A move or Bring everything back carries on behind (the restore closes its connection when it ends).
        if (!IsRunning && !IsRestoring) await CloseConnectionAsync();
        _main.CloseMove(this);
    }

    private async Task CloseConnectionAsync()
    {
        var c = _connection;
        _connection = null;
        if (c is not null) { try { await c.Target.DisposeAsync(); } catch (Exception) { } }
    }
}
