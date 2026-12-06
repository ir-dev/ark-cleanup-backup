using ArkCleanup.Platform;

namespace ArkCleanup.Catalogue;

/// <summary>"Which app does this belong to?" in the words people use, and which process to close first.</summary>
public static class Owners
{
    /// <summary>Folder or package name (lower case) → the name people know.</summary>
    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["google"] = "Google", ["chrome"] = "Google Chrome", ["microsoft"] = "Microsoft", ["edge"] = "Microsoft Edge",
        ["bravesoftware"] = "Brave", ["brave-browser"] = "Brave", ["mozilla"] = "Firefox", ["firefox"] = "Firefox", ["vivaldi"] = "Vivaldi",
        ["opera software"] = "Opera", ["code"] = "Visual Studio Code", ["code - insiders"] = "Visual Studio Code Insiders",
        ["cursor"] = "Cursor", ["windsurf"] = "Windsurf", ["vscodium"] = "VSCodium", ["slack"] = "Slack", ["discord"] = "Discord",
        ["spotify"] = "Spotify", ["zoom"] = "Zoom", ["teams"] = "Microsoft Teams", ["msteams"] = "Microsoft Teams",
        ["msteams_8wekyb3d8bbwe"] = "Microsoft Teams", ["whatsapp"] = "WhatsApp", ["5319275a.whatsappdesktop"] = "WhatsApp",
        ["telegram desktop"] = "Telegram", ["notion"] = "Notion", ["figma"] = "Figma", ["postman"] = "Postman", ["obsidian"] = "Obsidian",
        ["github desktop"] = "GitHub Desktop", ["githubdesktop"] = "GitHub Desktop", ["docker"] = "Docker Desktop", ["claude"] = "Claude",
        ["anthropicclaude"] = "Claude", ["chatgpt"] = "ChatGPT", ["openai.chatgpt-desktop"] = "ChatGPT", ["steam"] = "Steam",
        ["epicgameslauncher"] = "Epic Games Launcher", ["adobe"] = "Adobe", ["nvidia"] = "NVIDIA graphics", ["nvidia corporation"] = "NVIDIA",
        ["amd"] = "AMD graphics", ["intel"] = "Intel", ["jetbrains"] = "JetBrains IDEs", ["visualstudio"] = "Visual Studio",
        ["onedrive"] = "OneDrive", ["packages"] = "Windows Store apps", ["crashdumps"] = "App crash dumps", ["temp"] = "Windows temporary files",
        ["npm-cache"] = "npm (JavaScript packages)", ["yarn"] = "Yarn (JavaScript packages)", ["pnpm"] = "pnpm (JavaScript packages)",
        ["pip"] = "pip (Python packages)", ["uv"] = "uv (Python packages)", ["nuget"] = "NuGet (.NET packages)", [".nuget"] = "NuGet (.NET packages)",
        [".gradle"] = "Gradle (Android/Java)", [".m2"] = "Maven (Java)", [".cargo"] = "Rust packages", ["go-build"] = "Go",
        [".android"] = "Android emulator", ["android"] = "Android SDK", ["unity"] = "Unity", ["unrealengine"] = "Unreal Engine",
        ["electron"] = "Electron", ["ms-playwright"] = "Playwright browsers", ["huggingface"] = "Hugging Face models",
        ["microsoft.windowsterminal_8wekyb3d8bbwe"] = "Windows Terminal", ["microsoft.windowsstore_8wekyb3d8bbwe"] = "Microsoft Store",
        ["spotifyab.spotifymusic_zpdnekdrzrea0"] = "Spotify", ["microsoft.desktopappinstaller_8wekyb3d8bbwe"] = "winget (Windows Package Manager)",
        ["microsoft.windows.photos_8wekyb3d8bbwe"] = "Photos", ["microsoft.zunevideo_8wekyb3d8bbwe"] = "Films & TV",
        ["microsoft.windowscommunicationsapps_8wekyb3d8bbwe"] = "Mail and Calendar", ["microsoft.outlookforwindows_8wekyb3d8bbwe"] = "Outlook (new)",
        ["microsoft.xboxapp_8wekyb3d8bbwe"] = "Xbox", ["microsoft.gamingapp_8wekyb3d8bbwe"] = "Xbox", ["microsoftteams_8wekyb3d8bbwe"] = "Microsoft Teams (personal)",
        ["d3dscache"] = "DirectX", ["obs-studio"] = "OBS Studio", ["dropbox"] = "Dropbox", ["battle.net"] = "Battle.net",
        ["riot games"] = "Riot Games", ["ubisoft game launcher"] = "Ubisoft Connect", ["ea desktop"] = "EA app", ["electronic arts"] = "EA app",
        ["downloads"] = "Downloads", ["desktop"] = "Desktop", ["documents"] = "Documents", ["videos"] = "Videos", ["pictures"] = "Pictures", ["music"] = "Music",
        ["onedrive - personal"] = "OneDrive", ["1password"] = "1Password", ["bitwarden"] = "Bitwarden", ["signal"] = "Signal", ["skype"] = "Skype",
        ["webex"] = "Webex", ["evernote"] = "Evernote", ["todoist"] = "Todoist", ["loom"] = "Loom", ["canva"] = "Canva", ["miro"] = "Miro",
        ["lm studio"] = "LM Studio", ["ollama"] = "Ollama", ["insomnia"] = "Insomnia", ["mongodb compass"] = "MongoDB Compass",
        ["azure data studio"] = "Azure Data Studio", ["azuredatastudio"] = "Azure Data Studio", ["vlc"] = "VLC", ["gimp"] = "GIMP",
    };

    /// <summary>Owner name → processes that hold its files while running.</summary>
    private static readonly Dictionary<string, string[]> Processes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Google Chrome"] = ["chrome"], ["Microsoft Edge"] = ["msedge"], ["Brave"] = ["brave"], ["Firefox"] = ["firefox"], ["Vivaldi"] = ["vivaldi"],
        ["Opera"] = ["opera"], ["Visual Studio Code"] = ["Code"], ["Visual Studio Code Insiders"] = ["Code - Insiders"], ["Cursor"] = ["Cursor"],
        ["Windsurf"] = ["Windsurf"], ["Slack"] = ["slack"], ["Discord"] = ["Discord"], ["Spotify"] = ["Spotify"], ["Zoom"] = ["Zoom"],
        ["Microsoft Teams"] = ["ms-teams", "Teams"], ["WhatsApp"] = ["WhatsApp"], ["Telegram"] = ["Telegram"], ["Notion"] = ["Notion"],
        ["Figma"] = ["Figma"], ["Postman"] = ["Postman"], ["Obsidian"] = ["Obsidian"], ["GitHub Desktop"] = ["GitHubDesktop"],
        ["Claude"] = ["claude"], ["ChatGPT"] = ["ChatGPT"], ["Steam"] = ["steam"], ["Epic Games Launcher"] = ["EpicGamesLauncher"],
        ["Signal"] = ["Signal"], ["Skype"] = ["Skype"], ["1Password"] = ["1Password"], ["Bitwarden"] = ["Bitwarden"],
        ["Azure Data Studio"] = ["azuredatastudio"], ["MongoDB Compass"] = ["MongoDBCompass"], ["Webex"] = ["webexmta", "CiscoCollabHost"],
    };

    /// <summary>Vendor folders whose next segment names the actual app.</summary>
    private static readonly HashSet<string> Vendors = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Google", "Mozilla", "Packages", "JetBrains", "Adobe", "NVIDIA Corporation", "BraveSoftware", "Opera Software",
        "Programs", "Apple Computer", "Apple", "Yandex", "Riot Games", "Electronic Arts", "Ubisoft", "Intel", "AMD", "Unity",
    };

    public static string Pretty(string name)
    {
        if (Known.TryGetValue(name, out var known)) return known;
        // Store package family names look like "Publisher.AppName_hash": keep AppName.
        int us = name.LastIndexOf('_');
        string stem = us > 0 && name.Length - us == 14 ? name[..us] : name;
        if (Known.TryGetValue(stem, out known)) return known;
        int dot = stem.LastIndexOf('.');
        if (dot > 0 && dot < stem.Length - 1 && stem.Contains('.', StringComparison.Ordinal))
        {
            string tail = stem[(dot + 1)..];
            return Known.TryGetValue(tail, out known) ? known : SplitCamel(tail);
        }
        return name;
    }

    private static string SplitCamel(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length + 4);
        for (int i = 0; i < s.Length; i++)
        {
            if (i > 0 && char.IsUpper(s[i]) && char.IsLower(s[i - 1])) sb.Append(' ');
            sb.Append(s[i]);
        }
        return sb.ToString();
    }

    /// <summary>The app, tool or folder a person would say this path belongs to.</summary>
    public static string Of(string path, KnownFolders f)
    {
        foreach (var (root, rest) in AppDataRoots(f))
        {
            if (!PathUtil.IsUnder(path, root)) continue;
            var parts = PathUtil.Segments(PathUtil.Relative(root, path));
            if (parts.Length == 0) return rest;
            string first = parts[0];
            if (Vendors.Contains(first) && parts.Length > 1)
            {
                string second = parts[1];
                // Microsoft\Edge, Google\Chrome: the vendor+app name reads better as one.
                if (first.Equals("Google", StringComparison.OrdinalIgnoreCase) && second.StartsWith("Chrome", StringComparison.OrdinalIgnoreCase)) return second.Equals("Chrome SxS", StringComparison.OrdinalIgnoreCase) ? "Google Chrome Canary" : "Google " + second;
                if (first.Equals("Microsoft", StringComparison.OrdinalIgnoreCase) && second.StartsWith("Edge", StringComparison.OrdinalIgnoreCase) && !second.Equals("EdgeUpdate", StringComparison.OrdinalIgnoreCase)) return "Microsoft " + second;
                if (first.Equals("Packages", StringComparison.OrdinalIgnoreCase)) return Pretty(second);
                if (first.Equals("Microsoft", StringComparison.OrdinalIgnoreCase) && second.Equals("Windows", StringComparison.OrdinalIgnoreCase)) return "Windows";
                return Pretty(second);
            }
            return Pretty(first);
        }
        if (PathUtil.IsUnder(path, f.UserProfile))
        {
            var parts = PathUtil.Segments(PathUtil.Relative(f.UserProfile, path));
            if (parts.Length == 0) return "Your user folder";
            if (parts[0].StartsWith('.') && parts.Length > 1 && parts[0].Equals(".cache", StringComparison.OrdinalIgnoreCase)) return Pretty(parts[1]);
            if (parts.Length > 2) return Pretty(parts[0]) + " › " + parts[1];
            return Pretty(parts[0]);
        }
        if (PathUtil.IsUnder(path, f.Windows)) return "Windows";
        return "This PC";
    }

    private static IEnumerable<(string Root, string Name)> AppDataRoots(KnownFolders f)
    {
        yield return (f.LocalAppData, "App data (local)");
        yield return (f.RoamingAppData, "App data (roaming)");
        yield return (f.LocalLow, "App data (low)");
    }

    /// <summary>The project a build artefact belongs to: the nearest ancestor that is not itself an artefact or a generic sub-folder.</summary>
    public static string ProjectOf(string artifactPath)
    {
        var parts = PathUtil.Segments(artifactPath);
        int i = parts.Length - 2;
        while (i > 0 && (GenericSubdirs.Contains(parts[i]) || Names.Artifacts.Any(a => a.Name.Equals(parts[i], StringComparison.OrdinalIgnoreCase)))) i--;
        return "Project: " + parts[Math.Max(i, 0)];
    }

    private static readonly HashSet<string> GenericSubdirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "src", "source", "app", "apps", "packages", "api", "server", "client", "frontend", "backend", "web", "lib", "libs",
        "services", "modules", "tests", "test", "samples", "sample", "examples", "tools", "android", "ios", "windows",
    };

    public static string[] ProcessesFor(string owner) => Processes.TryGetValue(owner, out var p) ? p : [];
}
