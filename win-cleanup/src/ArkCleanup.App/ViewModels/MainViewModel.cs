using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ArkCleanup.Actions;
using ArkCleanup.App.Services;
using ArkCleanup.Catalogue;
using ArkCleanup.Model;
using ArkCleanup.Moving;
using ArkCleanup.Platform;
using ArkCleanup.Reporting;
using ArkCleanup.Scanning;
using ArkCleanup.Settings;

namespace ArkCleanup.App.ViewModels;

public enum Page { Clean, Tier, System, Apps, Insights, Settings, Backup }

/// <summary>The whole app: navigation, the scan, the Clean page and the confirmation sheet.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private CancellationTokenSource? _scanCancel;

    public MainViewModel(AppServices services)
    {
        Services = services;
        Cards = [new TierCardViewModel(this, Tier.Safe), new TierCardViewModel(this, Tier.Restorable), new TierCardViewModel(this, Tier.Review)];
        System = new SystemPageViewModel(this);
        Apps = new AppsPageViewModel(this);
        Insights = new InsightsPageViewModel(this);
        Settings = new SettingsPageViewModel(this);
        ApplyServices();
    }

    public AppServices Services { get; private set; }
    public ObservableCollection<TierCardViewModel> Cards { get; }
    public SystemPageViewModel System { get; }
    public AppsPageViewModel Apps { get; }
    public InsightsPageViewModel Insights { get; }
    public SettingsPageViewModel Settings { get; }
    public ScanResult? Result { get; private set; }
    public UserSettings UserSettings { get; private set; } = new();

    /// <summary>Set by the window: clipboard and folder picker live on the top-level window.</summary>
    public Func<string, Task>? CopyToClipboard { get; set; }
    /// <summary>Windows' own folder picker, with its title; null when the person closed it.</summary>
    public Func<string, Task<string?>>? PickFolder { get; set; }
    /// <summary>Set by the app: applies the theme setting.</summary>
    public Action<ThemeChoice>? ApplyTheme { get; set; }

    [ObservableProperty] public partial Page CurrentPage { get; set; } = Page.Clean;
    [ObservableProperty] public partial object? CurrentContent { get; set; }
    [ObservableProperty] public partial TierListViewModel? OpenList { get; set; }
    [ObservableProperty] public partial ConfirmViewModel? Sheet { get; set; }
    /// <summary>The "Move to a drive" sheet, when it is open.</summary>
    [ObservableProperty] public partial MoveViewModel? Move { get; set; }
    /// <summary>A move to a drive is running (or did not finish): the banner offers to open it.</summary>
    [ObservableProperty] public partial bool HasMoveBanner { get; set; }
    [ObservableProperty] public partial string MoveBannerText { get; set; } = "";
    [ObservableProperty] public partial string MoveBannerButton { get; set; } = "";

    [ObservableProperty] public partial bool IsScanning { get; set; }
    [ObservableProperty] public partial bool HasResult { get; set; }
    [ObservableProperty] public partial string ScanPhase { get; set; } = "";
    [ObservableProperty] public partial string ScanCount { get; set; } = "";
    [ObservableProperty] public partial double UsedFraction { get; set; }
    [ObservableProperty] public partial string RingText { get; set; } = "";
    [ObservableProperty] public partial string DriveLine { get; set; } = "";
    [ObservableProperty] public partial string Headline { get; set; } = "Find out what fills this PC";
    [ObservableProperty] public partial string SubHeadline { get; set; } = "ARK Cleanup looks through your apps' temporary files, downloads, developer tools and Windows itself, explains every item in plain words, and removes only what you pick.";
    [ObservableProperty] public partial string Toast { get; set; } = "";
    [ObservableProperty] public partial bool HasToast { get; set; }
    [ObservableProperty] public partial string HiddenNote { get; set; } = "";

    public bool IsSample => Services.IsSample;
    public bool CanTrySample => !Services.IsSample;
    /// <summary>On Windows, the sample can be left for the real PC (elsewhere the sample is all there is).</summary>
    public bool CanGoBackToPc => Services.IsSample && OperatingSystem.IsWindows() && !Program.SampleRequested;
    public bool ShowStart => !HasResult && !IsScanning;

    partial void OnHasResultChanged(bool value) => OnPropertyChanged(nameof(ShowStart));
    partial void OnIsScanningChanged(bool value) => OnPropertyChanged(nameof(ShowStart));
    public string EditionLabel => Services.Edition.Label;
    public bool IsManaged => Services.Policy.Managed;
    public string ManagedText => Services.Policy.ReportOnly
        ? "Managed by your organisation: ARK Cleanup shows what could go, but removing is turned off on this PC."
        : "Some settings are managed by your organisation.";
    public bool IsReportOnly => Services.Policy.ReportOnly;
    public bool IsClean => CurrentPage is Page.Clean or Page.Tier;
    public bool IsCleanCards => CurrentPage == Page.Clean;
    public bool IsTier => CurrentPage == Page.Tier;
    public bool IsSystem => CurrentPage == Page.System;
    public bool IsApps => CurrentPage == Page.Apps;
    public bool IsInsights => CurrentPage == Page.Insights;
    public bool IsSettings => CurrentPage == Page.Settings;
    public bool IsBackup => CurrentPage == Page.Backup;

    private BackupViewModel? _backup;
    private bool _whileOpen;
    /// <summary>Back up by itself: its screen, and the card on the first screen (one for as long as these services are the app's).</summary>
    public BackupViewModel Backup => _backup!;
    public bool ShowSelectionBar => CurrentPage == Page.Tier && OpenList is { HasSelection: true } && Sheet is null && Move is null;
    /// <summary>"Move to a drive" is offered (policy allows it, the PC is not report-only).</summary>
    public bool CanMove => Services.CanMove;
    public bool CanMoveSelected => CanMove && OpenList is not null && MovableFiles(OpenList.Selected()).Count > 0;

    partial void OnCurrentPageChanged(Page value)
    {
        CurrentContent = value switch
        {
            Page.Tier => OpenList,
            Page.System => System,
            Page.Apps => Apps,
            Page.Insights => Insights,
            Page.Settings => Settings,
            Page.Backup => Backup,
            _ => this,
        };
        foreach (var p in new[] { nameof(IsClean), nameof(IsCleanCards), nameof(IsTier), nameof(IsSystem), nameof(IsApps), nameof(IsInsights), nameof(IsSettings), nameof(IsBackup), nameof(ShowSelectionBar) })
            OnPropertyChanged(p);
        if (value == Page.Settings) Settings.Load();
        if (value == Page.Backup) Backup.Shown();
    }

    partial void OnSheetChanged(ConfirmViewModel? value) => OnPropertyChanged(nameof(ShowSelectionBar));
    partial void OnMoveChanged(MoveViewModel? value) { OnPropertyChanged(nameof(ShowSelectionBar)); UpdateMoveBanner(); }

    internal void SelectionChanged() { OnPropertyChanged(nameof(ShowSelectionBar)); OnPropertyChanged(nameof(CanMoveSelected)); }

    private void ApplyServices()
    {
        UserSettings = Services.Settings.Load();
        CurrentContent = this;
        foreach (var p in new[] { nameof(IsSample), nameof(CanTrySample), nameof(CanGoBackToPc), nameof(EditionLabel), nameof(IsManaged), nameof(ManagedText), nameof(IsReportOnly), nameof(CanMove) }) OnPropertyChanged(p);
        UpdateDrive(Services.Inspector.Volumes());
        _activeMove = null;
        UpdateMoveBanner();
        // The backup belongs to these services: the old one's turns and job stop (its journal stays).
        var old = _backup;
        _backup = new BackupViewModel(this);
        if (old is not null) _ = old.ShutdownAsync();
        OnPropertyChanged(nameof(Backup));
        if (_whileOpen) _backup.StartWhileOpen();
    }

    // ------------------------------------------------------------------ navigation

    [RelayCommand] private void ShowClean() { OpenList = null; CurrentPage = Page.Clean; }
    [RelayCommand] private void ShowSystem() => CurrentPage = Page.System;
    [RelayCommand] private void ShowApps() => CurrentPage = Page.Apps;
    [RelayCommand] private void ShowInsights() => CurrentPage = Page.Insights;
    [RelayCommand] private void ShowSettings() => CurrentPage = Page.Settings;
    [RelayCommand] private void ShowBackup() => CurrentPage = Page.Backup;

    public void OpenTier(Tier tier)
    {
        if (Result is null) return;
        OpenList = new TierListViewModel(this, tier, Result);
        CurrentPage = Page.Tier;
        CurrentContent = OpenList;
    }

    // ------------------------------------------------------------------ scanning

    [RelayCommand]
    public async Task ScanAsync()
    {
        if (IsScanning) return;
        IsScanning = true;
        Sheet = null;
        ScanPhase = "Starting…";
        ScanCount = "";
        _scanCancel = new CancellationTokenSource();
        var options = UserSettings.ToOptions().WithPolicy(Services.Policy);
        var scanner = new Scanner(Services.Folders, Services.Facts, Services.Processes(), Services.Inspector, Services.Time);
        var progress = new Progress<ScanProgress>(p =>
        {
            ScanPhase = p.Phase + "…";
            ScanCount = $"{p.Findings:N0} items · {Format.Bytes(p.Bytes)} so far";
        });
        try
        {
            var token = _scanCancel.Token;
            var result = await Task.Run(() => scanner.Scan(options, progress, token), token);
            Apply(result);
        }
        catch (OperationCanceledException) { ScanPhase = ""; }
        catch (Exception ex) { ShowToast("The scan stopped: " + ex.Message); }
        finally { IsScanning = false; }
    }

    [RelayCommand]
    private void StopScan() => _scanCancel?.Cancel();

    internal void Apply(ScanResult result)
    {
        if (_movingPaths.Count > 0)
        {
            var held = result.Findings.Where(f => f.Paths.Any(p => _movingPaths.Contains(p.Path))).ToList();
            foreach (var h in held) if (!_heldBack.Exists(x => x.Id == h.Id)) _heldBack.Add(h);
            if (held.Count > 0) result = result with { Findings = result.Findings.Except(held).ToList() };
        }
        Result = result;
        HasResult = true;
        UpdateDrive(result.Volumes);
        long total = 0;
        foreach (var card in Cards)
        {
            var items = result.Findings.Where(f => f.Tier == card.Tier && f.Kind == FindingKind.Files).ToList();
            long bytes = items.Sum(f => f.Bytes);
            total += bytes;
            card.SizeText = Format.Bytes(bytes);
            card.CountText = items.Count == 0 ? "Nothing found" : $"{items.Count:N0} {(items.Count == 1 ? "item" : "items")} from {items.Select(i => i.Owner).Distinct(StringComparer.Ordinal).Count():N0} {(items.Select(i => i.Owner).Distinct(StringComparer.Ordinal).Count() == 1 ? "app or folder" : "apps and folders")}";
            card.HasItems = items.Count > 0;
        }
        long system = result.Findings.Where(f => f.Kind == FindingKind.System).Sum(f => f.Bytes);
        Headline = total > 0 ? $"You could free up to {Format.Bytes(total)}" : "Nothing worth removing was found";
        SubHeadline = system > 0
            ? $"Plus {Format.Bytes(system)} in Windows' own files on the Windows page. Every item says what it is and what happens after."
            : "Every item says what it is, whose it is, and what happens after it goes.";
        HiddenNote = UserSettings.HiddenIds.Count > 0 ? $"{UserSettings.HiddenIds.Count} item{(UserSettings.HiddenIds.Count == 1 ? "" : "s")} you hid {(UserSettings.HiddenIds.Count == 1 ? "is" : "are")} not shown." : "";
        System.Load(result);
        Apps.Load(result);
        Insights.Load(result);
        if (CurrentPage == Page.Tier && OpenList is not null) OpenTier(OpenList.Tier);
    }

    private void UpdateDrive(IReadOnlyList<VolumeInfo> volumes)
    {
        var v = volumes.FirstOrDefault(x => x.IsSystem) ?? (volumes.Count > 0 ? volumes[0] : null);
        if (v is null) { DriveLine = ""; return; }
        UsedFraction = v.UsedFraction;
        RingText = $"{v.UsedFraction:P0}";
        DriveLine = $"{v.Name} · {Format.Bytes(v.UsedBytes)} of {Format.Bytes(v.TotalBytes)} used · {Format.Bytes(v.FreeBytes)} free";
    }

    // ------------------------------------------------------------------ removing

    /// <summary>"Clean all of this" on the first card: every Safe item, straight to the confirmation.</summary>
    public void CleanAllSafe()
    {
        if (Result is null) return;
        var items = Result.Findings.Where(f => f.Tier == Tier.Safe && f.Kind == FindingKind.Files).ToList();
        if (items.Count > 0) Sheet = new ConfirmViewModel(this, items);
    }

    [RelayCommand]
    private void FreeUpSelected()
    {
        if (OpenList is null) return;
        var items = OpenList.Selected().ToList();
        if (items.Count > 0) Sheet = new ConfirmViewModel(this, items);
    }

    internal async Task<RemovalResult?> RemoveAsync(IReadOnlyList<Finding> findings, RemovalChoice choice, IProgress<(int Done, int Total, string Path)> progress)
    {
        if (Result is null) return null;
        var result = Result;
        var remover = new Remover(Services.Folders, Services.Facts, Services.Shell, Services.Policy, Services.Audit, Services.WhoHolds);
        var removable = findings.Where(f => f.Action.Kind == ActionKind.Remove).ToList();
        bool emptyBin = findings.Any(f => f.Action.Kind == ActionKind.EmptyRecycleBin);
        var outcome = await Task.Run(() =>
        {
            var r = remover.Remove(result, removable, choice, UserSettings.ExcludedFolders, progress);
            if (emptyBin)
            {
                long bin = findings.Where(f => f.Action.Kind == ActionKind.EmptyRecycleBin).Sum(f => f.Bytes);
                try
                {
                    Services.Shell.EmptyRecycleBin();
                    Services.Audit.Write(new Audit.AuditRecord { Action = "empty-recycle-bin", Bytes = bin, Outcome = "done" });
                    r = r with { Items = [.. r.Items, new FindingOutcome("system:recycle-bin", "Recycle Bin", "Recycle Bin", Outcome.Done, bin, 0, null)], BytesFreed = r.BytesFreed + bin };
                }
                catch (Exception ex) { r = r with { Items = [.. r.Items, new FindingOutcome("system:recycle-bin", "Recycle Bin", "Recycle Bin", Outcome.Skipped, 0, 0, ex.Message)] }; }
            }
            return r;
        });
        // Take what went off the list; partial items stay (rescan to refresh their size).
        var done = outcome.Items.Where(i => i.Outcome == Outcome.Done).Select(i => i.FindingId).ToHashSet(StringComparer.Ordinal);
        Apply(result with { Findings = result.Findings.Where(f => !done.Contains(f.Id)).ToList(), Volumes = Services.Inspector.Volumes() });
        return outcome;
    }

    internal void HideFinding(FindingViewModel item)
    {
        var s = UserSettings;
        if (!s.HiddenIds.Contains(item.Finding.Id)) s.HiddenIds.Add(item.Finding.Id);
        SaveSettings(s);
        item.IsSelected = false;
        item.IsVisible = false;
        OpenList?.ItemHidden();
        if (Result is not null) Apply(Result with { Findings = Result.Findings.Where(f => f.Id != item.Finding.Id).ToList() });
        ShowToast("Hidden. It will not be suggested again (Settings › Hidden items to undo).");
    }

    internal void SaveSettings(UserSettings s)
    {
        UserSettings = s;
        try { Services.Settings.Save(s); }
        catch (Exception ex) { ShowToast("Settings could not be saved: " + ex.Message); }
    }

    // ------------------------------------------------------------------ moving to a drive

    private MoveViewModel? _activeMove;

    /// <summary>
    /// What "Move to a drive" can take from a selection: single files the person's own (not "Safe to clean", which is
    /// rebuilt by apps, not folders, not OneDrive files, which removing would take off every device).
    /// </summary>
    public static List<MoveFile> MovableFiles(IEnumerable<Finding> findings)
    {
        var list = new List<MoveFile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in findings)
        {
            if (f.Kind != FindingKind.Files || f.Action.Kind != ActionKind.Remove || f.Tier == Tier.Safe || f.InCloudFolder) continue;
            foreach (var p in f.Paths)
            {
                if (p.IsDirectory || p.Mode != RemoveMode.Whole || !seen.Add(p.Path)) continue;
                var fi = new FileInfo(p.Path);
                if (fi.Exists) list.Add(new MoveFile(fi.FullName, f.Id, fi.Length));
            }
        }
        return list;
    }

    [RelayCommand]
    private void MoveSelected()
    {
        if (OpenList is null) return;
        StartMove(OpenList.Selected().ToList());
    }

    /// <summary>Opens the move sheet for these findings (from the selection bar or the confirmation's third choice).</summary>
    public void StartMove(IReadOnlyList<Finding> findings)
    {
        if (!CanMove) return;
        if (_activeMove is not null) { Move = _activeMove; return; }       // one move at a time
        var files = MovableFiles(findings);
        if (files.Count == 0) return;
        Sheet = null;
        Move = new MoveViewModel(this, files);
    }

    [RelayCommand]
    private void OpenMove()
    {
        if (_activeMove is not null) { Move = _activeMove; return; }
        if (Services.Moves.Unfinished() is { } job) Move = MoveViewModel.ForUnfinished(this, job);
    }

    internal void CloseMove(MoveViewModel vm)
    {
        if (Move == vm) Move = null;
        UpdateMoveBanner();
    }

    private readonly HashSet<string> _movingPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Finding> _heldBack = [];

    /// <summary>While a move runs, its items leave the lists and the totals, so nobody removes them twice (SPEC.md).</summary>
    internal void MoveStarted(MoveViewModel vm, IEnumerable<string> paths)
    {
        _activeMove = vm;
        _movingPaths.Clear();
        _movingPaths.UnionWith(paths);
        if (Result is { } r) Apply(r);
        UpdateMoveBanner();
    }

    internal void MoveProgress(MoveViewModel vm) { if (vm == _activeMove && Move != vm) UpdateMoveBanner(); }

    internal void MoveFinished(MoveViewModel vm)
    {
        if (_activeMove == vm) _activeMove = null;
        // Items that stayed (failed or skipped) come back.
        _movingPaths.Clear();
        var back = _heldBack.Where(f => f.Paths.Any(p => File.Exists(p.Path))).ToList();
        _heldBack.Clear();
        if (back.Count > 0 && Result is { } held) Result = held with { Findings = [.. held.Findings, .. back] };
        if (Move != vm && vm.Summary is { } s) ShowToast(MoveWords.DoneTitle(s.Moved) + ". " + vm.DoneText);
        UpdateMoveBanner();
        if (Result is { } result)
        {
            // Findings whose files are all gone now leave the list; the drive line and the cards follow.
            var gone = result.Findings.Where(f => f.Kind == FindingKind.Files && f.Paths.Count > 0 && f.Paths.All(p => !File.Exists(p.Path) && !Directory.Exists(p.Path)))
                .Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
            if (gone.Count > 0 || back.Count > 0 || vm.Summary is { Moved: > 0 })
                Apply(result with { Findings = result.Findings.Where(f => !gone.Contains(f.Id)).ToList(), Volumes = Services.Inspector.Volumes() });
        }
    }

    /// <summary>The picker of Move to a drive, for Back up by itself's drive or Bring everything back.</summary>
    internal void OpenDrivePicker(MovePurpose purpose, Action<DriveRecord>? chosen)
    {
        if (Move is not null) return;
        Sheet = null;
        Move = MoveViewModel.ForDrive(this, purpose, chosen);
    }

    /// <summary>The backup's answer "Sign in": the sign-in for its drive, then the check, then <paramref name="signedIn"/>.</summary>
    internal void OpenSignIn(DriveRecord drive, Action<DriveRecord> signedIn)
    {
        if (Move is not null) return;
        Sheet = null;
        Move = MoveViewModel.ForSignIn(this, drive, signedIn);
    }

    /// <summary>Files removed behind the lists' back (Make room): findings whose files are all gone leave them, and the drive line follows.</summary>
    internal void DropGone()
    {
        if (Result is not { } result) return;
        var gone = result.Findings.Where(f => f.Kind == FindingKind.Files && f.Paths.Count > 0 && f.Paths.All(p => !File.Exists(p.Path) && !Directory.Exists(p.Path)))
            .Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        if (gone.Count > 0) Apply(result with { Findings = result.Findings.Where(f => !gone.Contains(f.Id)).ToList(), Volumes = Services.Inspector.Volumes() });
        else UpdateDrive(Services.Inspector.Volumes());
    }

    /// <summary>The window is open: editions without a scheduled task back up while it is (BackupViewModel.StartWhileOpen).</summary>
    public void StartWhileOpen()
    {
        _whileOpen = true;
        Backup.StartWhileOpen();
    }

    /// <summary>The window is closing: the backup's turns and job stop.</summary>
    public Task ShutdownAsync() => _backup?.ShutdownAsync() ?? Task.CompletedTask;

    private void UpdateMoveBanner()
    {
        if (_activeMove is { } a && Move != a)
        {
            MoveBannerText = a.EtaText.Length > 0 ? $"{a.MovingTitle} · {a.EtaText}" : a.MovingTitle;
            MoveBannerButton = a.IsPaused ? MoveWords.CarryOn : MoveWords.Open;
            HasMoveBanner = true;
            return;
        }
        if (_activeMove is null && Move is null && Services.Moves.Unfinished() is { } job)
        {
            MoveBannerText = MoveWords.MovingTitle(job.DriveLabel);
            MoveBannerButton = MoveWords.CarryOn;
            HasMoveBanner = true;
            return;
        }
        HasMoveBanner = false;
    }

    // ------------------------------------------------------------------ sample PC

    [RelayCommand]
    private async Task TrySampleAsync()
    {
        Services = AppServices.Sample(Path.Combine(Path.GetTempPath(), "ARK-Cleanup-sample"), canElevate: Services.Edition.CanElevate);
        ResetForNewServices();
        await ScanAsync();
    }

    [RelayCommand]
    private void BackToThisPc()
    {
        Services = AppServices.Create(sample: false);
        ResetForNewServices();
    }

    private void ResetForNewServices()
    {
        Result = null;
        HasResult = false;
        OpenList = null;
        Sheet = null;
        Move = null;
        Headline = "Find out what fills this PC";
        foreach (var c in Cards) { c.SizeText = "—"; c.CountText = ""; c.HasItems = false; }
        ApplyServices();
        System.Reset();
        CurrentPage = Page.Clean;
    }

    // ------------------------------------------------------------------ helpers

    public bool Try(Action action)
    {
        try { action(); return true; }
        catch (Exception ex) { ShowToast(ex.Message); return false; }
    }

    public async Task CopyAsync(string text)
    {
        if (CopyToClipboard is not null) await CopyToClipboard(text);
    }

    public void ShowToast(string text)
    {
        Toast = text;
        HasToast = true;
        DispatcherTimer.RunOnce(() => { if (Toast == text) HasToast = false; }, TimeSpan.FromSeconds(6));
    }

    [RelayCommand] private void CloseToast() => HasToast = false;
}

/// <summary>A card opened as a list, grouped by owner.</summary>
public sealed partial class TierListViewModel : ObservableObject
{
    private readonly MainViewModel _main;

    public TierListViewModel(MainViewModel main, Tier tier, ScanResult result)
    {
        _main = main;
        Tier = tier;
        (Title, Tagline, _) = Categories.Card(tier);
        var now = main.Services.Time.GetUtcNow();
        foreach (var g in result.Findings.Where(f => f.Tier == tier && f.Kind == FindingKind.Files)
                     .GroupBy(f => f.Owner, StringComparer.Ordinal)
                     .OrderByDescending(g => g.Sum(f => f.Bytes)).ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            var group = new OwnerGroupViewModel(this, g.Key);
            foreach (var f in g.OrderByDescending(f => f.Bytes)) group.Items.Add(new FindingViewModel(main, group, f, now));
            group.Refresh();
            Groups.Add(group);
        }
        if (Groups.Count > 0) Groups[0].IsExpanded = true;
        SelectionChanged();
    }

    public Tier Tier { get; }
    public string Title { get; }
    public string Tagline { get; }
    public bool IsReview => Tier == Tier.Review;
    public bool IsT2 => Tier == Tier.Restorable;
    public bool IsT3 => Tier == Tier.Review;
    public ObservableCollection<OwnerGroupViewModel> Groups { get; } = [];
    public bool IsEmpty => Groups.All(g => !g.IsVisible);
    public bool CanRemove => !_main.Services.Policy.ReportOnly;

    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial string SelectionText { get; set; } = "";
    [ObservableProperty] public partial bool HasSelection { get; set; }

    partial void OnSearchChanged(string value)
    {
        string q = value.Trim();
        foreach (var g in Groups)
        {
            foreach (var i in g.Items)
                i.IsVisible = q.Length == 0 || g.Owner.Contains(q, StringComparison.OrdinalIgnoreCase) || i.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                              || i.Detail.Contains(q, StringComparison.OrdinalIgnoreCase);
            g.Refresh();
            if (q.Length > 0) g.IsExpanded = g.IsVisible;
        }
        OnPropertyChanged(nameof(IsEmpty));
    }

    public IEnumerable<Finding> Selected() => Groups.SelectMany(g => g.Items).Where(i => i.IsSelected && i.IsVisible).Select(i => i.Finding);

    internal void SelectionChanged()
    {
        var sel = Selected().ToList();
        HasSelection = sel.Count > 0;
        SelectionText = sel.Count == 0 ? "" : $"{sel.Count:N0} selected · {Format.Bytes(sel.Sum(f => f.Bytes))}";
        _main.SelectionChanged();
    }

    internal void ItemHidden()
    {
        foreach (var g in Groups) g.Refresh();
        OnPropertyChanged(nameof(IsEmpty));
        SelectionChanged();
    }

    [RelayCommand]
    private void SelectAll()
    {
        foreach (var g in Groups.Where(g => g.IsVisible)) g.IsSelected = true;
    }

    [RelayCommand]
    private void SelectNone()
    {
        foreach (var g in Groups) g.IsSelected = false;
    }

    [RelayCommand] private void Back() => _main.ShowCleanCommand.Execute(null);
    [RelayCommand] private void FreeUp() => _main.FreeUpSelectedCommand.Execute(null);
}

/// <summary>The one confirmation before anything is removed, then the progress, then the outcome.</summary>
public sealed partial class ConfirmViewModel : ObservableObject
{
    private readonly MainViewModel _main;

    public ConfirmViewModel(MainViewModel main, IReadOnlyList<Finding> items)
    {
        _main = main;
        Items = items;
        long total = items.Sum(f => f.Bytes);
        Title = $"Free up {Format.Bytes(total)}?";
        Lines = [.. new[] { Tier.Safe, Tier.Restorable, Tier.Review }
            .Select(t => (t, items.Where(f => f.Tier == t).ToList()))
            .Where(x => x.Item2.Count > 0)
            .Select(x => $"{Categories.Card(x.t).Title}: {x.Item2.Count:N0} {(x.Item2.Count == 1 ? "item" : "items")}, {Format.Bytes(x.Item2.Sum(f => f.Bytes))}")];
        ShowChoice = items.Any(f => f.Tier != Tier.Safe);
        PermanentAllowed = main.Services.Policy.AllowPermanentDelete;
        int movable = main.CanMove ? MainViewModel.MovableFiles(items).Select(m => m.FindingId).Distinct(StringComparer.Ordinal).Count() : 0;
        CanMoveInstead = ShowChoice && movable > 0;
        int staying = items.Count - movable;
        MoveNote = CanMoveInstead && staying > 0
            ? $"{staying:N0} of these {(staying == 1 ? "is a folder or an app's file and stays" : "are folders or apps' files and stay")} where {(staying == 1 ? "it is" : "they are")}."
            : "";
        UseRecycleBin = !PermanentAllowed || main.UserSettings.RecycleByDefault;
        NeedsReviewTick = items.Any(f => f.Tier == Tier.Review);
        var open = items.SelectMany(f => f.CloseFirst).Distinct(StringComparer.Ordinal).ToList();
        CloseFirstText = open.Count == 0 ? "" : $"Close {string.Join(", ", open)} first so their files can go. Files still in use are skipped, never forced.";
        CloudText = items.Any(f => f.InCloudFolder) ? "Some items are in OneDrive: removing them removes them on every device. OneDrive keeps them in its recycle bin for 30 days." : "";
        SafeNote = items.All(f => f.Tier == Tier.Safe)
            ? "These are deleted straight away (not moved to the Recycle Bin): apps rebuild them on their own."
            : items.Any(f => f.Tier == Tier.Safe)
                ? "Items from “Safe to clean” are always deleted straight away; the rest follow your choice below."
                : "";
    }

    public IReadOnlyList<Finding> Items { get; }
    public string Title { get; }
    public IReadOnlyList<string> Lines { get; }
    public bool ShowChoice { get; }
    public bool PermanentAllowed { get; }
    /// <summary>"Move them to a drive instead" (move-spec/SPEC.md) is offered.</summary>
    public bool CanMoveInstead { get; }
    public string MoveNote { get; }
    public bool HasMoveNote => MoveNote.Length > 0 && UseMove;
    public string ConfirmText => UseMove ? MoveWords.Action : "Free up space";
    public string PermanentNote => PermanentAllowed ? "The space comes back at once." : "Turned off by your organisation.";
    public bool NeedsReviewTick { get; }
    /// <summary>The tick is for removing; a move keeps a checked copy, so it is not asked for.</summary>
    public bool ShowReviewTick => NeedsReviewTick && !UseMove;
    public string CloseFirstText { get; }
    public bool HasCloseFirst => CloseFirstText.Length > 0;
    public string CloudText { get; }
    public bool HasCloud => CloudText.Length > 0;
    public string SafeNote { get; }
    public bool HasSafeNote => SafeNote.Length > 0;

    [ObservableProperty] public partial bool UseRecycleBin { get; set; }
    [ObservableProperty] public partial bool UsePermanent { get; set; }
    [ObservableProperty] public partial bool UseMove { get; set; }
    [ObservableProperty] public partial bool Reviewed { get; set; }
    [ObservableProperty] public partial bool IsAsking { get; set; } = true;
    [ObservableProperty] public partial bool IsWorking { get; set; }
    [ObservableProperty] public partial bool IsDone { get; set; }
    [ObservableProperty] public partial string ProgressText { get; set; } = "";
    [ObservableProperty] public partial double ProgressValue { get; set; }
    [ObservableProperty] public partial string ResultTitle { get; set; } = "";
    [ObservableProperty] public partial string ResultText { get; set; } = "";
    [ObservableProperty] public partial bool CanEmptyBin { get; set; }
    public ObservableCollection<string> NotDone { get; } = [];
    public bool HasNotDone => NotDone.Count > 0;

    public bool CanConfirm => !_main.Services.Policy.ReportOnly && (UseMove || !NeedsReviewTick || Reviewed);

    partial void OnUseRecycleBinChanged(bool value) { if (value) { UsePermanent = false; UseMove = false; } }
    partial void OnUsePermanentChanged(bool value) { if (value) { UseRecycleBin = false; UseMove = false; } else if (!UseRecycleBin && !UseMove) UseRecycleBin = true; }
    partial void OnUseMoveChanged(bool value)
    {
        if (value) { UseRecycleBin = false; UsePermanent = false; }
        else if (!UseRecycleBin && !UsePermanent) UseRecycleBin = true;
        OnPropertyChanged(nameof(ConfirmText));
        OnPropertyChanged(nameof(CanConfirm));
        OnPropertyChanged(nameof(HasMoveNote));
        OnPropertyChanged(nameof(ShowReviewTick));
    }
    partial void OnReviewedChanged(bool value) => OnPropertyChanged(nameof(CanConfirm));

    [RelayCommand]
    private async Task ConfirmAsync()
    {
        if (!CanConfirm) return;
        if (UseMove)
        {
            _main.Sheet = null;
            _main.StartMove(Items);
            return;
        }
        IsAsking = false;
        IsWorking = true;
        var progress = new Progress<(int Done, int Total, string Path)>(p =>
        {
            ProgressValue = p.Total == 0 ? 1 : (double)p.Done / p.Total;
            ProgressText = p.Path.Length == 0 ? "Finishing…" : $"{p.Done + 1:N0} of {p.Total:N0}: {p.Path}";
        });
        try
        {
            var r = await _main.RemoveAsync(Items, UseRecycleBin ? RemovalChoice.RecycleBin : RemovalChoice.Permanent, progress);
            if (r is null) return;
            ResultTitle = r.BytesFreed > 0 && r.BytesRecycled > 0 ? $"Freed {Format.Bytes(r.BytesFreed)}"
                : r.BytesRecycled > 0 ? $"Moved {Format.Bytes(r.BytesRecycled)} to the Recycle Bin"
                : r.BytesFreed > 0 ? $"Freed {Format.Bytes(r.BytesFreed)}" : "Nothing could be removed";
            var lines = new List<string>();
            if (r.BytesRecycled > 0 && r.BytesFreed > 0) lines.Add($"{Format.Bytes(r.BytesRecycled)} more is in the Recycle Bin; that space comes back when you empty it.");
            else if (r.BytesRecycled > 0) lines.Add("You can put anything back from the Recycle Bin. The space comes back when you empty it.");
            if (r.FreeAfter > 0) lines.Add($"Windows now reports {Format.Bytes(r.FreeAfter)} free.");
            ResultText = string.Join(" ", lines);
            CanEmptyBin = r.BytesRecycled > 0 && !_main.Services.Policy.ReportOnly;
            foreach (var o in r.Items.Where(i => i.Outcome != Outcome.Done)) NotDone.Add($"{o.Owner} — {o.Title}: {o.Reason}");
            OnPropertyChanged(nameof(HasNotDone));
        }
        catch (PolicyBlockedException ex) { ResultTitle = "Not allowed on this PC"; ResultText = ex.Message; }
        catch (Exception ex) { ResultTitle = "Something went wrong"; ResultText = ex.Message; }
        finally
        {
            IsWorking = false;
            IsDone = true;
        }
    }

    [RelayCommand]
    private void EmptyBin()
    {
        if (_main.Try(_main.Services.Shell.EmptyRecycleBin))
        {
            _main.Services.Audit.Write(new Audit.AuditRecord { Action = "empty-recycle-bin", Outcome = "done" });
            CanEmptyBin = false;
            ResultText = "The Recycle Bin is empty; the space is back.";
        }
    }

    [RelayCommand] private void Cancel() => _main.Sheet = null;

    [RelayCommand]
    private void Done() => _main.Sheet = null;
}
