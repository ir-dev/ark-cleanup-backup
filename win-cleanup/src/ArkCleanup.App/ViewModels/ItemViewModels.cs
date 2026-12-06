using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ArkCleanup.Catalogue;
using ArkCleanup.Inspection;
using ArkCleanup.Model;
using ArkCleanup.Reporting;

namespace ArkCleanup.App.ViewModels;

/// <summary>One card on the Clean page.</summary>
public sealed partial class TierCardViewModel(MainViewModel main, Tier tier) : ObservableObject
{
    public Tier Tier { get; } = tier;
    public bool IsT1 => Tier == Tier.Safe;
    public bool IsT2 => Tier == Tier.Restorable;
    public bool IsT3 => Tier == Tier.Review;
    public string Title { get; } = Categories.Card(tier).Title;
    public string Tagline { get; } = Categories.Card(tier).Tagline;
    public string Button { get; } = Categories.Card(tier).Button;
    public string FootNote => Tier == Tier.Safe ? "" : "Nothing here is selected for you.";

    [ObservableProperty] public partial string SizeText { get; set; } = "—";
    [ObservableProperty] public partial string CountText { get; set; } = "";
    [ObservableProperty] public partial bool HasItems { get; set; }

    [RelayCommand]
    private void Open()
    {
        if (Tier == Tier.Safe) main.CleanAllSafe();
        else main.OpenTier(Tier);
    }

    [RelayCommand]
    private void Review() => main.OpenTier(Tier);
}

/// <summary>One removable item in a tier list.</summary>
public sealed partial class FindingViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly OwnerGroupViewModel _group;

    public FindingViewModel(MainViewModel main, OwnerGroupViewModel group, Finding f, DateTimeOffset now)
    {
        _main = main;
        _group = group;
        Finding = f;
        SizeText = (f.SizeIsEstimate ? "at least " : "") + Format.Bytes(f.Bytes);
        AgeText = f.LastWrite is DateTimeOffset t ? "changed " + Format.Age(t, now) : "";
        CloseFirstText = f.CloseFirst.Count > 0 ? $"{string.Join(", ", f.CloseFirst)} is open: close it first so all of it can go." : "";
        CloudText = f.InCloudFolder ? "In OneDrive: removing it removes it on every device (OneDrive keeps it in its recycle bin for 30 days)." : "";
    }

    public Finding Finding { get; }
    public string Title => Finding.Title;
    public string Detail => _main.Services.Display(Finding.Detail);
    public IReadOnlyList<string> Evidence => Finding.Evidence.Select(_main.Services.Display).ToList();
    /// <summary>What a person recognises: the file or folder name for one path, the description for several.</summary>
    public string Name => Finding.Paths.Count == 1 && Finding.Detail == Finding.Paths[0].Path ? Path.GetFileName(Finding.Paths[0].Path.TrimEnd('\\', '/')) : Detail;
    /// <summary>Where it is: the containing folder for one path, the common folder for several.</summary>
    public string Folder => _main.Services.Display(Finding.Paths.Count == 0 ? "" : Finding.Paths.Count == 1 && Finding.Detail == Finding.Paths[0].Path
        ? Path.GetDirectoryName(Finding.Paths[0].Path) ?? "" : CommonFolder(Finding.Paths.Select(p => p.Path).ToList()));

    private static string CommonFolder(List<string> paths)
    {
        string first = Path.GetDirectoryName(paths[0]) ?? "";
        while (first.Length > 0 && !paths.All(p => p.StartsWith(first, StringComparison.OrdinalIgnoreCase))) first = Path.GetDirectoryName(first) ?? "";
        return first;
    }
    public string What => Finding.What;
    public string After => Finding.After;
    public string SizeText { get; }
    public string AgeText { get; }
    public string CloseFirstText { get; }
    public bool HasCloseFirst => CloseFirstText.Length > 0;
    public string CloudText { get; }
    public bool HasCloud => CloudText.Length > 0;
    public string? Tool => Finding.ToolCommand is null ? null : "Or run: " + Finding.ToolCommand;
    public bool HasTool => Finding.ToolCommand is not null;
    public bool CanReveal => Finding.Paths.Count > 0;

    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial bool IsVisible { get; set; } = true;

    partial void OnIsSelectedChanged(bool value) => _group.ChildChanged();

    [RelayCommand]
    private void Reveal()
    {
        if (Finding.Paths.Count > 0) _main.Try(() => _main.Services.Shell.Reveal(Finding.Paths[0].Path));
    }

    [RelayCommand]
    private void Hide() => _main.HideFinding(this);
}

/// <summary>Items that belong to the same app or project.</summary>
public sealed partial class OwnerGroupViewModel : ObservableObject
{
    private readonly TierListViewModel _list;
    private bool _bulk;

    public OwnerGroupViewModel(TierListViewModel list, string owner)
    {
        _list = list;
        Owner = owner;
    }

    public string Owner { get; }
    public ObservableCollection<FindingViewModel> Items { get; } = [];

    [ObservableProperty] public partial bool? IsSelected { get; set; } = false;
    [ObservableProperty] public partial bool IsExpanded { get; set; }
    [ObservableProperty] public partial bool IsVisible { get; set; } = true;
    [ObservableProperty] public partial string Summary { get; set; } = "";

    public long Bytes => Items.Where(i => i.IsVisible).Sum(i => i.Finding.Bytes);

    public void Refresh()
    {
        var visible = Items.Where(i => i.IsVisible).ToList();
        IsVisible = visible.Count > 0;
        string what = visible.Select(i => i.Title).Distinct(StringComparer.Ordinal).Count() == 1 ? visible.FirstOrDefault()?.Title.ToLowerInvariant() ?? "" : "items";
        Summary = $"{Format.Bytes(visible.Sum(i => i.Finding.Bytes))} · {visible.Count} {(visible.Count == 1 ? "item" : "items")}{(what.Length > 0 && what != "items" ? " · " + what : "")}";
    }

    partial void OnIsSelectedChanged(bool? value)
    {
        if (_bulk || value is null) return;
        _bulk = true;
        foreach (var i in Items.Where(i => i.IsVisible)) i.IsSelected = value.Value;
        _bulk = false;
        _list.SelectionChanged();
    }

    internal void ChildChanged()
    {
        if (_bulk) return;
        _bulk = true;
        var visible = Items.Where(i => i.IsVisible).ToList();
        IsSelected = visible.All(i => i.IsSelected) ? true : visible.Any(i => i.IsSelected) ? null : false;
        _bulk = false;
        _list.SelectionChanged();
    }

    [RelayCommand]
    private void Toggle() => IsExpanded = !IsExpanded;
}

/// <summary>An insight or an app/game suggestion with its one action.</summary>
public sealed partial class AdviceViewModel(MainViewModel main, Finding f) : ObservableObject
{
    public Finding Finding { get; } = f;
    public string Title => Finding.Title;
    public string Owner => Finding.Owner;
    public string What => Finding.What;
    public string After => Finding.After;
    public IReadOnlyList<string> Evidence => Finding.Evidence;
    public string SizeText => Finding.Bytes > 0 ? Format.Bytes(Finding.Bytes) : "";
    public bool HasSize => Finding.Bytes > 0;
    public string Detail => Finding.Detail;
    public bool HasDetail => !string.IsNullOrEmpty(Finding.Detail);
    public string ActionLabel => Finding.Action.Label;
    public bool HasAction => Finding.Action.Kind != ActionKind.None && !(main.Services.Policy.ReportOnly && Finding.Action.Kind == ActionKind.Uninstall);

    [ObservableProperty] public partial string Status { get; set; } = "";

    [RelayCommand]
    private async Task Act()
    {
        var a = Finding.Action;
        switch (a.Kind)
        {
            case ActionKind.OpenUri when a.Uri is not null:
                main.Try(() => main.Services.Shell.Open(a.Uri));
                break;
            case ActionKind.Uninstall when a.Command is not null:
                if (main.Try(() => main.Services.Shell.RunCommandLine(a.Command))) Status = "The app's own uninstaller is open.";
                break;
            case ActionKind.CopyCommand when a.Command is not null:
                await main.CopyAsync(a.Command);
                Status = "Copied. Paste it into Terminal.";
                break;
        }
    }
}

/// <summary>An app that starts at sign-in, with a switch.</summary>
public sealed partial class StartupViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private StartupApp _app;
    private bool _loading = true;

    public StartupViewModel(MainViewModel main, StartupApp app)
    {
        _main = main;
        _app = app;
        IsEnabled = app.Enabled;
        _loading = false;
    }

    public string Name => _app.Name;
    public string Publisher => string.IsNullOrEmpty(_app.Publisher) ? _app.Scope == "Everyone" ? "for everyone on this PC" : "for you" : _app.Publisher + (_app.Scope == "Everyone" ? " · for everyone on this PC" : "");
    public bool CanToggle => _app.CanToggle && !_main.Services.Policy.ReportOnly;
    public string WhyNot => _app.WhyNot ?? "";
    public bool HasWhyNot => !CanToggle && WhyNot.Length > 0;
    public string Command => _app.Command;

    [ObservableProperty] public partial bool IsEnabled { get; set; }

    partial void OnIsEnabledChanged(bool value)
    {
        if (_loading) return;
        if (_main.Try(() => _main.Services.Startup.SetEnabled(_app, value)))
        {
            _app = _app with { Enabled = value };
            _main.Services.Audit.Write(new Audit.AuditRecord { Action = value ? "startup-enable" : "startup-disable", Rule = _app.Id, Outcome = "done" });
        }
    }
}

public sealed record BarViewModel(string Label, string SizeText, double Fraction, string? Sub = null)
{
    public double Width => Math.Max(2, Fraction * 100);
}

public sealed record VolumeViewModel(string Name, string UsedText, double Fraction, bool IsSystem)
{
    public double Percent => Math.Round(Fraction * 100);
    public bool IsFull => Fraction >= 0.9;
}
