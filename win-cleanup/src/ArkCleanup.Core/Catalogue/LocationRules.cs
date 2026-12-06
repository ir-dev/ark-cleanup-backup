using ArkCleanup.Platform;

namespace ArkCleanup.Catalogue;

/// <summary>How a matched location becomes findings.</summary>
public enum RuleMode
{
    /// <summary>The match is one item and goes as a whole.</summary>
    Whole,
    /// <summary>The match is one item; its contents go, the folder stays (apps expect it to exist).</summary>
    Contents,
    /// <summary>Each entry inside the match is its own item.</summary>
    Children,
    /// <summary>Entries inside the match whose newest file is older than MinAgeDays, gathered into one item (Temp).</summary>
    Aged,
}

/// <summary>A known place clutter collects. One line here is one rule; the scanner does the rest.</summary>
public sealed record LocationRule(string Id, Root Root, string Pattern, string Category, RuleMode Mode = RuleMode.Contents)
{
    /// <summary>For <see cref="Root.App"/>: the key in <see cref="KnownFolders.AppRoots"/>.</summary>
    public string? AppRoot { get; init; }
    public int MinAgeDays { get; init; }
    /// <summary>Owner shown on the screen; otherwise derived from the path.</summary>
    public string? Owner { get; init; }
    /// <summary>Replaces the category's "what" text.</summary>
    public string? What { get; init; }
    /// <summary>Replaces the category's "after" text.</summary>
    public string? After { get; init; }
    /// <summary>The tool's own clean-up command, offered next to Remove.</summary>
    public string? Tool { get; init; }
    /// <summary>Process names (without .exe) that hold these files while they run.</summary>
    public string[] Processes { get; init; } = [];
    /// <summary>Smallest size worth showing.</summary>
    public long MinBytes { get; init; } = 1L << 20;
    /// <summary>For Whole matches: a sibling that belongs with it, e.g. "{name}.ini" next to an Android "{name}.avd".</summary>
    public string? Companion { get; init; }
    /// <summary>Extra fact shown with every item of this rule.</summary>
    public string? Evidence { get; init; }
}

/// <summary>
/// The fixed catalogue of known Windows locations (user level; the Windows-level ones are in the
/// system inspector because they need administrator rights). Patterns use backslashes and `*`
/// wildcards per path segment. Sorted by area so a reviewer can scan it.
/// </summary>
public static class LocationRules
{
    private static readonly string[] Office = ["WINWORD", "EXCEL", "POWERPNT", "OUTLOOK", "ONENOTE", "MSACCESS"];
    private static readonly string[] Steam = ["steam", "steamwebhelper"];

    public static readonly IReadOnlyList<LocationRule> All =
    [
        // ---------- Windows itself (no administrator needed) ----------
        new("win.temp", Root.Temp, "", "temp", RuleMode.Aged) { MinAgeDays = 2, Owner = "Windows temporary files", MinBytes = 64 << 10 },
        new("win.inetcache", Root.LocalAppData, @"Microsoft\Windows\INetCache", "browser-cache") { Owner = "Windows internet cache", What = "Files saved by older Windows components and apps that show web pages." },
        new("win.wer.archive", Root.LocalAppData, @"Microsoft\Windows\WER\ReportArchive", "logs") { Owner = "Windows error reports" },
        new("win.wer.queue", Root.LocalAppData, @"Microsoft\Windows\WER\ReportQueue", "logs") { Owner = "Windows error reports" },
        new("win.wer.temp", Root.LocalAppData, @"Microsoft\Windows\WER\Temp", "logs") { Owner = "Windows error reports" },
        new("win.crashdumps", Root.LocalAppData, "CrashDumps", "logs") { Owner = "App crash dumps", What = "Memory snapshots saved when an app crashed." },
        new("win.thumbcache", Root.LocalAppData, @"Microsoft\Windows\Explorer\thumbcache_*.db", "app-cache", RuleMode.Whole) { Owner = "File Explorer thumbnails", What = "Small preview pictures File Explorer keeps for your folders.", After = "Rebuilt as you browse. Windows keeps a few in use until you sign out; those are skipped.", Processes = [] , MinBytes = 256 << 10 },
        new("win.iconcache", Root.LocalAppData, @"Microsoft\Windows\Explorer\iconcache_*.db", "app-cache", RuleMode.Whole) { Owner = "File Explorer icons", What = "Icons File Explorer keeps ready.", After = "Rebuilt automatically.", MinBytes = 256 << 10 },
        new("win.d3dscache", Root.LocalAppData, "D3DSCache", "shader-cache") { Owner = "DirectX" },
        new("win.burn", Root.LocalAppData, @"Microsoft\Windows\Burn\Burn", "temp") { Owner = "Windows disc burning", What = "Files waiting to be written to a CD or DVD." },
        new("win.rdp", Root.LocalAppData, @"Microsoft\Terminal Server Client\Cache", "app-cache") { Owner = "Remote Desktop", Processes = ["mstsc"] },
        new("win.onedrive.logs", Root.LocalAppData, @"Microsoft\OneDrive\logs", "logs") { Owner = "OneDrive" },
        new("win.onedrive.setuplogs", Root.LocalAppData, @"Microsoft\OneDrive\setup\logs", "logs") { Owner = "OneDrive" },
        new("win.office.wef", Root.LocalAppData, @"Microsoft\Office\16.0\Wef", "app-cache") { Owner = "Microsoft Office add-ins", Processes = Office },
        new("win.store.tempstate", Root.LocalAppData, @"Packages\*\TempState", "temp") { MinBytes = 1L << 20 },
        new("win.store.actemp", Root.LocalAppData, @"Packages\*\AC\Temp", "temp") { MinBytes = 1L << 20 },
        new("win.store.inetcache", Root.LocalAppData, @"Packages\*\AC\INetCache", "browser-cache") { MinBytes = 1L << 20 },
        new("win.winget.logs", Root.LocalAppData, @"Packages\Microsoft.DesktopAppInstaller_8wekyb3d8bbwe\LocalState\DiagOutputDir", "logs") { Owner = "winget (Windows Package Manager)" },
        new("win.google.update", Root.LocalAppData, @"Google\Update\Download", "updater-leftover") { Owner = "Google updater" },
        new("win.java.cache", Root.LocalLow, @"Sun\Java\Deployment\cache", "app-cache") { Owner = "Java" },

        // ---------- Graphics drivers ----------
        new("gpu.nvidia.dx", Root.LocalAppData, @"NVIDIA\DXCache", "shader-cache") { Owner = "NVIDIA graphics" },
        new("gpu.nvidia.gl", Root.LocalAppData, @"NVIDIA\GLCache", "shader-cache") { Owner = "NVIDIA graphics" },
        new("gpu.nvidia.optix", Root.LocalAppData, @"NVIDIA\OptixCache", "shader-cache") { Owner = "NVIDIA graphics" },
        new("gpu.nvidia.nvcache", Root.LocalAppData, @"NVIDIA Corporation\NV_Cache", "shader-cache") { Owner = "NVIDIA graphics" },
        new("gpu.nvidia.perdriver", Root.LocalLow, @"NVIDIA\PerDriverVersion\DXCache", "shader-cache") { Owner = "NVIDIA graphics" },
        new("gpu.amd.dx", Root.LocalAppData, @"AMD\DxCache", "shader-cache") { Owner = "AMD graphics" },
        new("gpu.amd.dxc", Root.LocalAppData, @"AMD\DxcCache", "shader-cache") { Owner = "AMD graphics" },
        new("gpu.amd.gl", Root.LocalAppData, @"AMD\GLCache", "shader-cache") { Owner = "AMD graphics" },
        new("gpu.amd.vk", Root.LocalAppData, @"AMD\VkCache", "shader-cache") { Owner = "AMD graphics" },
        new("gpu.intel", Root.LocalLow, @"Intel\ShaderCache", "shader-cache") { Owner = "Intel graphics" },

        // ---------- JavaScript ----------
        new("dev.npm", Root.LocalAppData, "npm-cache", "pkg-cache") { Owner = "npm (JavaScript packages)", Tool = "npm cache clean --force", Processes = ["node"] },
        new("dev.yarn", Root.LocalAppData, @"Yarn\Cache", "pkg-cache") { Owner = "Yarn (JavaScript packages)", Tool = "yarn cache clean" },
        new("dev.yarn.berry", Root.LocalAppData, @"Yarn\Berry\cache", "pkg-cache") { Owner = "Yarn (JavaScript packages)", Tool = "yarn cache clean --all" },
        new("dev.pnpm.store", Root.LocalAppData, @"pnpm\store", "restorable-pkgs") { Owner = "pnpm (JavaScript packages)", Tool = "pnpm store prune", Evidence = "Projects link to these files; the space freed can be smaller than shown. `pnpm store prune` removes only what no project uses." },
        new("dev.pnpm.cache", Root.LocalAppData, "pnpm-cache", "pkg-cache") { Owner = "pnpm (JavaScript packages)" },
        new("dev.bun", Root.UserProfile, @".bun\install\cache", "pkg-cache") { Owner = "Bun", Tool = "bun pm cache rm" },
        new("dev.nodegyp", Root.LocalAppData, @"node-gyp\Cache", "pkg-cache") { Owner = "Node.js build tools" },
        new("dev.electron", Root.LocalAppData, @"electron\Cache", "pkg-cache") { Owner = "Electron" },
        new("dev.electron.builder", Root.LocalAppData, @"electron-builder\Cache", "pkg-cache") { Owner = "Electron" },
        new("dev.typescript", Root.LocalAppData, @"Microsoft\TypeScript", "pkg-cache") { Owner = "TypeScript" },
        new("dev.cypress", Root.LocalAppData, @"Cypress\Cache", "restorable-pkgs") { Owner = "Cypress", Tool = "npx cypress cache clear" },
        new("dev.playwright", Root.LocalAppData, "ms-playwright", "restorable-pkgs") { Owner = "Playwright browsers", After = "`npx playwright install` downloads the browsers again." },
        new("dev.puppeteer", Root.UserProfile, @".cache\puppeteer", "restorable-pkgs") { Owner = "Puppeteer browser" },
        new("dev.deno", Root.LocalAppData, "deno", "restorable-pkgs") { Owner = "Deno" },

        // ---------- Python ----------
        new("dev.pip", Root.LocalAppData, @"pip\Cache", "pkg-cache") { Owner = "pip (Python packages)", Tool = "pip cache purge" },
        new("dev.uv", Root.LocalAppData, @"uv\cache", "pkg-cache") { Owner = "uv (Python packages)", Tool = "uv cache clean", Processes = ["uv"] },
        new("dev.poetry", Root.LocalAppData, @"pypoetry\Cache", "pkg-cache") { Owner = "Poetry (Python packages)" },
        new("dev.huggingface", Root.UserProfile, @".cache\huggingface", "ml-cache") { Owner = "Hugging Face models" },
        new("dev.torch", Root.UserProfile, @".cache\torch", "ml-cache") { Owner = "PyTorch" },
        new("dev.ollama", Root.UserProfile, @".ollama\models", "ml-models") { Owner = "Ollama", Tool = "ollama rm <model>", Processes = ["ollama"] },
        new("dev.lmstudio", Root.UserProfile, @".lmstudio\models", "ml-models") { Owner = "LM Studio", Processes = ["LM Studio"] },
        new("dev.lmstudio.old", Root.UserProfile, @".cache\lm-studio\models", "ml-models") { Owner = "LM Studio" },

        // ---------- .NET, Java, Rust, Go, Dart, PHP ----------
        new("dev.nuget.http", Root.LocalAppData, @"NuGet\v3-cache", "pkg-cache") { Owner = "NuGet (.NET packages)", Tool = "dotnet nuget locals http-cache --clear" },
        new("dev.nuget.plugins", Root.LocalAppData, @"NuGet\plugins-cache", "pkg-cache") { Owner = "NuGet (.NET packages)", Tool = "dotnet nuget locals plugins-cache --clear" },
        new("dev.nuget.packages", Root.UserProfile, @".nuget\packages", "restorable-pkgs") { Owner = "NuGet (.NET packages)", Tool = "dotnet nuget locals global-packages --clear", Processes = ["devenv", "dotnet", "MSBuild"] },
        new("dev.vs.mef", Root.LocalAppData, @"Microsoft\VisualStudio\*\ComponentModelCache", "build-cache") { Owner = "Visual Studio", Processes = ["devenv"] },
        new("dev.gradle.caches", Root.UserProfile, @".gradle\caches", "restorable-pkgs") { Owner = "Gradle (Android/Java)", Processes = ["java"] },
        new("dev.gradle.daemon", Root.UserProfile, @".gradle\daemon", "logs") { Owner = "Gradle (Android/Java)", Processes = ["java"] },
        new("dev.gradle.wrapper", Root.UserProfile, @".gradle\wrapper\dists", "restorable-pkgs", RuleMode.Children) { Owner = "Gradle (Android/Java)", What = "A Gradle version a project's wrapper downloaded.", After = "Downloaded again by the project that needs it." },
        new("dev.maven", Root.UserProfile, @".m2\repository", "restorable-pkgs") { Owner = "Maven (Java)" },
        new("dev.cargo.cache", Root.UserProfile, @".cargo\registry\cache", "pkg-cache") { Owner = "Rust packages" },
        new("dev.cargo.src", Root.UserProfile, @".cargo\registry\src", "pkg-cache") { Owner = "Rust packages" },
        new("dev.cargo.git", Root.UserProfile, @".cargo\git\checkouts", "restorable-pkgs") { Owner = "Rust packages" },
        new("dev.go.build", Root.LocalAppData, "go-build", "build-cache") { Owner = "Go", Tool = "go clean -cache" },
        new("dev.go.mod", Root.UserProfile, @"go\pkg\mod", "restorable-pkgs") { Owner = "Go packages", Tool = "go clean -modcache" },
        new("dev.pub", Root.LocalAppData, @"Pub\Cache", "restorable-pkgs") { Owner = "Dart/Flutter packages", Tool = "dart pub cache clean" },
        new("dev.composer", Root.LocalAppData, @"Composer\cache", "pkg-cache") { Owner = "Composer (PHP packages)", Tool = "composer clear-cache" },
        new("dev.vcpkg", Root.LocalAppData, @"vcpkg\archives", "pkg-cache") { Owner = "vcpkg (C++ packages)" },
        new("dev.sccache", Root.LocalAppData, @"Mozilla\sccache\cache", "build-cache") { Owner = "sccache" },
        new("dev.terraform", Root.RoamingAppData, @"terraform.d\plugin-cache", "pkg-cache") { Owner = "Terraform" },
        new("dev.scoop", Root.UserProfile, @"scoop\cache", "pkg-cache") { Owner = "Scoop", Tool = "scoop cache rm *" },

        // ---------- Android, game engines ----------
        new("dev.android.images", Root.LocalAppData, @"Android\Sdk\system-images", "restorable-pkgs", RuleMode.Children) { Owner = "Android SDK", What = "A phone system image for the Android emulator.", After = "Install it again from Android Studio's SDK Manager." },
        new("dev.android.avd", Root.UserProfile, @".android\avd\*.avd", "vm-image", RuleMode.Whole) { Owner = "Android emulator", What = "A virtual phone you created in Android Studio, with everything installed on it.", After = "The virtual phone and its contents are gone; create a new one in Device Manager.", Companion = "{stem}.ini", Processes = ["qemu-system-x86_64", "emulator"] },
        new("dev.android.cache", Root.UserProfile, @".android\cache", "pkg-cache") { Owner = "Android SDK" },
        new("dev.android.temp", Root.LocalAppData, @"Android\Sdk\.temp", "temp") { Owner = "Android SDK" },
        new("dev.unity.cache", Root.LocalAppData, @"Unity\cache", "pkg-cache") { Owner = "Unity", Processes = ["Unity", "Unity Hub"] },
        new("dev.unity.assetstore", Root.RoamingAppData, @"Unity\Asset Store-5.x", "restorable-pkgs") { Owner = "Unity", After = "Download again from the Unity Asset Store (My Assets)." },
        new("dev.unreal.ddc", Root.LocalAppData, @"UnrealEngine\Common\DerivedDataCache", "build-cache") { Owner = "Unreal Engine", Processes = ["UnrealEditor"] },

        // ---------- Apps ----------
        new("app.spotify.data", Root.LocalAppData, @"Spotify\Data", "app-cache") { Owner = "Spotify", Processes = ["Spotify"] },
        new("app.spotify.storage", Root.LocalAppData, @"Spotify\Storage", "offline-media") { Owner = "Spotify", Processes = ["Spotify"] },
        new("app.spotify.store.data", Root.LocalAppData, @"Packages\SpotifyAB.SpotifyMusic_zpdnekdrzrea0\LocalCache\Spotify\Data", "app-cache") { Owner = "Spotify", Processes = ["Spotify"] },
        new("app.spotify.store.storage", Root.LocalAppData, @"Packages\SpotifyAB.SpotifyMusic_zpdnekdrzrea0\LocalCache\Spotify\Storage", "offline-media") { Owner = "Spotify", Processes = ["Spotify"] },
        new("app.adobe.media1", Root.RoamingAppData, @"Adobe\Common\Media Cache Files", "app-cache") { Owner = "Adobe video apps", Processes = ["Adobe Premiere Pro", "AfterFX", "Adobe Media Encoder"] },
        new("app.adobe.media2", Root.RoamingAppData, @"Adobe\Common\Media Cache", "app-cache") { Owner = "Adobe video apps", Processes = ["Adobe Premiere Pro", "AfterFX", "Adobe Media Encoder"] },
        new("app.zoom.logs", Root.RoamingAppData, @"Zoom\logs", "logs") { Owner = "Zoom", Processes = ["Zoom"] },
        new("app.teams.logs", Root.LocalAppData, @"Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\Logs", "logs") { Owner = "Microsoft Teams", Processes = ["ms-teams"] },
        new("app.dropbox.cache", Root.UserProfile, @"Dropbox\.dropbox.cache", "app-cache") { Owner = "Dropbox", Processes = ["Dropbox"] },
        new("app.obs.logs", Root.RoamingAppData, @"obs-studio\logs", "logs") { Owner = "OBS Studio", Processes = ["obs64"] },
        new("app.obs.crashes", Root.RoamingAppData, @"obs-studio\crashes", "logs") { Owner = "OBS Studio" },
        new("app.epic.webcache", Root.LocalAppData, @"EpicGamesLauncher\Saved\webcache*", "app-cache", RuleMode.Whole) { Owner = "Epic Games Launcher", Processes = ["EpicGamesLauncher"] },
        new("app.epic.logs", Root.LocalAppData, @"EpicGamesLauncher\Saved\Logs", "logs") { Owner = "Epic Games Launcher", Processes = ["EpicGamesLauncher"] },
        new("app.steam.http", Root.App, @"appcache\httpcache", "app-cache") { AppRoot = "Steam", Owner = "Steam", Processes = Steam },
        new("app.steam.shaders", Root.App, @"steamapps\shadercache", "shader-cache") { AppRoot = "Steam", Owner = "Steam", Processes = Steam },
        new("app.steam.logs", Root.App, "logs", "logs") { AppRoot = "Steam", Owner = "Steam", Processes = Steam },
        new("app.steam.dumps", Root.App, "dumps", "logs") { AppRoot = "Steam", Owner = "Steam", Processes = Steam },
        new("app.steam.temp", Root.App, @"steamapps\temp", "temp") { AppRoot = "Steam", Owner = "Steam", Processes = Steam },
        new("app.steam.downloading", Root.App, @"steamapps\downloading", "temp", RuleMode.Aged) { AppRoot = "Steam", MinAgeDays = 14, Owner = "Steam", What = "Game downloads that stopped part-way and have not moved in two weeks.", After = "Steam starts the download again if you still want the game.", Processes = Steam },

        // ---------- Phone backups ----------
        new("bak.itunes", Root.RoamingAppData, @"Apple Computer\MobileSync\Backup", "device-backup", RuleMode.Children) { Owner = "iPhone / iPad backups", Processes = ["iTunes", "AppleMobileDeviceProcess"] },
        new("bak.itunes.store", Root.UserProfile, @"Apple\MobileSync\Backup", "device-backup", RuleMode.Children) { Owner = "iPhone / iPad backups", Processes = ["iTunes"] },
    ];
}
