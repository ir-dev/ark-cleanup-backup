namespace ArkCleanup.Inspection;

/// <summary>An app that starts when the person signs in.</summary>
public sealed record StartupApp(string Id, string Name, string Command, string Publisher, string Scope, bool Enabled, bool CanToggle)
{
    /// <summary>Why it cannot be switched here (machine-wide entry, Store edition), when it cannot.</summary>
    public string? WhyNot { get; init; }
}

/// <summary>Lists sign-in apps and switches them the way Task Manager does (reversible; nothing is deleted).</summary>
public interface IStartupApps
{
    IReadOnlyList<StartupApp> List();
    void SetEnabled(StartupApp app, bool enabled);
    /// <summary>Windows' own page for the entries ARK Cleanup cannot switch.</summary>
    string SettingsUri { get; }
}

public sealed class SampleStartupApps : IStartupApps
{
    private readonly List<StartupApp> _apps =
    [
        new("run:Spotify", "Spotify", @"C:\Users\Alex\AppData\Roaming\Spotify\Spotify.exe /minimized", "Spotify AB", "You", true, true),
        new("run:Discord", "Discord", @"C:\Users\Alex\AppData\Local\Discord\Update.exe --processStart Discord.exe", "Discord Inc.", "You", true, true),
        new("run:Teams", "Microsoft Teams", "ms-teams.exe msteams:system-initiated", "Microsoft Corporation", "You", true, true),
        new("hklm:SecurityHealth", "Windows Security notification icon", @"%windir%\system32\SecurityHealthSystray.exe", "Microsoft Corporation", "Everyone", true, false) { WhyNot = "Set for everyone on this PC" },
        new("run:Steam", "Steam", @"C:\Program Files (x86)\Steam\steam.exe -silent", "Valve", "You", false, true),
    ];

    public IReadOnlyList<StartupApp> List() => _apps.ToList();

    public void SetEnabled(StartupApp app, bool enabled)
    {
        int i = _apps.FindIndex(a => a.Id == app.Id);
        if (i >= 0 && _apps[i].CanToggle) _apps[i] = _apps[i] with { Enabled = enabled };
    }

    public string SettingsUri => "ms-settings:startupapps";
}
