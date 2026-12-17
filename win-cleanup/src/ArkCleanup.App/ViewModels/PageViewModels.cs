using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ArkCleanup.Audit;
using ArkCleanup.Elevation;
using ArkCleanup.Inspection;
using ArkCleanup.Model;
using ArkCleanup.Moving;
using ArkCleanup.Platform;
using ArkCleanup.Reporting;
using ArkCleanup.Scanning;
using ArkCleanup.Settings;

namespace ArkCleanup.App.ViewModels;

/// <summary>The Windows page: Windows' own leftovers, run elevated or handed to Windows Settings.</summary>
public sealed partial class SystemPageViewModel(MainViewModel main) : ObservableObject
{
    public ObservableCollection<SystemItemViewModel> Items { get; } = [];
    public ObservableCollection<AdviceViewModel> Handoffs { get; } = [];

    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] public partial bool Analyzed { get; set; }
    [ObservableProperty] public partial string TotalText { get; set; } = "";

    public bool CanElevate => main.Services.CanElevate;
    public bool HasItems => Items.Count > 0;
    public bool IsEmpty => Items.Count == 0 && Handoffs.Count == 0;
    public string Banner => main.Services.Policy.ReportOnly
        ? "Your organisation has set ARK Cleanup to report only, so nothing here can be run from this PC."
        : !main.Services.Policy.AllowSystemCleanup
            ? "Your organisation does not allow Windows-level clean-ups from ARK Cleanup. Windows' own Settings pages still work."
            : !main.Services.Edition.CanElevate
                ? "This Microsoft Store version never asks for administrator rights. For Windows' own files, ARK Cleanup opens the matching page in Windows Settings, which shows the same items."
                : "Windows' own files need administrator rights. Windows asks once, the first time you run something here; ARK Cleanup itself keeps running as you.";

    public void Reset()
    {
        Items.Clear();
        Handoffs.Clear();
        Analyzed = false;
        Status = "";
        Notify();
    }

    public void Load(ScanResult result)
    {
        Items.Clear();
        Handoffs.Clear();
        foreach (var f in result.Findings.Where(f => f.Kind == FindingKind.System).OrderByDescending(f => f.Bytes).ThenBy(f => f.Title, StringComparer.Ordinal))
            Items.Add(new SystemItemViewModel(main, this, f));
        foreach (var f in result.Findings.Where(f => f.Kind == FindingKind.Advice && f.RuleId == "advice.windows-temp-files"))
            Handoffs.Add(new AdviceViewModel(main, f));
        Notify();
    }

    internal void Notify()
    {
        long total = Items.Where(i => !i.Done).Sum(i => i.Bytes);
        TotalText = total > 0 ? $"{Format.Bytes(total)} measured so far" : "";
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CanElevate));
        OnPropertyChanged(nameof(Banner));
    }

    [RelayCommand]
    private async Task AnalyzeAsync()
    {
        if (IsBusy || !CanElevate) return;
        IsBusy = true;
        Status = "Waiting for Windows to ask for permission…";
        try
        {
            var helper = await main.Services.Elevate(CancellationToken.None);
            if (helper is null) { Status = "Not measured: Windows did not get permission."; return; }
            var r = await helper.RunAsync(SystemTaskIds.Analyze, new Progress<string>(s => Status = s), CancellationToken.None);
            if (!r.Ok) { Status = r.Summary; return; }
            foreach (var item in Items)
                if (item.Finding.Action.Task is string t && r.Measurements.TryGetValue(t, out var bytes)) item.Measured(bytes);
            Analyzed = true;
            Status = r.Details.FirstOrDefault() ?? "Measured.";
            Notify();
        }
        catch (Exception ex) { Status = "Could not measure: " + ex.Message; }
        finally { IsBusy = false; }
    }

    internal async Task RunAsync(SystemItemViewModel item)
    {
        var a = item.Finding.Action;
        if (a.Kind == ActionKind.OpenUri && a.Uri is not null) { main.Try(() => main.Services.Shell.Open(a.Uri)); return; }
        if (a.Kind == ActionKind.CopyCommand && a.Command is not null) { await main.CopyAsync(a.Command); item.Status = "Copied. Paste it into Terminal (Admin)."; return; }
        if (a.Kind != ActionKind.SystemTask || a.Task is null) return;
        if (IsBusy) return;
        IsBusy = true;
        item.IsRunning = true;
        item.Status = "Waiting for Windows to ask for permission…";
        try
        {
            var helper = await main.Services.Elevate(CancellationToken.None);
            if (helper is null) { item.Status = "Not run: Windows did not get permission."; return; }
            var r = await helper.RunAsync(a.Task, new Progress<string>(s => item.Status = s), CancellationToken.None);
            item.Status = r.Ok ? (r.BytesFreed > 0 ? $"{r.Summary} Freed {Format.Bytes(r.BytesFreed)}." : r.Summary) : r.Summary;
            if (r.Ok) item.MarkDone();
            if (r.Ok && main.Result is not null) main.Apply(main.Result with { Findings = main.Result.Findings.Where(f => f.Id != item.Finding.Id).ToList(), Volumes = main.Services.Inspector.Volumes() });
        }
        catch (Exception ex) { item.Status = "It did not finish: " + ex.Message; }
        finally
        {
            item.IsRunning = false;
            IsBusy = false;
            Notify();
        }
    }
}

public sealed partial class SystemItemViewModel(MainViewModel main, SystemPageViewModel page, Finding f) : ObservableObject
{
    public Finding Finding { get; private set; } = f;
    public string Title => Finding.Title;
    public string What => Finding.What;
    public string After => Finding.After;
    public string Detail => Finding.Detail;
    public long Bytes => Finding.Bytes;
    public IReadOnlyList<string> Evidence => Finding.Evidence;
    public bool IsT1 => Finding.Tier == Tier.Safe;
    public bool IsT2 => Finding.Tier == Tier.Restorable;
    public bool IsT3 => Finding.Tier == Tier.Review;
    public string SizeText => Finding.Bytes > 0 ? (Finding.SizeIsEstimate ? "about " : "") + Format.Bytes(Finding.Bytes) : Finding.SizeIsEstimate ? "not measured yet" : "";
    public string ButtonText => Finding.Action.Label;
    public bool Shield => Finding.Action.Kind == ActionKind.SystemTask;
    public bool CanRun => !main.Services.Policy.ReportOnly && Finding.Action.Kind != ActionKind.None && !Done;

    [ObservableProperty] public partial bool IsRunning { get; set; }
    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] public partial bool Done { get; set; }

    partial void OnDoneChanged(bool value) => OnPropertyChanged(nameof(CanRun));

    internal void Measured(long bytes)
    {
        Finding = Finding with
        {
            Bytes = Math.Max(0, bytes),
            SizeIsEstimate = bytes < 0,
            Evidence = bytes == 0 ? ["Measured: nothing to clean."] : Finding.Evidence.Where(e => !e.StartsWith("Measured when", StringComparison.Ordinal)).ToList(),
        };
        OnPropertyChanged(string.Empty);
    }

    internal void MarkDone() => Done = true;

    [RelayCommand]
    private Task Run() => page.RunAsync(this);
}

/// <summary>The Apps page: apps not opened in months, games not played, and what starts with Windows.</summary>
public sealed partial class AppsPageViewModel(MainViewModel main) : ObservableObject
{
    public ObservableCollection<AdviceViewModel> Unused { get; } = [];
    public ObservableCollection<AdviceViewModel> Games { get; } = [];
    public ObservableCollection<StartupViewModel> Startup { get; } = [];
    public bool HasUnused => Unused.Count > 0;
    public bool HasGames => Games.Count > 0;
    public bool HasStartup => Startup.Count > 0;

    [ObservableProperty] public partial string UnusedTotal { get; set; } = "";
    [ObservableProperty] public partial string GamesTotal { get; set; } = "";

    public void Load(ScanResult result)
    {
        Unused.Clear();
        Games.Clear();
        foreach (var f in result.Findings.Where(f => f.Category == "unused-app").OrderByDescending(f => f.Bytes)) Unused.Add(new AdviceViewModel(main, f));
        foreach (var f in result.Findings.Where(f => f.Category == "game").OrderByDescending(f => f.Bytes)) Games.Add(new AdviceViewModel(main, f));
        UnusedTotal = Unused.Count == 0 ? "" : $"{Format.Bytes(Unused.Sum(u => u.Finding.Bytes))} in {Unused.Count} {(Unused.Count == 1 ? "app" : "apps")}";
        GamesTotal = Games.Count == 0 ? "" : $"{Format.Bytes(Games.Sum(u => u.Finding.Bytes))} in {Games.Count} {(Games.Count == 1 ? "game" : "games")}";
        Startup.Clear();
        try { foreach (var s in main.Services.Startup.List()) Startup.Add(new StartupViewModel(main, s)); }
        catch (Exception) { }
        OnPropertyChanged(nameof(HasUnused));
        OnPropertyChanged(nameof(HasGames));
        OnPropertyChanged(nameof(HasStartup));
    }

    [RelayCommand]
    private void OpenStartupSettings() => main.Try(() => main.Services.Shell.Open(main.Services.Startup.SettingsUri));

    [RelayCommand]
    private void OpenInstalledApps() => main.Try(() => main.Services.Shell.Open("ms-settings:appsfeatures"));
}

/// <summary>The Insights page: drives, what takes the space, tool clean-ups, and what ARK Cleanup leaves alone.</summary>
public sealed partial class InsightsPageViewModel(MainViewModel main) : ObservableObject
{
    public ObservableCollection<VolumeViewModel> Volumes { get; } = [];
    public ObservableCollection<BarViewModel> Kinds { get; } = [];
    public ObservableCollection<BarViewModel> Folders { get; } = [];
    public ObservableCollection<AdviceViewModel> Advice { get; } = [];
    public IReadOnlyList<LeftAloneItem> LeftAlone { get; } = SystemCatalogue.LeftAlone.Select(x => new LeftAloneItem(x.Title, x.Why)).ToList();
    public bool HasAdvice => Advice.Count > 0;
    public bool HasKinds => Kinds.Count > 0;

    [ObservableProperty] public partial string ScanInfo { get; set; } = "";

    public void Load(ScanResult r)
    {
        Volumes.Clear();
        foreach (var v in r.Volumes) Volumes.Add(new VolumeViewModel(v.Name, $"{Format.Bytes(v.UsedBytes)} of {Format.Bytes(v.TotalBytes)} used · {Format.Bytes(v.FreeBytes)} free", v.UsedFraction, v.IsSystem));
        Kinds.Clear();
        long maxKind = r.SpaceByKind.Values.DefaultIfEmpty(1).Max();
        foreach (var (k, b) in r.SpaceByKind.Where(k => k.Value > 0).Take(10)) Kinds.Add(new BarViewModel(k, Format.Bytes(b), (double)b / maxKind));
        Folders.Clear();
        long maxFolder = r.TopFolders.Values.DefaultIfEmpty(1).Max();
        foreach (var (k, b) in r.TopFolders.Where(k => k.Value > 0).Take(10)) Folders.Add(new BarViewModel(k, Format.Bytes(b), (double)b / maxFolder));
        Advice.Clear();
        foreach (var f in r.Findings.Where(f => f.Kind == FindingKind.Advice && f.Category is not ("unused-app" or "game") && f.RuleId != "advice.windows-temp-files")
                     .OrderByDescending(f => f.Bytes).ThenBy(f => f.Title, StringComparer.Ordinal))
            Advice.Add(new AdviceViewModel(main, f));
        ScanInfo = $"Looked at {r.FilesSeen:N0} files in {(r.Finished - r.Started).TotalSeconds:N0} seconds, {r.Finished.ToLocalTime():d MMMM yyyy, HH:mm}."
                   + (r.FoldersDenied > 0 ? $" {r.FoldersDenied:N0} folders could not be read and were skipped." : "");
        OnPropertyChanged(nameof(HasAdvice));
        OnPropertyChanged(nameof(HasKinds));
    }
}

public sealed record LeftAloneItem(string Title, string Why);

public sealed record AuditRow(string When, string What, string Size, string Outcome);

/// <summary>A file in "Moved to a drive": "{name} · {size} · {drive} · {date}" with Bring back.</summary>
public sealed record MovedRowViewModel(MovedRecord Record, string Text);

/// <summary>Settings: what counts as clutter, how things are removed, folders, hidden items, theme, history, about.</summary>
public sealed partial class SettingsPageViewModel(MainViewModel main) : ObservableObject
{
    private bool _loading;

    [ObservableProperty] public partial decimal TempMinAgeDays { get; set; }
    [ObservableProperty] public partial decimal LargeFileMB { get; set; }
    [ObservableProperty] public partial decimal StaleDays { get; set; }
    [ObservableProperty] public partial decimal ScreenshotDays { get; set; }
    [ObservableProperty] public partial decimal DuplicateMinMB { get; set; }
    [ObservableProperty] public partial bool FindDuplicates { get; set; }
    [ObservableProperty] public partial bool RecycleByDefault { get; set; }
    [ObservableProperty] public partial int ThemeIndex { get; set; }
    [ObservableProperty] public partial string HiddenText { get; set; } = "";

    public ObservableCollection<string> Excluded { get; } = [];
    public ObservableCollection<string> Extra { get; } = [];
    public ObservableCollection<AuditRow> History { get; } = [];
    public ObservableCollection<string> PolicyRows { get; } = [];
    public ObservableCollection<MovedRowViewModel> Moved { get; } = [];
    public bool HasMoved => Moved.Count > 0;
    public bool ShowMoved => main.CanMove || HasMoved;
    [ObservableProperty] public partial string MovedStatus { get; set; } = "";
    [ObservableProperty] public partial bool IsBringingBack { get; set; }
    public string[] Themes { get; } = ["Same as Windows", "Light", "Dark"];
    public bool IsManaged => main.Services.Policy.Managed;
    public bool HasHistory => History.Count > 0;
    public string Version => $"ARK Cleanup & Backup {AppInfo.Version} · {main.Services.Edition.Label}";
    public string DataFolder => main.Services.DataDir ?? "";
    public bool PolicyLocksThresholds => main.Services.Policy.TempMinAgeDays is not null || main.Services.Policy.LargeFileMB is not null || main.Services.Policy.StaleDays is not null;

    public void Load()
    {
        _loading = true;
        var s = main.UserSettings;
        TempMinAgeDays = s.TempMinAgeDays;
        LargeFileMB = s.LargeFileMB;
        StaleDays = s.StaleDays;
        ScreenshotDays = s.ScreenshotDays;
        DuplicateMinMB = s.DuplicateMinMB;
        FindDuplicates = s.FindDuplicates;
        RecycleByDefault = s.RecycleByDefault;
        ThemeIndex = (int)s.Theme;
        Excluded.Clear();
        foreach (var x in s.ExcludedFolders) Excluded.Add(x);
        Extra.Clear();
        foreach (var x in s.ExtraFolders) Extra.Add(x);
        HiddenText = s.HiddenIds.Count == 0 ? "Nothing hidden." : $"{s.HiddenIds.Count} item{(s.HiddenIds.Count == 1 ? "" : "s")} hidden.";
        History.Clear();
        foreach (var r in main.Services.Audit.Recent(60).Where(r => r.Action is not ("remove" or "move")))
            History.Add(new AuditRow(r.Time.ToLocalTime().ToString("d MMM yyyy HH:mm", System.Globalization.CultureInfo.CurrentCulture), Describe(r), r.Bytes is > 0 ? Format.Bytes(r.Bytes.Value) : "", r.Outcome ?? ""));
        PolicyRows.Clear();
        var p = main.Services.Policy;
        if (p.Managed)
        {
            if (p.ReportOnly) PolicyRows.Add("Report only: nothing can be removed.");
            if (p.MaxTier != Tier.Review) PolicyRows.Add($"Cards shown: up to “{Catalogue.Categories.Card(p.MaxTier).Title}”.");
            if (!p.AllowSystemCleanup) PolicyRows.Add("Windows-level clean-ups are turned off.");
            if (!p.AllowPermanentDelete) PolicyRows.Add("Everything outside “Safe to clean” goes to the Recycle Bin.");
            if (p.AllowProfileCleanup) PolicyRows.Add($"Unused user profiles (after {p.ProfileMaxAgeDays} days) can be removed.");
            if (p.DisabledRules.Count > 0) PolicyRows.Add($"Never suggested: {string.Join(", ", p.DisabledRules)}.");
            if (p.ExcludedPaths.Count > 0) PolicyRows.Add($"Never looked in: {string.Join("; ", p.ExcludedPaths)}.");
            if (p.AuditLogPath is not null) PolicyRows.Add($"Removals are also logged to {p.AuditLogPath}.");
            if (!p.AllowMoveToDrive) PolicyRows.Add(MoveWords.PolicyNoMove);
            else
            {
                if (!p.AllowFtp) PolicyRows.Add(MoveWords.PolicyNoFtp);
                else if (p.RequireFtps) PolicyRows.Add("FTP drives are used only when the connection is encrypted.");
                if (p.AllowedDestinations.Count > 0) PolicyRows.Add($"Files can be moved only to: {string.Join(", ", p.AllowedDestinations)}.");
                if (!p.AllowCloudFolders) PolicyRows.Add(MoveWords.PolicyNoCloud);
                if (!p.AllowServersBeyondHome) PolicyRows.Add(MoveWords.PolicyNoBeyond);
                if (!p.AllowBackup) PolicyRows.Add(MoveWords.PolicyNoBackup);
                if (!p.AllowMakeRoom) PolicyRows.Add(MoveWords.PolicyNoRoom);
            }
        }
        LoadMoved();
        OnPropertyChanged(nameof(HasHistory));
        OnPropertyChanged(nameof(ShowMoved));
        OnPropertyChanged(nameof(IsManaged));
        OnPropertyChanged(nameof(Version));
        _loading = false;
    }

    private void LoadMoved()
    {
        Moved.Clear();
        foreach (var m in main.Services.Moves.Moved().Where(m => !m.BroughtBack).OrderByDescending(m => m.Moved, StringComparer.Ordinal))
        {
            string date = DateTimeOffset.TryParse(m.Moved, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)
                ? d.ToLocalTime().ToString("d MMM yyyy", System.Globalization.CultureInfo.CurrentCulture) : m.Moved;
            Moved.Add(new MovedRowViewModel(m, MoveWords.MovedRow(m.Name, m.Size, m.DriveLabel, date)));
        }
        OnPropertyChanged(nameof(HasMoved));
        OnPropertyChanged(nameof(ShowMoved));
    }

    /// <summary>Bring back (move-spec/SPEC.md): copy it home from the drive, check it, keep the drive's copy.</summary>
    [RelayCommand]
    private async Task BringBackAsync(MovedRowViewModel? row)
    {
        if (row is null || IsBringingBack) return;
        var m = row.Record;
        var store = main.Services.Moves;
        if (store.Drive(m.DriveId) is not { } drive) { MovedStatus = MoveWords.BringBackNotHere(m.DriveLabel); return; }
        IsBringingBack = true;
        MovedStatus = "";
        IMoveTarget? target = null;
        try
        {
            var r = await main.Services.Drives.OpenKnownAsync(drive, CancellationToken.None);
            if (r.Connection is null)
            {
                MovedStatus = r.Problem is DriveProblem.NeedsSignIn or DriveProblem.WrongPassword ? MoveWords.BringBackSignIn(m.DriveLabel) : MoveWords.BringBackNotHere(m.DriveLabel);
                return;
            }
            target = r.Connection.Target;
            string dest = await Task.Run(() => BringBack.RunAsync(target, m, store, main.Services.Audit.Write, CancellationToken.None));
            MovedStatus = MoveWords.BroughtBack(Path.GetDirectoryName(dest) ?? dest);
            Moved.Remove(row);
            OnPropertyChanged(nameof(HasMoved));
        }
        catch (IOException ex) { MovedStatus = MoveWords.CouldNotBringBack(ex.Message.TrimEnd('.')); }
        catch (UnauthorizedAccessException) { MovedStatus = MoveWords.CouldNotBringBack(MoveWords.ReasonRefused); }
        finally
        {
            if (target is not null) { try { await target.DisposeAsync(); } catch (Exception) { } }
            IsBringingBack = false;
        }
    }

    private static string Describe(AuditRecord r) => r.Action switch
    {
        "move-summary" => $"Moved to {r.Destination} ({r.Reason})",
        "bring-back" => $"Brought back from {r.Destination}",
        "remove-summary" => $"Removed items ({r.Outcome})",
        "system-task" => $"Windows task: {r.Rule}",
        "empty-recycle-bin" => "Emptied the Recycle Bin",
        "startup-enable" => $"Turned on at sign-in: {r.Rule}",
        "startup-disable" => $"Turned off at sign-in: {r.Rule}",
        _ => r.Action,
    };

    partial void OnTempMinAgeDaysChanged(decimal value) => Save();
    partial void OnLargeFileMBChanged(decimal value) => Save();
    partial void OnStaleDaysChanged(decimal value) => Save();
    partial void OnScreenshotDaysChanged(decimal value) => Save();
    partial void OnDuplicateMinMBChanged(decimal value) => Save();
    partial void OnFindDuplicatesChanged(bool value) => Save();
    partial void OnRecycleByDefaultChanged(bool value) => Save();
    partial void OnThemeIndexChanged(int value)
    {
        Save();
        if (!_loading) main.ApplyTheme?.Invoke((ThemeChoice)Math.Clamp(value, 0, 2));
    }

    private void Save()
    {
        if (_loading) return;
        var s = main.UserSettings with
        {
            TempMinAgeDays = (int)TempMinAgeDays,
            LargeFileMB = (int)LargeFileMB,
            StaleDays = (int)StaleDays,
            ScreenshotDays = (int)ScreenshotDays,
            DuplicateMinMB = (int)DuplicateMinMB,
            FindDuplicates = FindDuplicates,
            RecycleByDefault = RecycleByDefault,
            Theme = (ThemeChoice)Math.Clamp(ThemeIndex, 0, 2),
            ExcludedFolders = [.. Excluded],
            ExtraFolders = [.. Extra],
        };
        main.SaveSettings(s);
    }

    [RelayCommand]
    private async Task AddExcludedAsync()
    {
        if (main.PickFolder is null) return;
        string? folder = await main.PickFolder("Choose a folder");
        if (folder is null || Excluded.Contains(folder, StringComparer.OrdinalIgnoreCase)) return;
        Excluded.Add(folder);
        Save();
    }

    [RelayCommand]
    private void RemoveExcluded(string folder) { Excluded.Remove(folder); Save(); }

    [RelayCommand]
    private async Task AddExtraAsync()
    {
        if (main.PickFolder is null) return;
        string? folder = await main.PickFolder("Choose a folder");
        if (folder is null || Extra.Contains(folder, StringComparer.OrdinalIgnoreCase)) return;
        Extra.Add(folder);
        Save();
    }

    [RelayCommand]
    private void RemoveExtra(string folder) { Extra.Remove(folder); Save(); }

    [RelayCommand]
    private void ShowHiddenAgain()
    {
        main.SaveSettings(main.UserSettings with { HiddenIds = [] });
        HiddenText = "Nothing hidden. Scan again to see those items.";
    }

    [RelayCommand]
    private void OpenLogFolder()
    {
        if (main.Services.Audit.LocalDirectory is string dir)
        {
            Directory.CreateDirectory(dir);
            main.Try(() => main.Services.Shell.Reveal(dir));
        }
    }

    [RelayCommand]
    private void OpenPrivacy() => main.Try(() => main.Services.Shell.Open("https://ark-cleanup-android.immanuel.co/privacy.html#windows"));
}
