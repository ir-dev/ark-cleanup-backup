using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using Microsoft.Win32;
using ArkCleanup.Audit;
using ArkCleanup.Elevation;
using ArkCleanup.Inspection;
using ArkCleanup.Platform;
using ArkCleanup.Policy;
using ArkCleanup.Scanning;

namespace ArkCleanup.Windows;

/// <summary>Everything the app and the CLI need on Windows, created in one place.</summary>
public sealed class WindowsPlatform
{
    public required KnownFolders Folders { get; init; }
    public required WindowsFileFacts Facts { get; init; }
    public required WindowsShell Shell { get; init; }
    public required ArkCleanupPolicy Policy { get; init; }
    public required EditionInfo Edition { get; init; }
    public required AuditLog Audit { get; init; }
    public required WindowsSystemInspector Inspector { get; init; }
    public required WindowsStartupApps Startup { get; init; }
    public required string DataDir { get; init; }

    public static WindowsPlatform Create()
    {
        var folders = WindowsFolders.Detect();
        var facts = new WindowsFileFacts();
        var policy = LoadPolicy();
        var edition = WindowsEdition.Detect();
        string data = Path.Combine(folders.LocalAppData, "ARK Cleanup");
        var audit = new AuditLog(Path.Combine(data, "audit"), policy.AuditLogPath, EventLogSink.TryCreate(), edition.Label);
        return new WindowsPlatform
        {
            Folders = folders,
            Facts = facts,
            Shell = new WindowsShell(),
            Policy = policy,
            Edition = edition,
            Audit = audit,
            Inspector = new WindowsSystemInspector(folders, facts, edition, policy),
            Startup = new WindowsStartupApps(edition, folders),
            DataDir = data,
        };
    }

    public static ArkCleanupPolicy LoadPolicy() =>
        ArkCleanupPolicy.Load(new RegistryPolicySource(RegistryHive.LocalMachine), new RegistryPolicySource(RegistryHive.CurrentUser));

    public ISystemTaskRunner Tasks() => new WindowsSystemTasks(Folders, Facts, Policy);
}

/// <summary>
/// Starts the elevated helper (this same program with --elevated) through a UAC prompt and connects to it
/// over a named pipe that only the same Windows user can open. One prompt serves every task of the session.
/// </summary>
public static class ElevationLauncher
{
    /// <summary>Null when the person said No at the UAC prompt.</summary>
    public static async Task<ElevationSession?> StartAsync(string exePath, CancellationToken cancel)
    {
        string pipe = "ARK-Cleanup-" + Guid.NewGuid().ToString("N");
        var server = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            var psi = new ProcessStartInfo(exePath) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            psi.ArgumentList.Add("--elevated");
            psi.ArgumentList.Add(pipe);
            try { Process.Start(psi)?.Dispose(); }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { await server.DisposeAsync().ConfigureAwait(false); return null; }   // ERROR_CANCELLED
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            wait.CancelAfter(TimeSpan.FromMinutes(2));
            await server.WaitForConnectionAsync(wait.Token).ConfigureAwait(false);
            var session = new ElevationSession(server);
            if (!await session.HandshakeAsync(wait.Token).ConfigureAwait(false)) throw new IOException("The administrator helper did not answer.");
            return session;
        }
        catch
        {
            await server.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}

/// <summary>What the elevated copy of ARK Cleanup does: connect back, serve tasks, exit. No window.</summary>
public static class ElevatedHost
{
    public static async Task<int> RunAsync(string pipeName)
    {
        if (pipeName.Length > 80 || !pipeName.StartsWith("ARK-Cleanup-", StringComparison.Ordinal)) return 2;
        if (!WindowsEdition.IsAdministrator()) return 5;
        var platform = WindowsPlatform.Create();
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await client.ConnectAsync(timeout.Token).ConfigureAwait(false);
        var worker = new ElevatedWorker(platform.Tasks(), platform.Policy, platform.Audit);
        await worker.ServeAsync(client).ConfigureAwait(false);
        return 0;
    }
}
