using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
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
/// The named pipe between the app and its elevated helper: its name, the app's end and the helper's end.
/// </summary>
/// <remarks>
/// Neither end uses <see cref="PipeOptions.CurrentUserOnly"/>. .NET checks that option by comparing the pipe's owner with
/// <see cref="WindowsIdentity.Owner"/>, and for an elevated administrator that is the Administrators group, never the user
/// who made the pipe: the helper always refused the app's pipe and quit (seen on Windows 11, 2026-12-22). Instead the app's
/// end lets in only this Windows user and elevated administrators, and the helper checks that the process at the other end
/// runs this same program file, which a same-user process merely guessing the pipe name does not.
/// </remarks>
public static class ElevationPipe
{
    public const string Prefix = "ARK-Cleanup-";

    public static string NewName() => Prefix + Guid.NewGuid().ToString("N");

    /// <summary>The app's end. One connection; this Windows user (and, for a person who typed an administrator's password, elevated administrators) only.</summary>
    public static NamedPipeServerStream CreateServer(string name)
    {
        using var me = WindowsIdentity.GetCurrent();
        var user = me.User ?? throw new InvalidOperationException("This Windows user has no SID.");
        var security = new PipeSecurity();
        security.SetOwner(user);
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
    }

    /// <summary>The helper's end: connects, then refuses a pipe that this same program did not make.</summary>
    public static async Task<NamedPipeClientStream> ConnectToAppAsync(string name, CancellationToken cancel)
    {
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await client.ConnectAsync(cancel).ConfigureAwait(false);
            if (!Native.GetNamedPipeServerProcessId(client.SafePipeHandle.DangerousGetHandle(), out uint pid))
                throw new IOException("Could not tell which program made the pipe.", Marshal.GetLastPInvokeError());
            string? mine = Environment.ProcessPath;
            string? theirs = ProcessImage(pid);
            if (mine is null || theirs is null || !SameFile(mine, theirs))
                throw new UnauthorizedAccessException("The pipe was not made by ARK Cleanup.");
            return client;
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>The program file a process runs, or null when it cannot be read.</summary>
    internal static unsafe string? ProcessImage(uint pid)
    {
        nint process = Native.OpenProcess(Native.ProcessQueryLimitedInformation, false, pid);
        if (process == 0) return null;
        try
        {
            var buffer = new char[32768];
            uint length = (uint)buffer.Length;
            fixed (char* p = buffer)
                return Native.QueryFullProcessImageName(process, 0, p, ref length) ? new string(buffer, 0, (int)length) : null;
        }
        finally { Native.CloseHandle(process); }
    }

    /// <summary>Whether two paths name the same file (same volume and file index), however they are spelled.</summary>
    internal static bool SameFile(string a, string b)
    {
        static (uint, uint, uint)? Id(string path)
        {
            using var h = Native.CreateFile(path, Native.FileReadAttributes, Native.ShareAll, 0, Native.OpenExisting, 0, 0);
            if (h.IsInvalid || !Native.GetFileInformationByHandle(h, out var info)) return null;
            return (info.VolumeSerialNumber, info.FileIndexHigh, info.FileIndexLow);
        }
        var x = Id(a);
        return x is not null && x == Id(b);
    }
}

/// <summary>
/// Starts the elevated helper (this same program with --elevated) through a UAC prompt and connects to it
/// over a named pipe (<see cref="ElevationPipe"/>). One prompt serves every task of the session.
/// </summary>
public static class ElevationLauncher
{
    /// <summary>Null when the person said No at the UAC prompt.</summary>
    public static async Task<ElevationSession?> StartAsync(string exePath, CancellationToken cancel)
    {
        string pipe = ElevationPipe.NewName();
        var server = ElevationPipe.CreateServer(pipe);
        try
        {
            var psi = new ProcessStartInfo(exePath) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            psi.ArgumentList.Add("--elevated");
            psi.ArgumentList.Add(pipe);
            Process? helper;
            try { helper = Process.Start(psi); }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { await server.DisposeAsync().ConfigureAwait(false); return null; }   // ERROR_CANCELLED
            using var _ = helper;
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            wait.CancelAfter(TimeSpan.FromMinutes(2));
            Task connecting = server.WaitForConnectionAsync(wait.Token);
            if (helper is not null)
            {
                // A helper that stops before it connects is reported at once, not after the two minutes.
                Task exited = helper.WaitForExitAsync(wait.Token);
                if (await Task.WhenAny(connecting, exited).ConfigureAwait(false) != connecting && helper.HasExited)
                {
                    await wait.CancelAsync().ConfigureAwait(false);
                    try { await connecting.ConfigureAwait(false); } catch (OperationCanceledException) { }
                    throw new IOException(HelperStopped(helper.ExitCode));
                }
            }
            await connecting.ConfigureAwait(false);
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

    /// <summary>Plain words for the helper's exit code (<see cref="ElevatedHost"/>).</summary>
    internal static string HelperStopped(int code) => code switch
    {
        ElevatedHost.NotAdministrator => "The administrator helper did not get administrator rights.",
        ElevatedHost.CouldNotConnect => "The administrator helper could not reach ARK Cleanup.",
        _ => $"The administrator helper stopped before it answered (code {code}).",
    };
}

/// <summary>What the elevated copy of ARK Cleanup does: connect back, serve tasks, exit. No window.</summary>
public static class ElevatedHost
{
    public const int Failed = 1, BadPipeName = 2, CouldNotConnect = 3, NotAdministrator = 5;

    /// <summary>Never throws: a hidden elevated process that crashed would leave only a Windows error report.</summary>
    public static async Task<int> RunAsync(string pipeName)
    {
        if (pipeName.Length > 80 || !pipeName.StartsWith(ElevationPipe.Prefix, StringComparison.Ordinal)) return BadPipeName;
        if (!WindowsEdition.IsAdministrator()) return NotAdministrator;
        NamedPipeClientStream client;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            client = await ElevationPipe.ConnectToAppAsync(pipeName, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception) { return CouldNotConnect; }
        try
        {
            await using (client.ConfigureAwait(false))
            {
                var platform = WindowsPlatform.Create();
                var worker = new ElevatedWorker(platform.Tasks(), platform.Policy, platform.Audit);
                await worker.ServeAsync(client).ConfigureAwait(false);
            }
            return 0;
        }
        catch (Exception) { return Failed; }
    }
}
