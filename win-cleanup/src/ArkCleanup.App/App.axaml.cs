using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using ArkCleanup.App.Services;
using ArkCleanup.App.ViewModels;
using ArkCleanup.Settings;

namespace ArkCleanup.App;

public partial class App : Application
{
    /// <summary>Tests set this to run the app against a sample PC of their own.</summary>
    internal static AppServices? ServicesOverride { get; set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var services = ServicesOverride ?? AppServices.Create(Program.SampleRequested);
            var vm = CreateViewModel(services);
            desktop.MainWindow = new MainWindow { DataContext = vm, AutoScan = true, AutoBackup = true };
        }
        base.OnFrameworkInitializationCompleted();
    }

    internal MainViewModel CreateViewModel(AppServices services)
    {
        var vm = new MainViewModel(services) { ApplyTheme = SetTheme };
        SetTheme(vm.UserSettings.Theme);
        return vm;
    }

    public void SetTheme(ThemeChoice choice) => RequestedThemeVariant = choice switch
    {
        ThemeChoice.Light => ThemeVariant.Light,
        ThemeChoice.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };
}
