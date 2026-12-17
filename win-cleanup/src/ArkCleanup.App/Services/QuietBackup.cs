using System.Runtime.Versioning;
using ArkCleanup.Moving;
using ArkCleanup.Windows;

namespace ArkCleanup.App.Services;

/// <summary>
/// <c>ArkCleanup.exe --backup</c>, as the scheduled task starts it (<see cref="BackupTask"/>): one run of Back up by
/// itself, with no window, as the signed-in person. It reads backup.json and the clock first and ends at once when no
/// run is due (<see cref="BackupRunner.IsDue"/>); otherwise the run asks auto_may_run itself and stops cleanly when its
/// conditions go. What it did is in backup.json for the screen to show. Never throws: the next start tries again.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class QuietBackup
{
    public static int Run()
    {
        try
        {
            var w = WindowsPlatform.Create();
            var store = new MoveStore(w.DataDir);
            // The task follows the policy even while the app is not opened: once the organisation turns the backup off,
            // it removes itself (Task Scheduler is asked only when something changed).
            BackupScheduler.Sync(store, new WindowsBackupSchedule(w.Edition, Environment.ProcessPath), w.Policy, Environment.ProcessPath ?? "");
            if (!BackupRunner.IsDue(store, TimeProvider.System)) return 0;
            var runner = new BackupRunner(new BackupOptions
            {
                Store = store, Drives = new WindowsDriveService(w.Policy, w.Shell), Profile = w.Folders.UserProfile, Facts = w.Facts, Audit = w.Audit.Write,
            });
            runner.RunAsync(byHand: false, progress: null, CancellationToken.None).GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception) { return 1; }
    }
}
