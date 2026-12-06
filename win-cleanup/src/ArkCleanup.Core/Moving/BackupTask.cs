using System.Security;

namespace ArkCleanup.Moving;

/// <summary>
/// The scheduled task that wakes Back up by itself on Windows (move-spec/SPEC.md: "a per-user scheduled task with
/// 'start only on AC power' unless onBattery; same quick checks"). It runs as the signed-in person, never elevated,
/// at sign-in and every 15 minutes: `ArkCleanup.exe --backup`, which reads backup.json and the clock and exits at
/// once when no run is due (auto_due allows one an hour, sooner only to try again after a failure). The definition
/// is built here so it can be tested anywhere; ArkCleanup.Windows hands it to Task Scheduler.
/// Task Scheduler has one list of names for the whole PC, so each person's task carries their SID in its name, and it
/// sits at the top level, where a person without administrator rights may register a task of their own.
/// </summary>
public static class BackupTask
{
    public const string Prefix = "ARK Cleanup - Back up by itself";
    public const string Switch = "--backup";

    /// <summary>"ARK Cleanup - Back up by itself - S-1-5-21-…": one task per person on a shared PC.</summary>
    public static string NameFor(string userSid) => Prefix + " - " + userSid;

    /// <param name="exe">The app's own executable.</param>
    /// <param name="userSid">The person's SID: the task belongs to them and runs only while they are signed in.</param>
    /// <param name="onBattery">"Also on battery (above 40%)": without it Windows starts the task only on AC power.</param>
    /// <param name="needsNetwork">False for a drive on this PC (plugged in, or a cloud folder its sync app uploads).</param>
    /// <param name="atSignIn">Also run a couple of minutes after sign-in (left out when Windows refuses that trigger).</param>
    public static string Xml(string exe, string userSid, bool onBattery, bool needsNetwork, bool atSignIn = true)
    {
        static string E(string s) => SecurityElement.Escape(s) ?? "";
        static string B(bool b) => b ? "true" : "false";
        string signIn = atSignIn
            ? $"""
                    <LogonTrigger>
                      <Enabled>true</Enabled>
                      <UserId>{E(userSid)}</UserId>
                      <Delay>PT2M</Delay>
                    </LogonTrigger>

               """
            : "";
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>Copies new photos and videos to the drive you chose in ARK Cleanup and checks every copy. Turn it off in ARK Cleanup, under Back up by itself.</Description>
                <URI>\{E(NameFor(userSid))}</URI>
              </RegistrationInfo>
              <Triggers>
            {signIn}    <TimeTrigger>
                  <Repetition>
                    <Interval>PT15M</Interval>
                    <StopAtDurationEnd>false</StopAtDurationEnd>
                  </Repetition>
                  <StartBoundary>2026-01-01T00:07:00</StartBoundary>
                  <Enabled>true</Enabled>
                </TimeTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{E(userSid)}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>LeastPrivilege</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>{B(!onBattery)}</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>true</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>{B(needsNetwork)}</RunOnlyIfNetworkAvailable>
                <IdleSettings>
                  <StopOnIdleEnd>false</StopOnIdleEnd>
                  <RestartOnIdle>false</RestartOnIdle>
                </IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <WakeToRun>false</WakeToRun>
                <ExecutionTimeLimit>PT8H</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{E(exe)}</Command>
                  <Arguments>{Switch}</Arguments>
                </Exec>
              </Actions>
            </Task>
            """;
    }
}
