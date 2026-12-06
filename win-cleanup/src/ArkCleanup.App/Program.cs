using Avalonia;
using ArkCleanup.Windows;

namespace ArkCleanup.App;

internal static class Program
{
    /// <summary>Command-line switches the app understands (everything else is ignored).</summary>
    internal static bool SampleRequested { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        // The elevated helper: same executable, no window. See ArkCleanup.Windows/WindowsPlatform.cs (ElevationLauncher).
        if (args.Length == 2 && args[0] == "--elevated")
        {
            if (!OperatingSystem.IsWindows()) return 6;
            return ElevatedHost.RunAsync(args[1]).GetAwaiter().GetResult();
        }
        SampleRequested = args.Contains("--sample", StringComparer.OrdinalIgnoreCase);
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
