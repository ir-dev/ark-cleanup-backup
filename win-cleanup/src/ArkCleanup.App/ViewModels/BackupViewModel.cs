using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ArkCleanup.Moving;

namespace ArkCleanup.App.ViewModels;

/// <summary>A folder the backup always offers to tick (Pictures, Videos, Desktop, Documents, Downloads, Music), or one ticked before.</summary>
public sealed partial class BackupFolderViewModel(BackupViewModel owner, string path, string name) : ObservableObject
{
    public string Path { get; } = path;
    public string Name { get; } = name;
    [ObservableProperty] public partial bool IsOn { get; set; }
    partial void OnIsOnChanged(bool value) => owner.Ticked();
}

/// <summary>A folder of the person's own: "{folder} → {target}", with Change and Remove (SPEC.md "Folders of your own").</summary>
public sealed partial class AddedFolderViewModel(BackupViewModel owner, string path, string shown, string target, bool away) : ObservableObject
{
    public string Path { get; } = path;
    public string Target { get; } = target;
    public string Text { get; } = MoveWords.BackupAddedRow(shown, target);
    /// <summary>Its disk is not plugged in: "Not on this PC just now".</summary>
    public bool Away { get; } = away;
    [ObservableProperty] public partial bool IsOn { get; set; }
    partial void OnIsOnChanged(bool value) => owner.Ticked();
    [RelayCommand] private void Change() => owner.OpenRetarget(this);
    [RelayCommand] private void Remove() => owner.AskRemove(this);
}

/// <summary>A row of Everyone on {drive}: family_line's words, made from a status file on the drive (plain text only).</summary>
public sealed record FamilyLineViewModel(string Text, bool Own, bool Late, bool Unknown);

/// <summary>
/// Back up by itself (move-spec/SPEC.md "The screen in every app"): the answer, the switch and its line, Where, What,
/// When, Back up now · Check my backup · Bring everything back, Everyone on {drive} and Make room by itself, in that
/// order; and the card on the first screen, which shows the same answer. It holds the one <see cref="BackupKeeper"/> for
/// as long as these services are the app's. Every change that turns the backup on or off, or changes "Also on battery"
/// or the drive, keeps the scheduled task in step (the installed and portable editions,
/// <see cref="BackupScheduler.KeepsTask"/>); the Store and organisation MSIX editions keep none and offer a turn every
/// 15 minutes while the app is open instead (<see cref="StartWhileOpen"/>), as does an edition whose task Windows
/// refused. Text that came from a drive (device names, file names, the drive's label) is only ever shown as plain text.
/// </summary>
public sealed partial class BackupViewModel : ObservableObject
{
    /// <summary>How often an edition without a scheduled task offers a turn while the app is open (SPEC.md "When").</summary>
    public static readonly TimeSpan TurnEvery = TimeSpan.FromMinutes(15);
    /// <summary>The first such turn, a little after the app opened.</summary>
    public static readonly TimeSpan FirstTurn = TimeSpan.FromMinutes(2);

    private readonly MainViewModel _main;
    private readonly BackupKeeper _keeper;
    private readonly OwnFolders _own;
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _syncGate = new();
    private Task _sync = Task.CompletedTask;
    private Task _roomTask = Task.CompletedTask;
    private DispatcherTimer? _timer;
    private int _posted;
    private bool _quiet, _running, _rooming, _shut;
    private int _roomVersion, _roomFiles;
    private long _roomBytes;
    private Action? _askYes;
    private string _mapPath = "";
    private bool _mapAdding;

    public BackupViewModel(MainViewModel main)
    {
        _main = main;
        var s = main.Services;
        _keeper = new BackupKeeper(new BackupOptions
        {
            Store = s.Moves, Drives = s.Drives, Profile = s.Folders.UserProfile, Facts = s.Facts, Time = s.Time, Audit = s.Audit.Write,
        }, s.Folders)
        {
            // Times as this PC writes them ("today at 7:42 PM" where its short time has hours 1 to 12).
            Culture = CultureInfo.CurrentCulture, Zone = TimeZoneInfo.Local,
        };
        _own = new OwnFolders(s.Folders, s.Facts);
        UsesTask = BackupScheduler.KeepsTask(s.Edition.Kind) && s.BackupSchedule.Supported;
        _keeper.Changed += OnKeeperChanged;
        Status = _keeper.Status();
        Show();
        Sync();                     // a portable copy that was moved, or a task Windows refused the last time
    }

    /// <summary>The one status (BackupKeeper.Status): backup.json, drives.json and family.json, never the drive.</summary>
    public BackupStatus Status { get; private set; }

    /// <summary>A backup, a check or Make room is working in this app now.</summary>
    public bool Running => _keeper.Running;

    // ------------------------------------------------------------------------------------------ policy

    /// <summary>The organisation's policy leaves the backup on (and Move to a drive with it).</summary>
    public bool Allowed => Status.Allowed;
    /// <summary>Why there is no switch: Move to a drive off, or Back up by itself off.</summary>
    public string PolicyText => _main.Services.Policy.AllowMoveToDrive ? MoveWords.PolicyNoBackup : MoveWords.PolicyNoMove;
    public bool RoomAllowed => Status.Allowed && Status.RoomAllowed;
    /// <summary>Make room is off or the PC report-only: the policy's words in its place.</summary>
    public bool ShowRoomPolicy => Status.Allowed && !Status.RoomAllowed;

    // ------------------------------------------------------------------------------------------ 1. the answer

    public string Headline => Status.Headline;
    public string Sentence => Status.Sentence;
    /// <summary>"" or "Set up backup", "Back up now", "Sign in", "OK".</summary>
    public string Button => Status.Button;
    public bool HasButton => Status.Allowed && Status.Button.Length > 0;
    public bool CanAnswer => !Status.Running;
    /// <summary>The answer's code (off, damaged, act, working, late, first, cannot, waiting, safe).</summary>
    public string Health => Status.Health;
    public bool IsSafe => Status.Health == "safe";
    public bool IsNeutral => Status.Health is "waiting" or "first" or "working";
    public bool IsCaution => Status.Health is "late" or "act" or "cannot";
    public bool IsDamaged => Status.Health == "damaged";
    /// <summary>The card on the first screen: the answer, or the policy's words.</summary>
    public string CardHeadline => Status.Allowed ? Status.Headline : "";
    public string CardSentence => Status.Allowed ? Status.Sentence : PolicyText;

    // ------------------------------------------------------------------------------------------ 2. the switch

    [ObservableProperty] public partial bool IsOn { get; set; }

    partial void OnIsOnChanged(bool value)
    {
        if (_quiet) return;
        if (value && Status.Drive is null)
        {
            // Turned on with no drive chosen: the drive picker first; the switch follows once the drive passed its check.
            Dispatcher.UIThread.Post(Refresh);
            PickDrive(turnOn: true);
            return;
        }
        if (!value && _keeper.Running) _ = _keeper.ShutdownAsync();      // turning it off stops the job (SPEC.md)
        Change(s => s with { On = value });
    }

    // ------------------------------------------------------------------------------------------ 3. Where

    public bool HasDrive => Status.Drive is not null;
    public string DriveText => Status.Drive is { } d ? d.Label : MoveWords.BackupNoDrive;
    public string ChooseText => Status.Drive is null ? MoveWords.BackupChooseDrive : MoveWords.BackupChange;
    public string RunwayText => Status.Runway.Text;
    public bool HasRunway => Status.Runway.Text.Length > 0;
    public bool RunwayTight => Status.Runway.Tight;

    [RelayCommand] private void ChooseDrive() => PickDrive(turnOn: false);

    /// <summary>The same picker, check and sign-in as Move to a drive; once the drive passed its check it is the backup's.</summary>
    private void PickDrive(bool turnOn) =>
        _main.OpenDrivePicker(MovePurpose.Backup, drive => Change(s => turnOn ? s with { DriveId = drive.Id, On = true } : s with { DriveId = drive.Id }));

    // ------------------------------------------------------------------------------------------ 4. What

    [ObservableProperty] public partial bool IsMemories { get; set; }
    [ObservableProperty] public partial bool IsAll { get; set; }
    partial void OnIsMemoriesChanged(bool value) { if (value && !_quiet) Change(s => s with { Kinds = "memories" }); }
    partial void OnIsAllChanged(bool value) { if (value && !_quiet) Change(s => s with { Kinds = "all" }); }

    public ObservableCollection<BackupFolderViewModel> Folders { get; } = [];
    public ObservableCollection<AddedFolderViewModel> Added { get; } = [];
    public bool KindsHint => Status.KindsHint;

    [ObservableProperty] public partial bool IsChoosing { get; set; }
    partial void OnIsChoosingChanged(bool value) => OnPropertyChanged(nameof(AddFolderText));
    public string AddFolderText => IsChoosing ? MoveWords.BackupChoosing : MoveWords.BackupAddFolder;

    /// <summary>A tick changed: at least one folder stays ticked.</summary>
    internal void Ticked()
    {
        if (_quiet) return;
        var ticked = Folders.Where(f => f.IsOn).Select(f => f.Path).Concat(Added.Where(a => a.IsOn).Select(a => a.Path)).ToList();
        if (ticked.Count == 0)
        {
            _main.ShowToast(MoveWords.BackupKeepOne);
            Dispatcher.UIThread.Post(Refresh);
            return;
        }
        Change(s => s with { Folders = ticked });
    }

    /// <summary>Add a folder…: Windows' own folder picker, then the sheet that names its folder on the drive.</summary>
    [RelayCommand]
    private async Task AddFolderAsync()
    {
        if (IsChoosing || _main.PickFolder is not { } pick) return;
        IsChoosing = true;
        string? path;
        try { path = await pick(MoveWords.BackupChoosePrompt); }
        finally { IsChoosing = false; }
        if (string.IsNullOrEmpty(path)) return;
        string code = _own.Check(path, _keeper.Settings(), DriveRoot());
        if (code.Length > 0) { _main.ShowToast(MoveWords.BackupFolderRefused(code, Status.Drive?.Label)); return; }
        OpenMap(adding: true, path, _own.DefaultTarget(path));
    }

    internal void OpenRetarget(AddedFolderViewModel folder) => OpenMap(adding: false, folder.Path, folder.Target);

    internal void AskRemove(AddedFolderViewModel folder) =>
        Ask(MoveWords.BackupRemoveAsk(_main.Services.Display(folder.Path), Status.Drive?.Label), MoveWords.BackupRemoveFolder,
            () => Change(s => OwnFolders.Remove(s, folder.Path)));

    private string? DriveRoot() => OwnFolders.DriveRoot(Status.Drive, _main.Services.Drives.Cloud);

    // ------------------------------------------------------------------------------------------ the folder on the drive (a sheet)

    [ObservableProperty] public partial bool IsMapOpen { get; set; }
    [ObservableProperty] public partial string MapTitle { get; set; } = "";
    [ObservableProperty] public partial string MapFolder { get; set; } = "";
    [ObservableProperty] public partial string MapTarget { get; set; } = "";
    [ObservableProperty] public partial string MapWarn { get; set; } = "";
    public string MapField => MoveWords.BackupMapField(Status.Drive?.Label);
    public string MapWhere => MoveWords.BackupMapWhere(Status.Drive?.Label, Status.DeviceFolder, MapTarget);
    public string MapNote => _mapAdding ? "" : MoveWords.BackupRetargetNote(Status.Drive?.Label);
    public bool HasMapNote => MapNote.Length > 0;
    public bool HasMapWarn => MapWarn.Length > 0;
    /// <summary>Adding: "Add and back up now" ("Add" while no drive is chosen); another folder on the drive: "Save".</summary>
    public string MapGoText => !_mapAdding ? MoveWords.Save : Status.Drive is not null ? MoveWords.BackupMapGo : MoveWords.BackupMapAdd;

    partial void OnMapTargetChanged(string value)
    {
        OnPropertyChanged(nameof(MapWhere));
        MapWarn = "";
    }

    partial void OnMapWarnChanged(string value) => OnPropertyChanged(nameof(HasMapWarn));

    private void OpenMap(bool adding, string path, string target)
    {
        (_mapAdding, _mapPath) = (adding, path);
        MapTitle = adding ? MoveWords.BackupMapTitle : MoveWords.BackupRetargetTitle;
        MapFolder = _main.Services.Display(path);
        MapTarget = target;
        MapWarn = "";
        foreach (string p in new[] { nameof(MapField), nameof(MapWhere), nameof(MapNote), nameof(HasMapNote), nameof(MapGoText) }) OnPropertyChanged(p);
        IsMapOpen = true;
    }

    [RelayCommand]
    private void MapGo()
    {
        bool adding = _mapAdding;
        string path = _mapPath, target = MapTarget;
        string? root = DriveRoot();
        OwnFolderResult answer = new(null, "not_added");
        _keeper.Configure(s =>
        {
            answer = adding ? _own.Add(s, path, target, root) : _own.Retarget(s, path, target);
            return answer.Settings ?? s;
        });
        if (!answer.Ok)
        {
            MapWarn = answer.Text(Status.Drive?.Label);
            return;
        }
        IsMapOpen = false;
        Refresh();
        if (adding && Status.Drive is not null) BackUpNow();          // "Add and back up now"
    }

    [RelayCommand] private void MapCancel() => IsMapOpen = false;

    // ------------------------------------------------------------------------------------------ 5. When

    [ObservableProperty] public partial bool OnBattery { get; set; }
    partial void OnOnBatteryChanged(bool value) { if (!_quiet) Change(s => s with { OnBattery = value }); }

    /// <summary>The installed and portable editions keep a scheduled task (and this one is not the sample PC's).</summary>
    public bool UsesTask { get; }
    /// <summary>Windows refused the scheduled task: the app backs up while it is open instead.</summary>
    [ObservableProperty] public partial bool TaskRefused { get; set; }

    partial void OnTaskRefusedChanged(bool value)
    {
        foreach (string p in new[] { nameof(WhileOpen), nameof(WhileOpenText), nameof(HasWhileOpen) }) OnPropertyChanged(p);
    }

    /// <summary>This edition offers a turn while the app is open: no scheduled task, or one Windows refused. Never the sample PC.</summary>
    public bool WhileOpen => !_main.Services.IsSample && (!UsesTask || TaskRefused);
    public string WhileOpenText => !Status.Allowed || !WhileOpen ? "" : TaskRefused ? MoveWords.BackupNoTask : MoveWords.BackupWhileOpen;
    public bool HasWhileOpen => WhileOpenText.Length > 0;

    // ------------------------------------------------------------------------------------------ 6. the buttons

    /// <summary>"Back up now", or "Backing up…" while a backup runs.</summary>
    public string NowText => Status.Running && Status.Job == "backup" ? MoveWords.BackupNowRunning : MoveWords.BackupNow;
    public bool CanNow => Status.Drive is not null && !Status.Running;

    /// <summary>While a check runs and the answer does not already say so, "Checking: {done} of {n}"; then what it found.</summary>
    public string CheckText => Status.Checking is { Total: > 0 } c ? (Status.Health == "working" ? "" : MoveWords.CheckRunning(c.Done, c.Total)) : Status.CheckLine;
    public bool HasCheckText => CheckText.Length > 0;
    public bool CheckBad => Status.Checking is null && Status.CheckBad;

    [RelayCommand]
    private void BackUpNow()
    {
        if (_keeper.StartBackup(byHand: true)) _running = true;
        Refresh();
    }

    [RelayCommand]
    private void Check()
    {
        if (_keeper.StartCheck()) _running = true;
        else _main.ShowToast(MoveWords.CheckFailed(MoveWords.BusyWithBackup));
        Refresh();
    }

    [RelayCommand] private void BringBack() => _main.OpenDrivePicker(MovePurpose.Restore, null);

    // ------------------------------------------------------------------------------------------ 7. Everyone on the drive

    public ObservableCollection<FamilyLineViewModel> FamilyRows { get; } = [];
    public bool HasFamily => Status.Family.Count > 0;
    public string FamilyTitle => Status.FamilyTitle;
    public string FamilyNote => Status.FamilyNote;

    // ------------------------------------------------------------------------------------------ 8. Make room by itself

    [ObservableProperty] public partial bool RuleNever { get; set; }
    [ObservableProperty] public partial bool RuleAge { get; set; }
    [ObservableProperty] public partial bool RuleTight { get; set; }
    [ObservableProperty] public partial bool RuleMoved { get; set; }
    partial void OnRuleNeverChanged(bool value) => Rule(value, "never");
    partial void OnRuleAgeChanged(bool value) => Rule(value, "age");
    partial void OnRuleTightChanged(bool value) => Rule(value, "tight");
    partial void OnRuleMovedChanged(bool value) => Rule(value, "moved");

    private void Rule(bool value, string room)
    {
        if (value && !_quiet) Change(s => s with { Room = room });
    }

    public bool HasRoomNow => RoomAllowed && Status.Drive is not null && _roomFiles > 0;
    public string RoomNowText => MoveWords.RoomNowButton(_roomBytes);
    public bool CanRoomNow => !Status.Running;

    /// <summary>Make room now: asks once, then removes in the background and says what it did.</summary>
    [RelayCommand]
    private void RoomNow()
    {
        if (!HasRoomNow || Status.Running) return;
        Ask(MoveWords.RoomNowAsk(_roomFiles, _roomBytes, Status.Drive?.Label), MoveWords.RoomNow, () =>
        {
            if (!_keeper.StartRoom())
            {
                _main.ShowToast(MoveWords.RoomNowFailed(MoveWords.BusyWithBackup));
                return;
            }
            (_running, _rooming) = (true, true);
            Refresh();
        });
    }

    // ------------------------------------------------------------------------------------------ asking once

    [ObservableProperty] public partial bool IsAsking { get; set; }
    [ObservableProperty] public partial string AskText { get; set; } = "";
    [ObservableProperty] public partial string AskYesText { get; set; } = "";

    private void Ask(string text, string yes, Action then)
    {
        (AskText, AskYesText, _askYes) = (text, yes, then);
        IsAsking = true;
    }

    [RelayCommand]
    private void AskYes()
    {
        var then = _askYes;
        _askYes = null;
        IsAsking = false;
        then?.Invoke();
    }

    [RelayCommand]
    private void AskNo()
    {
        _askYes = null;
        IsAsking = false;
    }

    // ------------------------------------------------------------------------------------------ the answer's button

    /// <summary>SPEC.md "The answer's buttons": Set up backup, Back up now, Sign in, OK.</summary>
    [RelayCommand]
    private void Answer()
    {
        var st = Status;
        switch (st.Button)
        {
            case MoveWords.SetUpBackup:
                if (st.Drive is not null) Change(s => s with { On = true });    // a drive is chosen: it was only switched off
                else PickDrive(turnOn: true);                                   // that one choice is the whole set-up
                break;
            case MoveWords.BackupNow:
                BackUpNow();
                break;
            case MoveWords.SignIn:
                if (st.Drive is { } drive)
                    _main.OpenSignIn(drive, signed =>
                    {
                        Change(s => s with { DriveId = signed.Id });
                        BackUpNow();
                    });
                break;
            case MoveWords.Ok:
                _keeper.Acknowledge();
                Refresh();
                break;
        }
    }

    // ------------------------------------------------------------------------------------------ changes, and the background

    /// <summary>
    /// Saves what the person changed (<see cref="BackupKeeper.Configure"/>, which refuses what its rules refuse). Turning
    /// it on, or choosing another drive while it is on, starts a run at once under the usual conditions (SPEC.md "Turning
    /// it on"); the switch, "Also on battery" and the drive keep the scheduled task in step.
    /// </summary>
    private void Change(Func<BackupSettings, BackupSettings> change)
    {
        var was = _keeper.Settings();
        var saved = _keeper.Configure(change);
        if (saved is not null)
        {
            bool otherDrive = !string.Equals(was.DriveId, saved.DriveId, StringComparison.Ordinal);
            if (saved.On && (!was.On || otherDrive) && _keeper.StartBackup(byHand: false)) _running = true;
            if (saved.On != was.On || saved.OnBattery != was.OnBattery || otherDrive) Sync();
            if (otherDrive) SetRoom(0, 0);
        }
        Refresh();
        if (saved is not null && !_keeper.Running) RefreshRoomSize();
    }

    /// <summary>The scheduled task follows backup.json and the policy (<see cref="BackupScheduler.Sync"/>), on a worker thread, one change after another.</summary>
    private void Sync()
    {
        if (!UsesTask) return;
        var s = _main.Services;
        lock (_syncGate)
        {
            _sync = _sync.ContinueWith(_ =>
            {
                bool? done;
                try { done = BackupScheduler.Sync(s.Moves, s.BackupSchedule, s.Policy, s.Exe); }
                catch (Exception) { done = false; }
                // Registered or removed: refused when Windows said no. Nothing to do: as it was, unless no task is wanted.
                bool refused;
                if (done is { } ok) refused = !ok;
                else if (!BackupScheduler.Wanted(s.Moves.Backup(), s.Policy)) refused = false;
                else return;
                Dispatcher.UIThread.Post(() => TaskRefused = refused);
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    /// <summary>
    /// The editions without a scheduled task (and one Windows refused): a turn every 15 minutes while the app is open,
    /// the first after 2. Never on the sample PC. <see cref="ShutdownAsync"/> stops it.
    /// </summary>
    public void StartWhileOpen()
    {
        if (_main.Services.IsSample || _timer is not null || _shut) return;
        _timer = new DispatcherTimer { Interval = TurnEvery };
        _timer.Tick += (_, _) => Turn();
        _timer.Start();
        DispatcherTimer.RunOnce(() => Turn(), FirstTurn);
    }

    /// <summary>One turn while the app is open: only when the backup is due (auto_due) and nothing is working here. The run asks auto_may_run itself.</summary>
    internal bool Turn()
    {
        if (_shut || !WhileOpen || !Status.Allowed || _keeper.Running) return false;
        if (!BackupRunner.IsDue(_main.Services.Moves, _main.Services.Time) || !_keeper.StartBackup(byHand: false)) return false;
        _running = true;
        Refresh();
        return true;
    }

    /// <summary>The app is closing, or other services take over (the sample PC): the turns stop, and a job stops where it is (a backup's journal stays).</summary>
    public async Task ShutdownAsync()
    {
        _shut = true;
        _timer?.Stop();
        _timer = null;
        _keeper.Changed -= OnKeeperChanged;
        Task sync;
        lock (_syncGate) sync = _sync;
        // Nothing after this touches the screen: no need to come back to the UI thread (the window may be waiting on it).
        await _stop.CancelAsync().ConfigureAwait(false);
        await _keeper.ShutdownAsync().ConfigureAwait(false);
        await sync.ConfigureAwait(false);
    }

    // ------------------------------------------------------------------------------------------ showing it

    /// <summary>The screen was opened: everything is read again, and what Make room now would free.</summary>
    public void Shown()
    {
        Refresh();
        RefreshRoomSize();
    }

    /// <summary>Reads the one status again and shows it.</summary>
    public void Refresh()
    {
        Status = _keeper.Status();
        Show();
    }

    // The keeper says so on a worker thread, many times a second while copying: one refresh at a time on the UI thread.
    private void OnKeeperChanged()
    {
        if (Interlocked.Exchange(ref _posted, 1) == 1) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _posted, 0);
            if (!_shut) Refresh();
        }, DispatcherPriority.Background);
    }

    private void Show()
    {
        var st = Status;
        var s = st.Settings;
        _quiet = true;
        try
        {
            IsOn = s.On;
            IsAll = s.Kinds == "all";
            IsMemories = !IsAll;
            OnBattery = s.OnBattery;
            RuleAge = s.Room == "age";
            RuleTight = s.Room == "tight";
            RuleMoved = s.Room == "moved";
            RuleNever = !(RuleAge || RuleTight || RuleMoved);
            ShowFolders(s);
        }
        finally { _quiet = false; }
        ShowFamily(st);

        bool ended = _running && !st.Running;
        _running = st.Running;
        if (_rooming && !st.Running && st.Made is { } made)
        {
            // Make room now has finished: say what it did (its result, nothing removed, or why it could not run).
            _rooming = false;
            string line = st.MadeLine;
            if (made.Removed > 0 && made.Recycled) line += " " + MoveWords.RecycledNote;
            if (line.Length > 0) _main.ShowToast(line);
        }
        foreach (string p in Derived) OnPropertyChanged(p);
        if (ended) JobEnded();
    }

    // Everything worked out from Status, told to the bindings after each refresh.
    private static readonly string[] Derived =
    [
        nameof(Status), nameof(Running), nameof(Allowed), nameof(PolicyText), nameof(RoomAllowed), nameof(ShowRoomPolicy), nameof(Headline), nameof(Sentence),
        nameof(Button), nameof(HasButton), nameof(CanAnswer), nameof(Health), nameof(IsSafe), nameof(IsNeutral), nameof(IsCaution), nameof(IsDamaged),
        nameof(CardHeadline), nameof(CardSentence), nameof(HasDrive), nameof(DriveText), nameof(ChooseText), nameof(RunwayText), nameof(HasRunway),
        nameof(RunwayTight), nameof(KindsHint), nameof(MapField), nameof(MapWhere), nameof(MapNote), nameof(HasMapNote), nameof(MapGoText), nameof(WhileOpen),
        nameof(WhileOpenText), nameof(HasWhileOpen), nameof(NowText), nameof(CanNow), nameof(CheckText), nameof(HasCheckText), nameof(CheckBad),
        nameof(HasFamily), nameof(FamilyTitle), nameof(FamilyNote), nameof(HasRoomNow), nameof(RoomNowText), nameof(CanRoomNow),
    ];

    private void JobEnded()
    {
        _main.DropGone();           // Make room (by hand or after a run) removed files: the lists and the drive line follow
        RefreshRoomSize();
    }

    private void ShowFolders(BackupSettings s)
    {
        var usual = _own.Usual();
        var rows = usual.Select(p => (Path: p, Name: Path.GetFileName(Path.TrimEndingDirectorySeparator(p))))
            .Concat(s.Folders.Where(f => !usual.Any(u => Same(u, f)) && !s.Added.Any(a => Same(a.Path, f))).Select(f => (Path: f, Name: _main.Services.Display(f))))
            .ToList();
        if (!rows.Select(r => r.Path).SequenceEqual(Folders.Select(f => f.Path), StringComparer.OrdinalIgnoreCase))
        {
            Folders.Clear();
            foreach (var (path, name) in rows) Folders.Add(new BackupFolderViewModel(this, path, name));
        }
        foreach (var f in Folders) f.IsOn = s.Folders.Any(x => Same(x, f.Path));

        if (!s.Added.Select(a => (a.Path, a.Target)).SequenceEqual(Added.Select(a => (a.Path, a.Target))))
        {
            Added.Clear();
            foreach (var a in s.Added) Added.Add(new AddedFolderViewModel(this, a.Path, _main.Services.Display(a.Path), a.Target, !Here(a.Path)));
        }
        foreach (var a in Added) a.IsOn = s.Folders.Any(x => Same(x, a.Path));
    }

    private void ShowFamily(BackupStatus st)
    {
        var rows = st.Family.Select(r => new FamilyLineViewModel(r.Line.Length > 0 ? r.Line : r.Folder, r.Own, r.LastOk > 0 && r.Late, r.LastOk == 0)).ToList();
        if (rows.SequenceEqual(FamilyRows)) return;
        FamilyRows.Clear();
        foreach (var r in rows) FamilyRows.Add(r);
    }

    private static bool Same(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    private static bool Here(string path)
    {
        try { return Directory.Exists(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    // ------------------------------------------------------------------------------------------ what Make room now would free

    private void RefreshRoomSize()
    {
        if (_shut) return;
        int version = ++_roomVersion;
        var st = Status;
        if (!st.Allowed || !st.RoomAllowed || st.Drive is null) { SetRoom(0, 0); return; }
        if (st.Running) return;                   // asked again when the job has ended
        _roomTask = SizeAsync(version);
    }

    private async Task SizeAsync(int version)
    {
        var ct = _stop.Token;
        (int Files, long Bytes)? size = null;
        try { size = await Task.Run(() => _keeper.RoomSizeAsync(ct), ct); }
        catch (Exception) { }                     // the drive is not there just now: nothing to offer
        if (version != _roomVersion || _shut) return;
        SetRoom(size?.Files ?? 0, size?.Bytes ?? 0);
    }

    private void SetRoom(int files, long bytes)
    {
        (_roomFiles, _roomBytes) = (files, bytes);
        OnPropertyChanged(nameof(HasRoomNow));
        OnPropertyChanged(nameof(RoomNowText));
    }

    /// <summary>Tests: waits until no job, task registration or size reading is under way here, then shows the result.</summary>
    internal async Task SettleAsync()
    {
        for (int round = 0; round < 20; round++)
        {
            await _keeper.WhenIdleAsync();
            Refresh();
            Task sync, room = _roomTask;
            lock (_syncGate) sync = _sync;
            await sync;
            await room;
            if (!_keeper.Running && room == _roomTask) break;
        }
        Refresh();
    }
}
