using ArkCleanup.Platform;

namespace ArkCleanup.Catalogue;

/// <summary>A Chromium- or Gecko-based browser whose profiles hold caches.</summary>
public sealed record BrowserInfo(string Owner, Root Root, string UserData, string[] Processes, bool Gecko = false)
{
    /// <summary>Gecko only: where the caches of the profiles under <see cref="UserData"/> live.</summary>
    public string? CacheRoot { get; init; }
}

/// <summary>Project build output recognised by its name AND a marker next to it.</summary>
public sealed record ArtifactRule(string Name, string[] Markers, string Restore, bool MarkerInside = false);

/// <summary>The name lists the scan phases use. Pure data; the logic is in Scanning/.</summary>
public static class Names
{
    public static readonly IReadOnlyList<BrowserInfo> Browsers =
    [
        new("Google Chrome", Root.LocalAppData, @"Google\Chrome\User Data", ["chrome"]),
        new("Google Chrome Beta", Root.LocalAppData, @"Google\Chrome Beta\User Data", ["chrome"]),
        new("Google Chrome Canary", Root.LocalAppData, @"Google\Chrome SxS\User Data", ["chrome"]),
        new("Microsoft Edge", Root.LocalAppData, @"Microsoft\Edge\User Data", ["msedge"]),
        new("Microsoft Edge Beta", Root.LocalAppData, @"Microsoft\Edge Beta\User Data", ["msedge"]),
        new("Microsoft Edge Dev", Root.LocalAppData, @"Microsoft\Edge Dev\User Data", ["msedge"]),
        new("Brave", Root.LocalAppData, @"BraveSoftware\Brave-Browser\User Data", ["brave"]),
        new("Vivaldi", Root.LocalAppData, @"Vivaldi\User Data", ["vivaldi"]),
        new("Chromium", Root.LocalAppData, @"Chromium\User Data", ["chrome"]),
        new("Yandex Browser", Root.LocalAppData, @"Yandex\YandexBrowser\User Data", ["browser"]),
        new("Opera", Root.LocalAppData, @"Opera Software\Opera Stable", ["opera"]),
        new("Opera GX", Root.LocalAppData, @"Opera Software\Opera GX Stable", ["opera"]),
        new("Firefox", Root.RoamingAppData, @"Mozilla\Firefox\Profiles", ["firefox"], Gecko: true) { CacheRoot = @"Mozilla\Firefox\Profiles" },
        new("LibreWolf", Root.RoamingAppData, @"librewolf\Profiles", ["librewolf"], Gecko: true) { CacheRoot = @"librewolf\Profiles" },
        new("Thunderbird", Root.RoamingAppData, @"Thunderbird\Profiles", ["thunderbird"], Gecko: true) { CacheRoot = @"Thunderbird\Profiles" },
    ];

    /// <summary>Cache folders inside a Chromium profile ("Default", "Profile 1", …).</summary>
    public static readonly string[] ChromiumProfileCaches =
    [
        "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache",
        @"Service Worker\CacheStorage", @"Service Worker\ScriptCache", "optimization_guide_hint_cache_store",
    ];

    /// <summary>Cache folders at the top of Chromium's "User Data".</summary>
    public static readonly string[] ChromiumUserDataCaches =
    [
        "GrShaderCache", "GraphiteDawnCache", "ShaderCache", "component_crx_cache", "extensions_crx_cache",
        "optimization_guide_model_store", @"Crashpad\reports", "Snapshots",
    ];

    /// <summary>Cache folders inside a Gecko profile's local (cache) directory.</summary>
    public static readonly string[] GeckoCaches = ["cache2", "startupCache", "thumbnails", "jumpListCache", "OfflineCache", "shader-cache"];

    /// <summary>Folder names that are caches wherever they sit inside an app's data (Electron and Chromium-based apps mostly).</summary>
    public static readonly HashSet<string> AppCacheNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache", "GrShaderCache",
        "GraphiteDawnCache", "ShaderCache", "CachedExtensionVSIXs", "component_crx_cache", "Crashpad", "CrashReports",
    };

    /// <summary>Folder names that are caches only right under a "Service Worker" folder.</summary>
    public static readonly HashSet<string> ServiceWorkerCacheNames = new(StringComparer.OrdinalIgnoreCase) { "CacheStorage", "ScriptCache" };

    /// <summary>Folder names inside app data that hold logs, accepted when (nearly) every file in them looks like a log.</summary>
    public static readonly HashSet<string> LogFolderNames = new(StringComparer.OrdinalIgnoreCase) { "logs", "log", "Logs" };

    public static readonly HashSet<string> LogExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".log", ".txt", ".etl", ".old", ".gz", ".1", ".2", ".3", ".bak", ".dmp", ".evtx", ".trace", ".jsonl", ".json", ".zip",
    };

    /// <summary>Folder names under app data that hold temporary files; counted when nothing in them changed for two days.</summary>
    public static readonly HashSet<string> TempFolderNames = new(StringComparer.OrdinalIgnoreCase) { "Temp", "tmp", "temp" };

    /// <summary>Sub-trees of app data the generic cache search never enters (data, credentials, or covered by a precise rule).</summary>
    public static readonly string[] AppDataNeverEnter =
    [
        @"Microsoft\Credentials", @"Microsoft\Protect", @"Microsoft\Crypto", @"Microsoft\SystemCertificates", @"Microsoft\Vault",
        @"Microsoft\Windows\INetCache", @"Microsoft\Windows\WebCache", @"Microsoft\Windows\Explorer", @"Microsoft\Office",
        @"Microsoft\Outlook", @"Microsoft\OneDrive", @"Microsoft\Windows\Start Menu", @"Microsoft\Windows\Recent",
        @"Microsoft\Windows\Themes", @"Microsoft\Windows\WER", @"Packages\Microsoft.WindowsStore_8wekyb3d8bbwe",
        "Temp", "ARK Cleanup", "Docker", "Programs", @"Google\DriveFS", "Comms", @"Microsoft\Windows\Notifications",
        @"Microsoft\Windows\History", @"Microsoft\Windows\INetCookies", "Microsoft\\Teams", "lxss", "wsl",
    ];

    public static readonly IReadOnlyList<ArtifactRule> Artifacts =
    [
        new("node_modules", ["package.json"], "npm install (or yarn / pnpm install)"),
        new("bin", ["*.csproj", "*.fsproj", "*.vbproj", "*.vcxproj"], "Build the project again"),
        new("obj", ["*.csproj", "*.fsproj", "*.vbproj", "*.vcxproj"], "Build the project again"),
        new(".vs", ["*.sln", "*.slnx"], "Open the solution in Visual Studio again"),
        new("packages", ["*.sln", "packages.config"], "nuget restore"),
        new("target", ["Cargo.toml", "pom.xml", "build.sbt"], "cargo build / mvn package"),
        new("build", ["build.gradle", "build.gradle.kts", "CMakeLists.txt", "pubspec.yaml", "setup.py", "pyproject.toml"], "Build the project again"),
        new(".gradle", ["build.gradle", "build.gradle.kts", "settings.gradle", "settings.gradle.kts"], "Build the project again"),
        new("dist", ["package.json", "pyproject.toml", "setup.py"], "Build the project again"),
        new(".next", ["package.json"], "next build"),
        new(".nuxt", ["package.json"], "nuxt build"),
        new(".angular", ["angular.json"], "ng build"),
        new(".svelte-kit", ["package.json"], "Build the project again"),
        new(".turbo", ["package.json", "turbo.json"], "Build the project again"),
        new(".parcel-cache", ["package.json"], "Build the project again"),
        new(".vite", ["package.json"], "Build the project again"),
        new(".dart_tool", ["pubspec.yaml"], "dart pub get"),
        new("Pods", ["Podfile"], "pod install"),
        new(".terraform", ["*.tf"], "terraform init"),
        new(".venv", ["pyvenv.cfg"], "Create the virtual environment again (python -m venv .venv; pip install -r requirements.txt)", MarkerInside: true),
        new("venv", ["pyvenv.cfg"], "Create the virtual environment again", MarkerInside: true),
        new("env", ["pyvenv.cfg"], "Create the virtual environment again", MarkerInside: true),
        new(".tox", ["tox.ini", "pyproject.toml", "setup.cfg"], "tox"),
        new(".pytest_cache", ["*"], "Created again by the next pytest run"),
        new(".mypy_cache", ["*"], "Created again by the next mypy run"),
        new(".ruff_cache", ["*"], "Created again by the next ruff run"),
        new("__pycache__", ["*.py"], "Created again by Python"),
        new("Library", ["ProjectSettings"], "Unity rebuilds it when the project is opened"),
        new("Intermediate", ["*.uproject"], "Unreal rebuilds it"),
        new("DerivedDataCache", ["*.uproject"], "Unreal rebuilds it"),
        new("coverage", ["package.json"], "Created again by the next test run"),
        new("TestResults", ["*.csproj", "*.sln"], "Created again by the next test run"),
    ];

    /// <summary>Folders the home walk never enters: they are handled elsewhere, are system data, or are never ours to judge.</summary>
    public static readonly HashSet<string> HomeSkipTop = new(StringComparer.OrdinalIgnoreCase)
    {
        "AppData", "Application Data", "Local Settings", "Cookies", "NetHood", "PrintHood", "Recent", "SendTo", "Start Menu",
        "Templates", "My Documents", "NTUSER.DAT", ".ssh", ".gnupg", ".aws", ".azure", ".kube", ".docker", ".config\\gcloud",
        ".nuget", ".gradle", ".m2", ".cargo", ".rustup", "go", ".android", ".cache", ".ollama", ".lmstudio", ".bun", "scoop",
        ".vscode", ".vscode-insiders", ".cursor", ".windsurf", ".dotnet", ".claude", ".codex", "Apple",
    };

    /// <summary>Folder names never entered anywhere in the home walk.</summary>
    public static readonly HashSet<string> NeverEnter = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".hg", ".svn", "$RECYCLE.BIN", "System Volume Information",
    };

    public static readonly HashSet<string> InstallerExtensions = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle", ".msp" };
    public static readonly HashSet<string> ArchiveExtensions = new(StringComparer.OrdinalIgnoreCase) { ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".zst", ".cab" };
    public static readonly HashSet<string> DiskImageExtensions = new(StringComparer.OrdinalIgnoreCase) { ".iso", ".img", ".dmg" };
    public static readonly HashSet<string> VmExtensions = new(StringComparer.OrdinalIgnoreCase) { ".vhd", ".vhdx", ".vmdk", ".vdi", ".qcow2", ".avhdx" };
    public static readonly HashSet<string> ModelExtensions = new(StringComparer.OrdinalIgnoreCase) { ".gguf", ".safetensors", ".ckpt", ".onnx", ".pt", ".pth", ".bin.gguf" };
    public static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".mov", ".avi", ".wmv", ".m4v", ".webm", ".flv", ".mts", ".m2ts", ".ts", ".mpg", ".mpeg",
        ".mp3", ".wav", ".flac", ".m4a", ".aac", ".ogg", ".wma", ".aiff",
    };

    /// <summary>Never offered for removal, not even as a duplicate or a big file: secrets, mailboxes, wallets, keys.</summary>
    public static readonly HashSet<string> SensitiveExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".kdbx", ".kdb", ".pst", ".ost", ".pfx", ".p12", ".pem", ".key", ".ppk", ".gpg", ".asc", ".wallet", ".keychain", ".jks", ".keystore",
    };

    public static readonly HashSet<string> SensitiveFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "wallet.dat", "id_rsa", "id_ed25519", "NTUSER.DAT", "UsrClass.dat", "desktop.ini", "thumbs.db",
    };

    public static readonly string[] ScreenshotFolders = [@"Pictures\Screenshots", @"Videos\Captures", @"Pictures\Screenshots\Snipping Tool"];
}
