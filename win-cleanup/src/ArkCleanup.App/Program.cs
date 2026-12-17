using Avalonia;
using ArkCleanup.App.Services;
using ArkCleanup.Moving;
using ArkCleanup.Windows;

namespace ArkCleanup.App;

/// <summary>What one start of ArkCleanup.exe does, from its command line.</summary>
internal enum StartMode
{
    /// <summary>The app, with its window.</summary>
    Window,
    /// <summary>The elevated helper: no window (ArkCleanup.Windows, ElevationLauncher).</summary>
    Elevated,
    /// <summary>One quiet run of Back up by itself for the scheduled task (<see cref="BackupTask.Switch"/>): no window.</summary>
    Backup,
    /// <summary>Nothing at all: <see cref="BackupTask.Switch"/> where it cannot apply (not Windows, or the sample PC).</summary>
    Nothing,
}

internal static class Program
{
    /// <summary>Command-line switches the app understands (everything else is ignored).</summary>
    internal static bool SampleRequested { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        switch (Decide(args, OperatingSystem.IsWindows()))
        {
            // The elevated helper: same executable, no window. See ArkCleanup.Windows/WindowsPlatform.cs (ElevationLauncher).
            case StartMode.Elevated:
                if (!OperatingSystem.IsWindows()) return 6;
                return ElevatedHost.RunAsync(args[1]).GetAwaiter().GetResult();
            case StartMode.Backup:
                return OperatingSystem.IsWindows() ? QuietBackup.Run() : 0;
            case StartMode.Nothing:
                return 0;
        }
        SampleRequested = args.Contains("--sample", StringComparer.OrdinalIgnoreCase);
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>
    /// What a start does. <see cref="BackupTask.Switch"/> (the scheduled task's) never opens a window: on Windows it is
    /// one quiet run, and with the sample PC asked for, or anywhere but Windows, it does nothing (the sample's files
    /// and drives are pretend, and only the real PC backs up by itself).
    /// </summary>
    internal static StartMode Decide(IReadOnlyList<string> args, bool windows)
    {
        if (args.Count == 2 && args[0] == "--elevated") return StartMode.Elevated;
        if (args.Contains(BackupTask.Switch, StringComparer.OrdinalIgnoreCase))
            return windows && !args.Contains("--sample", StringComparer.OrdinalIgnoreCase) ? StartMode.Backup : StartMode.Nothing;
        return StartMode.Window;
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
