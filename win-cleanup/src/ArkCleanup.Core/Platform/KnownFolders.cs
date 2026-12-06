namespace ArkCleanup.Platform;

/// <summary>The roots every rule is written against.</summary>
public enum Root
{
    UserProfile,
    LocalAppData,
    RoamingAppData,
    LocalLow,
    Temp,
    ProgramData,
    Windows,
    SystemDrive,
    ProgramFiles,
    ProgramFilesX86,
    Downloads,
    Documents,
    Desktop,
    Pictures,
    Videos,
    Music,
    /// <summary>An app's own install folder found on this machine (e.g. Steam's), by name in <see cref="KnownFolders.AppRoots"/>.</summary>
    App,
}

/// <summary>
/// Where things are on this machine. On Windows this comes from the shell's known-folder API (so a
/// redirected Downloads or Documents is honoured); in tests and in the sample it is a folder that
/// mirrors a Windows profile. Every rule resolves through here and nowhere else.
/// </summary>
public sealed record KnownFolders
{
    public required string UserProfile { get; init; }
    public required string LocalAppData { get; init; }
    public required string RoamingAppData { get; init; }
    public required string LocalLow { get; init; }
    public required string Temp { get; init; }
    public required string ProgramData { get; init; }
    public required string Windows { get; init; }
    /// <summary>"C:\" on a normal machine.</summary>
    public required string SystemDrive { get; init; }
    public required string ProgramFiles { get; init; }
    public required string ProgramFilesX86 { get; init; }
    public required string Downloads { get; init; }
    public required string Documents { get; init; }
    public required string Desktop { get; init; }
    public required string Pictures { get; init; }
    public required string Videos { get; init; }
    public required string Music { get; init; }
    /// <summary>OneDrive folders signed in on this PC (personal and work or school), possibly none.</summary>
    public IReadOnlyList<string> CloudRoots { get; init; } = [];
    /// <summary>The user's name as Windows knows it (for messages and the audit log).</summary>
    public string UserName { get; init; } = Environment.UserName;
    /// <summary>Install folders of apps whose clutter lives next to them, e.g. "Steam" → C:\Program Files (x86)\Steam.</summary>
    public IReadOnlyDictionary<string, string> AppRoots { get; init; } = new Dictionary<string, string>();

    public string Get(Root root) => root switch
    {
        Root.UserProfile => UserProfile,
        Root.LocalAppData => LocalAppData,
        Root.RoamingAppData => RoamingAppData,
        Root.LocalLow => LocalLow,
        Root.Temp => Temp,
        Root.ProgramData => ProgramData,
        Root.Windows => Windows,
        Root.SystemDrive => SystemDrive,
        Root.ProgramFiles => ProgramFiles,
        Root.ProgramFilesX86 => ProgramFilesX86,
        Root.Downloads => Downloads,
        Root.Documents => Documents,
        Root.Desktop => Desktop,
        Root.Pictures => Pictures,
        Root.Videos => Videos,
        Root.Music => Music,
        _ => throw new ArgumentOutOfRangeException(nameof(root)),
    };

    /// <summary>The base folder of a rule, or null when the rule's app is not on this machine.</summary>
    public string? Base(Root root, string? appRoot) =>
        root == Root.App ? (appRoot is not null && AppRoots.TryGetValue(appRoot, out var p) ? p : null) : Get(root);

    /// <summary>
    /// A Windows-shaped tree under <paramref name="baseDir"/>: baseDir/C/Users/name/AppData/Local, ….
    /// Used by the tests, the sample and when the app runs on a developer's Mac or Linux box.
    /// </summary>
    public static KnownFolders Rooted(string baseDir, string userName = "Alex")
    {
        string c = Path.Combine(baseDir, "C");
        string home = Path.Combine(c, "Users", userName);
        string local = Path.Combine(home, "AppData", "Local");
        return new KnownFolders
        {
            UserProfile = home,
            LocalAppData = local,
            RoamingAppData = Path.Combine(home, "AppData", "Roaming"),
            LocalLow = Path.Combine(home, "AppData", "LocalLow"),
            Temp = Path.Combine(local, "Temp"),
            ProgramData = Path.Combine(c, "ProgramData"),
            Windows = Path.Combine(c, "Windows"),
            SystemDrive = c,
            ProgramFiles = Path.Combine(c, "Program Files"),
            ProgramFilesX86 = Path.Combine(c, "Program Files (x86)"),
            Downloads = Path.Combine(home, "Downloads"),
            Documents = Path.Combine(home, "Documents"),
            Desktop = Path.Combine(home, "Desktop"),
            Pictures = Path.Combine(home, "Pictures"),
            Videos = Path.Combine(home, "Videos"),
            Music = Path.Combine(home, "Music"),
            CloudRoots = [Path.Combine(home, "OneDrive")],
            UserName = userName,
        };
    }

    /// <summary>Joins a rule's backslash-separated relative path onto a root, on any OS.</summary>
    public string Resolve(Root root, string relative) => Join(Get(root), relative);

    /// <summary>Joins a backslash-separated relative path onto any base, on any OS.</summary>
    public static string Join(string basePath, string relative)
    {
        if (string.IsNullOrEmpty(relative)) return basePath;
        var parts = relative.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        return Path.Combine([basePath, .. parts]);
    }
}
