using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using ArkCleanup.App.Services;
using ArkCleanup.App.ViewModels;
using ArkCleanup.Model;
using ArkCleanup.Policy;

[assembly: AvaloniaTestApplication(typeof(ArkCleanup.App.Tests.TestAppBuilder))]

namespace ArkCleanup.App.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHarfBuzz()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>Opens the real main window on a fresh sample PC, and saves screenshots when ARK_CLEANUP_SHOTS is set.</summary>
internal sealed class Screen : IDisposable
{
    private static readonly string? ShotDir = Environment.GetEnvironmentVariable("ARK_CLEANUP_SHOTS");
    private readonly string _base;

    public MainWindow Window { get; }
    public MainViewModel Vm { get; }

    /// <param name="drives">Given the sample's folder: drives in place of the sample's own (the FTP server of the choose-a-folder test).</param>
    /// <param name="edition">Another edition's behaviour on the sample PC (the Store edition backs up while the app is open).</param>
    /// <param name="schedule">A pretend Task Scheduler (never the real one).</param>
    public Screen(int width = 1280, int height = 860, bool dark = false, ArkCleanupPolicy? policy = null, bool canElevate = true, Func<string, ArkCleanup.Moving.DriveService>? drives = null,
        ArkCleanup.Platform.EditionKind edition = ArkCleanup.Platform.EditionKind.Sample, ArkCleanup.Moving.IBackupSchedule? schedule = null)
    {
        _base = Path.Combine(Path.GetTempPath(), "ark-cleanup-ui-tests", Guid.NewGuid().ToString("N")[..8]);
        var services = AppServices.Sample(_base, policy, canElevate, drives: drives?.Invoke(_base), edition: edition, schedule: schedule);
        var app = (App)Application.Current!;
        Vm = app.CreateViewModel(services);
        app.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        Window = new MainWindow { DataContext = Vm, Width = width, Height = height };
        Window.Show();
        Pump();
    }

    public static void Pump()
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    public async Task ScanAsync()
    {
        await Vm.ScanAsync();
        Pump();
        Assert.True(Vm.HasResult, "the scan did not finish");
    }

    /// <summary>Renders a frame (always: it proves the screen renders) and saves it when screenshots were asked for.</summary>
    public void Shot(string name, string? subDir = null)
    {
        Pump();
        var frame = Window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (ShotDir is null) return;
        string dir = subDir is null ? ShotDir : Path.Combine(ShotDir, subDir);
        Directory.CreateDirectory(dir);
        frame!.Save(Path.Combine(dir, name + ".png"));
    }

    public void Dispose()
    {
        // A backup job still working (a test that did not wait for it) stops before its folders go.
        try { Vm.Backup.ShutdownAsync().Wait(TimeSpan.FromSeconds(30)); } catch (Exception) { }
        Window.Close();
        try { Directory.Delete(_base, true); } catch (Exception) { }
    }
}

public class ScreenTests
{
    [AvaloniaFact]
    public async Task Clean_page_shows_the_ring_the_sentence_and_three_cards()
    {
        using var s = new Screen();
        s.Shot("01-first-open");
        await s.ScanAsync();
        Assert.StartsWith("You could free up to", s.Vm.Headline, StringComparison.Ordinal);
        Assert.All(s.Vm.Cards, c => Assert.True(c.HasItems, c.Title));
        Assert.True(s.Vm.UsedFraction > 0.85);
        s.Shot("02-clean-light");
    }

    [AvaloniaFact]
    public async Task Clean_page_in_dark()
    {
        using var s = new Screen(dark: true);
        await s.ScanAsync();
        s.Shot("02-clean-dark");
        s.Vm.OpenTier(Tier.Restorable);
        s.Shot("03-easy-to-get-back-dark");
        s.Vm.ShowSystemCommand.Execute(null);
        s.Shot("05-windows-dark");
    }

    [AvaloniaFact]
    public async Task Clean_all_of_safe_frees_the_space_and_updates_the_cards()
    {
        using var s = new Screen();
        await s.ScanAsync();
        string before = s.Vm.Cards[0].SizeText;
        s.Vm.Cards[0].OpenCommand.Execute(null);
        var sheet = Assert.IsType<ConfirmViewModel>(s.Vm.Sheet);
        Assert.False(sheet.ShowChoice);                   // safe items are deleted, there is nothing to choose
        Assert.True(sheet.CanConfirm);
        s.Shot("04-confirm-safe");
        await sheet.ConfirmCommand.ExecuteAsync(null);
        Screen.Pump();
        Assert.True(sheet.IsDone);
        Assert.StartsWith("Freed", sheet.ResultTitle, StringComparison.Ordinal);
        Assert.False(sheet.HasNotDone, string.Join("\n", sheet.NotDone));
        s.Shot("04-result-safe");
        sheet.DoneCommand.Execute(null);
        Assert.NotEqual(before, s.Vm.Cards[0].SizeText);
        Assert.False(s.Vm.Cards[0].HasItems);
    }

    [AvaloniaFact]
    public async Task A_list_selects_by_group_and_the_bar_totals_it()
    {
        using var s = new Screen();
        await s.ScanAsync();
        s.Vm.OpenTier(Tier.Restorable);
        var list = Assert.IsType<TierListViewModel>(s.Vm.OpenList);
        Assert.False(list.HasSelection);                  // nothing is pre-selected outside "Safe to clean"
        s.Shot("03-easy-to-get-back");
        var group = list.Groups.First(g => g.Owner.StartsWith("Project", StringComparison.Ordinal));
        group.IsSelected = true;
        Assert.True(list.HasSelection);
        Assert.True(s.Vm.ShowSelectionBar);
        Assert.All(group.Items, i => Assert.True(i.IsSelected));
        s.Shot("03-easy-to-get-back-selected");
        s.Vm.FreeUpSelectedCommand.Execute(null);
        var sheet = Assert.IsType<ConfirmViewModel>(s.Vm.Sheet);
        Assert.True(sheet.ShowChoice);
        Assert.True(sheet.UseRecycleBin);                 // the safest choice is the default
        s.Shot("04-confirm-choice");
        await sheet.ConfirmCommand.ExecuteAsync(null);
        Screen.Pump();
        Assert.StartsWith("Moved", sheet.ResultTitle, StringComparison.Ordinal);
        Assert.True(sheet.CanEmptyBin);
        s.Shot("04-result-recycle-bin");
    }

    [AvaloniaFact]
    public async Task Worth_a_look_needs_the_tick_before_anything_goes()
    {
        using var s = new Screen();
        await s.ScanAsync();
        s.Vm.OpenTier(Tier.Review);
        var list = s.Vm.OpenList!;
        list.Groups[0].IsSelected = true;
        s.Shot("03-worth-a-look");
        s.Vm.FreeUpSelectedCommand.Execute(null);
        var sheet = s.Vm.Sheet!;
        Assert.True(sheet.NeedsReviewTick);
        Assert.False(sheet.CanConfirm);
        s.Shot("04-confirm-review");
        sheet.Reviewed = true;
        Assert.True(sheet.CanConfirm);
    }

    [AvaloniaFact]
    public async Task Search_filters_and_hiding_removes_an_item_for_good()
    {
        using var s = new Screen();
        await s.ScanAsync();
        s.Vm.OpenTier(Tier.Restorable);
        var list = s.Vm.OpenList!;
        list.Search = "nuget";
        Assert.Single(list.Groups, g => g.IsVisible);
        var item = list.Groups.First(g => g.IsVisible).Items.First(i => i.IsVisible);
        string id = item.Finding.Id;
        item.HideCommand.Execute(null);
        Assert.Contains(id, s.Vm.UserSettings.HiddenIds);
        await s.ScanAsync();
        Assert.DoesNotContain(s.Vm.Result!.Findings, f => f.Id == id);
    }

    [AvaloniaFact]
    public async Task Windows_page_measures_then_runs_a_task()
    {
        using var s = new Screen();
        await s.ScanAsync();
        s.Vm.ShowSystemCommand.Execute(null);
        var page = s.Vm.System;
        Assert.True(page.HasItems);
        Assert.Contains(page.Items, i => i.SizeText == "not measured yet");
        s.Shot("05-windows");
        await page.AnalyzeCommand.ExecuteAsync(null);
        Assert.True(page.Analyzed);
        Assert.DoesNotContain(page.Items, i => i.SizeText == "not measured yet");
        var item = page.Items.First(i => i.Finding.Action.Task == Elevation.SystemTaskIds.PreviousWindows);
        await item.RunCommand.ExecuteAsync(null);
        Assert.True(item.Done);
        s.Shot("05-windows-after");
    }

    [AvaloniaFact]
    public async Task Store_edition_hands_windows_files_to_settings()
    {
        using var s = new Screen(canElevate: false);
        await s.ScanAsync();
        s.Vm.ShowSystemCommand.Execute(null);
        Assert.False(s.Vm.System.CanElevate);
        Assert.Contains("Microsoft Store", s.Vm.System.Banner, StringComparison.Ordinal);
        Assert.All(s.Vm.System.Items, i => Assert.NotEqual(ActionKind.SystemTask, i.Finding.Action.Kind));
        s.Shot("05-windows-store-edition");
    }

    [AvaloniaFact]
    public async Task Apps_insights_and_settings_render()
    {
        using var s = new Screen();
        await s.ScanAsync();
        s.Vm.ShowAppsCommand.Execute(null);
        Assert.True(s.Vm.Apps.HasUnused);
        Assert.True(s.Vm.Apps.HasStartup);
        var spotify = s.Vm.Apps.Startup.First(a => a.Name == "Spotify");
        spotify.IsEnabled = false;
        Assert.False(s.Vm.Services.Startup.List().First(a => a.Name == "Spotify").Enabled);
        s.Shot("06-apps");
        s.Vm.ShowInsightsCommand.Execute(null);
        Assert.True(s.Vm.Insights.HasKinds);
        Assert.True(s.Vm.Insights.HasAdvice);
        s.Shot("07-insights");
        s.Vm.ShowSettingsCommand.Execute(null);
        s.Shot("08-settings");
    }

    [AvaloniaFact]
    public async Task Report_only_policy_shows_why_and_removes_nothing()
    {
        using var s = new Screen(policy: new ArkCleanupPolicy { ReportOnly = true, Managed = true });
        await s.ScanAsync();
        Assert.True(s.Vm.IsManaged);
        s.Shot("09-managed-report-only");
        s.Vm.Cards[0].OpenCommand.Execute(null);
        Assert.False(s.Vm.Sheet!.CanConfirm);
    }

    [AvaloniaFact]
    public async Task Microsoft_Store_screenshots()
    {
        using var s = new Screen(1920, 1080);
        await s.ScanAsync();
        s.Shot("1-clean", "store");
        s.Vm.OpenTier(Tier.Restorable);
        var list = s.Vm.OpenList!;
        foreach (var g in list.Groups.Take(3)) g.IsExpanded = true;
        list.Groups[0].IsSelected = true;
        s.Shot("2-easy-to-get-back", "store");
        s.Vm.ShowSystemCommand.Execute(null);
        await s.Vm.System.AnalyzeCommand.ExecuteAsync(null);
        s.Shot("3-windows", "store");
        s.Vm.ShowAppsCommand.Execute(null);
        s.Shot("4-apps", "store");
        s.Vm.ShowInsightsCommand.Execute(null);
        s.Shot("5-insights", "store");
    }

    [AvaloniaFact]
    public async Task Microsoft_Store_screenshot_dark()
    {
        using var s = new Screen(1920, 1080, dark: true);
        await s.ScanAsync();
        s.Shot("6-clean-dark", "store");
    }
}
