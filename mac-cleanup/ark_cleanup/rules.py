"""The fixed, explainable catalogue of what can go and why.

Everything the scanner recommends traces back to one of three sources here:
  * RULES        - known locations, per operating system
  * ARTIFACT_*   - project build output recognised by name + sibling marker files
  * CACHE_DIR_NAMES / extension sets - names that identify caches, installers, media, ...

Tiers: 1 = regenerates on its own, 2 = restorable with one command or redundant,
3 = large and yours to review. The same disk state always yields the same list.
"""
from __future__ import annotations

import re
from dataclasses import dataclass
from typing import Dict, List, Optional, Tuple

CATEGORIES: Dict[str, dict] = {
    "trash": dict(tier=1, label="Trash", why="Files you already deleted. The space is only freed when the Trash is emptied.", fix="Nothing to restore."),
    "app-cache": dict(tier=1, label="App cache", why="Scratch copies an app rebuilds on its own.", fix="Recreated on next launch; the first start may be slower."),
    "browser-cache": dict(tier=1, label="Browser cache", why="Cached pages, scripts and offline site data.", fix="Pages load from the network again. Logins are kept."),
    "pkg-cache": dict(tier=1, label="Package manager cache", why="Downloaded package archives kept for reuse.", fix="Re-downloaded on the next install."),
    "build-cache": dict(tier=1, label="Build cache", why="Intermediate build output and indexes.", fix="Rebuilt on the next build, which takes longer once."),
    "logs": dict(tier=1, label="Logs & crash reports", why="Diagnostic output that is rarely read later.", fix="Nothing to restore. Quit the app first so an open log releases its space."),
    "updater-leftover": dict(tier=1, label="Updater leftovers", why="Update downloads kept after the update was applied.", fix="Nothing to restore."),
    "old-ext-version": dict(tier=1, label="Superseded extension", why="The editor keeps old extension versions beside the current one.", fix="Nothing to restore; the current version stays."),
    "orphaned-data": dict(tier=1, label="Orphaned app data", why="Data for a project folder that no longer exists.", fix="Nothing to restore."),
    "dev-artifact": dict(tier=2, label="Dev artifact", why="Dependencies and build output a project recreates from its lock files.", fix="Run the project's install or build command."),
    "restorable-pkgs": dict(tier=2, label="Restorable packages", why="Package stores a tool fills again on demand.", fix="Restored by the tool on next use, at the cost of a download."),
    "ml-cache": dict(tier=2, label="Model & dataset cache", why="Framework caches of downloaded models and datasets.", fix="Re-downloaded on next use; can be several GB."),
    "installer": dict(tier=2, label="Installer", why="Disk images and setup files are not needed once installed.", fix="Download again from the vendor if needed."),
    "archive": dict(tier=2, label="Downloaded archive", why="Old archive in Downloads, usually already extracted.", fix="Download again if needed."),
    "duplicate": dict(tier=2, label="Duplicate", why="Byte-identical copy of another file that stays.", fix="The kept copy remains."),
    "screenshots": dict(tier=2, label="Old screen captures", why="Screenshots and recordings older than three months.", fix="Nothing to restore."),
    "simulator": dict(tier=2, label="Simulators & device support", why="Device simulators and debug symbols for OS versions.", fix="Xcode recreates them when that device or simulator is used."),
    "large-file": dict(tier=3, label="Large file", why="Big file that may or may not still matter.", fix="Your call."),
    "large-media": dict(tier=3, label="Large media", why="Video or audio taking a lot of space.", fix="Your call; consider moving it to external storage."),
    "stale-download": dict(tier=3, label="Stale download", why="Not touched for months.", fix="Your call."),
    "vm-image": dict(tier=3, label="VM & container disks", why="Virtual machine and container disk images.", fix="Everything inside is lost; prune from the tool first."),
    "ml-models": dict(tier=3, label="Downloaded AI models", why="Model weights you downloaded deliberately.", fix="Download again from the model hub."),
    "backup": dict(tier=3, label="Device backups", why="Phone or tablet backups.", fix="Make a fresh backup first if you still need one."),
    "xcode-archives": dict(tier=3, label="Xcode archives", why="Needed to symbolicate crashes of builds you shipped.", fix="Keep archives for versions still in use."),
    "app-data": dict(tier=3, label="Large app data", why="A big folder inside an app's data that is usually regenerable.", fix="Check the app before deleting."),
}

TIER_LABELS = {1: "Safe: regenerates by itself", 2: "Restorable or redundant", 3: "Yours to review"}


@dataclass(frozen=True)
class Rule:
    pattern: str                       # ~ and $VARS / %VARS% expanded; * wildcards allowed
    category: str
    note: str = ""                     # replaces the category's generic reason
    children: bool = False             # each entry inside becomes its own item
    os: Tuple[str, ...] = ("mac", "linux", "win")
    hint: str = ""                     # id of a related hint command
    overrides: Tuple[Tuple[str, str], ...] = ()   # (child name, category) when children=True
    fix: str = ""                      # replaces the category's generic fix


MAC = ("mac",)
LINUX = ("linux",)
WIN = ("win",)
UNIX = ("mac", "linux")

# Children of ~/Library/Caches and ~/.cache that deserve a more specific category.
_CACHE_CHILD_OVERRIDES = (
    ("pip", "pkg-cache"), ("homebrew", "pkg-cache"), ("yarn", "pkg-cache"), ("cocoapods", "pkg-cache"),
    ("uv", "pkg-cache"), ("pypoetry", "dev-artifact"), ("org.swift.swiftpm", "pkg-cache"), ("deno", "pkg-cache"),
    ("go-build", "build-cache"), ("pre-commit", "pkg-cache"), ("node-gyp", "pkg-cache"), ("electron", "pkg-cache"),
    ("ms-playwright", "restorable-pkgs"), ("puppeteer", "restorable-pkgs"), ("huggingface", "ml-cache"),
    ("torch", "ml-cache"), ("whisper", "ml-cache"), ("tensorflow", "ml-cache"), ("keras", "ml-cache"),
    ("google", "browser-cache"), ("bravesoftware", "browser-cache"), ("com.brave.browser", "browser-cache"),
    ("firefox", "browser-cache"), ("mozilla", "browser-cache"), ("microsoft edge", "browser-cache"),
    ("company.thebrowser.browser", "browser-cache"), ("com.vivaldi.vivaldi", "browser-cache"), ("chromium", "browser-cache"),
    ("google-chrome", "browser-cache"), ("com.microsoft.vscode.shipit", "updater-leftover"), ("com.apple.dt.xcode", "build-cache"),
    ("jetbrains", "build-cache"), ("gradle", "pkg-cache"), ("maven", "pkg-cache"), ("thumbnails", "app-cache"),
    ("lm-studio", "ml-models"), ("ollama", "ml-models"),
)

RULES: List[Rule] = [
    # ---------- every platform ----------
    Rule("~/.npm/_cacache", "pkg-cache", "npm download cache", hint="npm"),
    Rule("~/.npm/_npx", "pkg-cache", "npx package cache"),
    Rule("~/.yarn/cache", "pkg-cache", "Yarn cache", hint="yarn"),
    Rule("~/.yarn/berry/cache", "pkg-cache", "Yarn Berry cache", hint="yarn"),
    Rule("~/.bun/install/cache", "pkg-cache", "Bun install cache"),
    Rule("~/.cache", "app-cache", "", children=True, overrides=_CACHE_CHILD_OVERRIDES),
    Rule("~/.nuget/packages", "restorable-pkgs", "NuGet global packages folder. Every project restores what it needs on the next build.", hint="nuget", fix="dotnet restore (runs automatically on build)"),
    Rule("~/.local/share/NuGet/v3-cache", "pkg-cache", "NuGet HTTP cache", os=UNIX),
    Rule("~/.local/share/NuGet/http-cache", "pkg-cache", "NuGet HTTP cache", os=UNIX),
    Rule("~/.local/share/NuGet/plugins-cache", "pkg-cache", "NuGet plugins cache", os=UNIX),
    Rule("~/.dotnet/TelemetryStorageService", "logs", ".NET SDK telemetry queue"),
    Rule("~/.dotnet/toolResolverCache", "build-cache", ".NET tool resolver cache"),
    Rule("~/.gradle/caches", "restorable-pkgs", "Gradle dependency and build cache", fix="gradle build re-downloads dependencies"),
    Rule("~/.gradle/wrapper/dists", "restorable-pkgs", "Downloaded Gradle distributions", fix="gradlew downloads the version a project pins"),
    Rule("~/.gradle/daemon", "logs", "Gradle daemon logs"),
    Rule("~/.m2/repository", "restorable-pkgs", "Maven local repository", fix="mvn re-downloads dependencies"),
    Rule("~/.cargo/registry", "restorable-pkgs", "Cargo crate registry cache", fix="cargo build re-fetches crates"),
    Rule("~/.cargo/git", "restorable-pkgs", "Cargo git dependency checkouts"),
    Rule("~/go/pkg/mod", "restorable-pkgs", "Go module cache", hint="go", fix="go build re-downloads modules"),
    Rule("~/.pub-cache", "restorable-pkgs", "Dart/Flutter package cache", fix="dart pub get"),
    Rule("~/.cocoapods/repos", "restorable-pkgs", "CocoaPods spec repos", fix="pod install re-fetches specs from the CDN"),
    Rule("~/.composer/cache", "pkg-cache", "Composer cache"),
    Rule("~/.bundle/cache", "pkg-cache", "Bundler cache"),
    Rule("~/.gem/specs", "pkg-cache", "RubyGems spec cache"),
    Rule("~/.nvm/.cache", "pkg-cache", "nvm download cache"),
    Rule("~/.sdkman/archives", "pkg-cache", "SDKMAN downloaded archives"),
    Rule("~/.sdkman/tmp", "app-cache", "SDKMAN temporary files"),
    Rule("~/.node-gyp", "pkg-cache", "node-gyp headers cache"),
    Rule("~/.electron", "pkg-cache", "Electron download cache"),
    Rule("~/.electron-gyp", "pkg-cache", "Electron native build cache"),
    Rule("~/.swiftpm/cache", "pkg-cache", "Swift Package Manager cache"),
    Rule("~/.terraform.d/plugin-cache", "pkg-cache", "Terraform provider cache", fix="terraform init"),
    Rule("~/.pulumi/plugins", "restorable-pkgs", "Pulumi plugins"),
    Rule("~/.kube/cache", "app-cache", "kubectl discovery cache"),
    Rule("~/.minikube/cache", "pkg-cache", "minikube image cache"),
    Rule("~/.minikube/machines", "vm-image", "minikube VM disks"),
    Rule("~/.azure/logs", "logs", "Azure CLI logs"),
    Rule("~/.aws/cli/cache", "app-cache", "AWS CLI cache"),
    Rule("~/.conda/pkgs", "pkg-cache", "conda package cache", hint="conda"),
    Rule("~/miniconda3/pkgs", "pkg-cache", "conda package cache", hint="conda"),
    Rule("~/anaconda3/pkgs", "pkg-cache", "conda package cache", hint="conda"),
    Rule("~/miniforge3/pkgs", "pkg-cache", "conda package cache", hint="conda"),
    Rule("~/mambaforge/pkgs", "pkg-cache", "conda package cache", hint="conda"),
    Rule("~/.local/share/virtualenvs", "dev-artifact", "pipenv virtual environments", children=True, fix="pipenv install"),
    Rule("~/.virtualenvs", "dev-artifact", "virtualenvwrapper environments", children=True, fix="mkvirtualenv + pip install"),
    Rule("~/.ollama/models", "ml-models", "Ollama model weights", fix="ollama pull <model>"),
    Rule("~/.lmstudio/models", "ml-models", "LM Studio model weights"),
    Rule("~/.android/avd", "vm-image", "Android emulator images and their state", fix="Recreate the device in Android Studio's Device Manager"),
    Rule("~/.android/cache", "app-cache", "Android SDK cache"),
    Rule("~/.docker/buildx", "build-cache", "Docker buildx state"),

    # ---------- macOS ----------
    Rule("~/.Trash", "trash", "Your Trash", os=MAC),
    Rule("~/Library/Caches", "app-cache", "", children=True, os=MAC, overrides=_CACHE_CHILD_OVERRIDES),
    Rule("$DARWIN_USER_CACHE_DIR", "app-cache", "macOS per-user cache (/var/folders). Quit apps first; the system recreates what it needs.", children=True, os=MAC),
    Rule("~/Library/Logs", "logs", "", children=True, os=MAC),
    Rule("~/Library/Application Support/CrashReporter", "logs", "Crash reporter data", os=MAC),
    Rule("~/Library/Saved Application State", "app-cache", "Saved window states", os=MAC),
    Rule("~/Library/Developer/Xcode/DerivedData", "build-cache", "Xcode DerivedData: indexes and build products", os=MAC),
    Rule("~/Library/Developer/Xcode/iOS Device Logs", "logs", "iOS device logs", os=MAC),
    Rule("~/Library/Developer/Xcode/UserData/Previews", "build-cache", "SwiftUI preview simulators", os=MAC),
    Rule("~/Library/Developer/Xcode/Archives", "xcode-archives", "", children=True, os=MAC),
    Rule("~/Library/Developer/CoreSimulator/Caches", "build-cache", "Simulator dyld caches", os=MAC),
    Rule("~/Library/Developer/CoreSimulator/Devices", "simulator", "Simulator device", children=True, os=MAC, hint="simctl"),
    Rule("~/Library/Developer/XCPGDevices", "simulator", "Xcode playground devices", os=MAC),
    Rule("~/Library/iTunes/iPhone Software Updates", "updater-leftover", "Downloaded iOS updates (.ipsw)", os=MAC),
    Rule("~/Library/Application Support/MobileSync/Backup", "backup", "iPhone/iPad backup", children=True, os=MAC),
    Rule("~/Library/Containers/com.apple.mail/Data/Library/Mail Downloads", "app-cache", "Mail attachment downloads; Mail fetches them again from the server", os=MAC),
    Rule("~/Library/Containers/com.docker.docker/Data/vms/*/data/Docker.raw", "vm-image", "Docker Desktop disk image holding every image, container and volume. Size shown is what it really occupies.", os=MAC, hint="docker", fix="docker system prune first; delete only to start Docker from scratch"),
    Rule("~/Library/Containers/com.docker.docker/Data/log", "logs", "Docker Desktop logs", os=MAC),
    Rule("~/Library/Application Support/Claude/vm_bundles", "restorable-pkgs", "Claude desktop sandbox VM bundles; downloaded again when Cowork or Claude Code in the desktop app needs them", os=MAC),
    Rule("~/Library/Application Support/Google/Chrome/OptGuideOnDeviceModel", "restorable-pkgs", "Chrome's on-device AI model; Chrome downloads it again when a feature asks for it", os=MAC),
    Rule("~/Library/Application Support/Code/WebStorage", "app-data", "VS Code webview storage (chat panels, previews)", os=MAC),
    Rule("~/Library/Application Support/Adobe/Common/Media Cache Files", "app-cache", "Adobe media cache", os=MAC),
    Rule("~/Library/Application Support/Adobe/Common/Peak Files", "app-cache", "Adobe audio peak files", os=MAC),
    Rule("~/Library/Application Support/Spotify/PersistentCache", "app-cache", "Spotify offline cache", os=MAC),
    Rule("~/Library/Application Support/Steam/steamapps/shadercache", "app-cache", "Steam shader cache", os=MAC),
    Rule("~/Library/Android/sdk/system-images", "restorable-pkgs", "Android emulator system image", children=True, os=MAC, fix="Reinstall from SDK Manager"),
    Rule("~/Library/pnpm/store", "restorable-pkgs", "pnpm content-addressable store. Prefer `pnpm store prune`, which keeps what projects still link.", os=MAC, hint="pnpm"),

    # ---------- Linux ----------
    Rule("~/.local/share/Trash", "trash", "Your Trash", os=LINUX),
    Rule("~/.thumbnails", "app-cache", "Thumbnail cache", os=LINUX),
    Rule("~/.var/app/*/cache", "app-cache", "Flatpak app cache", os=LINUX),
    Rule("~/snap/*/common/.cache", "app-cache", "Snap app cache", os=LINUX),
    Rule("~/.local/share/baloo", "app-cache", "KDE file index", os=LINUX),
    Rule("~/.local/share/tracker", "app-cache", "GNOME tracker index", os=LINUX),
    Rule("~/.xsession-errors*", "logs", "X session log", os=LINUX),
    Rule("~/.local/share/pnpm/store", "restorable-pkgs", "pnpm store. Prefer `pnpm store prune`.", os=LINUX, hint="pnpm"),
    Rule("~/.local/share/containers/storage", "vm-image", "Podman image storage", os=LINUX, fix="podman system prune"),
    Rule("~/.local/share/gnome-boxes/images", "vm-image", "GNOME Boxes VM disks", os=LINUX),
    Rule("~/.local/share/libvirt/images", "vm-image", "libvirt VM disks", os=LINUX),
    Rule("~/Android/Sdk/system-images", "restorable-pkgs", "Android emulator system image", children=True, os=LINUX, fix="Reinstall from SDK Manager"),

    # ---------- Windows ----------
    Rule("%TEMP%", "app-cache", "User temp folder", children=True, os=WIN),
    Rule("%LOCALAPPDATA%\\CrashDumps", "logs", "Crash dumps", os=WIN),
    Rule("%LOCALAPPDATA%\\Microsoft\\Windows\\WER", "logs", "Windows Error Reporting", os=WIN),
    Rule("%LOCALAPPDATA%\\Microsoft\\Windows\\INetCache", "browser-cache", "Internet cache", os=WIN),
    Rule("%LOCALAPPDATA%\\Microsoft\\Windows\\Explorer\\thumbcache_*.db", "app-cache", "Explorer thumbnail cache", os=WIN),
    Rule("%LOCALAPPDATA%\\npm-cache", "pkg-cache", "npm cache", os=WIN, hint="npm"),
    Rule("%LOCALAPPDATA%\\Yarn\\Cache", "pkg-cache", "Yarn cache", os=WIN, hint="yarn"),
    Rule("%LOCALAPPDATA%\\pnpm\\store", "restorable-pkgs", "pnpm store. Prefer `pnpm store prune`.", os=WIN, hint="pnpm"),
    Rule("%LOCALAPPDATA%\\pip\\cache", "pkg-cache", "pip cache", os=WIN, hint="pip"),
    Rule("%LOCALAPPDATA%\\uv\\cache", "pkg-cache", "uv cache", os=WIN, hint="uv"),
    Rule("%LOCALAPPDATA%\\NuGet\\v3-cache", "pkg-cache", "NuGet HTTP cache", os=WIN),
    Rule("%LOCALAPPDATA%\\NuGet\\plugins-cache", "pkg-cache", "NuGet plugins cache", os=WIN),
    Rule("%LOCALAPPDATA%\\Microsoft\\VisualStudio\\*\\ComponentModelCache", "build-cache", "Visual Studio MEF cache", os=WIN),
    Rule("%LOCALAPPDATA%\\Docker\\wsl\\*\\ext4.vhdx", "vm-image", "Docker Desktop WSL disk", os=WIN, hint="docker"),
    Rule("%LOCALAPPDATA%\\Docker\\wsl\\*\\*\\ext4.vhdx", "vm-image", "Docker Desktop WSL disk", os=WIN, hint="docker"),
    Rule("%LOCALAPPDATA%\\Android\\Sdk\\system-images", "restorable-pkgs", "Android emulator system image", children=True, os=WIN, fix="Reinstall from SDK Manager"),
    Rule("%APPDATA%\\Code\\WebStorage", "app-data", "VS Code webview storage", os=WIN),
]

# Where the cache walk looks for cache-named folders (depth limited), per OS.
CACHE_WALK_ROOTS: Dict[str, List[str]] = {
    "mac": ["~/Library/Application Support", "~/Library/Containers", "~/Library/Group Containers", "~/Library/Developer"],
    "linux": ["~/.config", "~/.local/share", "~/.var/app", "~/snap", "~/.mozilla"],
    "win": ["%LOCALAPPDATA%", "%APPDATA%"],
}
CACHE_WALK_MAX_DEPTH = 8
CACHE_WALK_SKIP = {"Mobile Documents", "CloudStorage", "MobileSync", "Photos Library.photoslibrary", "vm_bundles", "OptGuideOnDeviceModel", "Music", "Microsoft Edge Backups"}

# Folder names that identify a cache (tier 1) wherever they sit inside app data.
CACHE_DIR_NAMES: Dict[str, str] = {
    "Cache": "app-cache", "Caches": "app-cache", "cache": "app-cache", ".cache": "app-cache",
    "Code Cache": "app-cache", "GPUCache": "app-cache", "DawnCache": "app-cache", "DawnWebGPUCache": "app-cache",
    "DawnGraphiteCache": "app-cache", "ShaderCache": "app-cache", "GrShaderCache": "app-cache", "GraphiteDawnCache": "app-cache",
    "CacheStorage": "app-cache", "ScriptCache": "app-cache", "CachedData": "app-cache", "CachedExtensionVSIXs": "app-cache",
    "CachedExtensions": "app-cache", "CachedProfilesData": "app-cache", "blob_storage": "app-cache", "component_crx_cache": "app-cache",
    "Media Cache Files": "app-cache", "Media Cache": "app-cache", "LocalCache": "app-cache", "TempState": "app-cache", "INetCache": "browser-cache",
    "cache2": "browser-cache", "tmp": "app-cache", "Temp": "app-cache",
    "logs": "logs", "Logs": "logs", "log": "logs", "Crashpad": "logs", "Crash Reports": "logs", "CrashReports": "logs",
    "DiagnosticReports": "logs", "CrashDumps": "logs", "WER": "logs",
}
# A cache found under one of these path fragments is a browser cache.
BROWSER_MARKERS = ("/Google/Chrome", "/Chromium", "/BraveSoftware", "/Microsoft Edge", "/Mozilla", "/Firefox", "/Vivaldi", "/Arc", "/Opera",
                   "\\Google\\Chrome", "\\Chromium", "\\BraveSoftware", "\\Microsoft\\Edge", "\\Mozilla", "\\Vivaldi", "\\Opera")

# ---------- project artifacts (creative walk) ----------
# Marker files in a folder tell us what kind of project it is.
PROJECT_MARKERS: Dict[str, Tuple[str, ...]] = {
    "node": ("package.json",),
    "python": ("pyproject.toml", "setup.py", "requirements.txt", "Pipfile", "setup.cfg"),
    "rust": ("Cargo.toml",),
    "maven": ("pom.xml",),
    "sbt": ("build.sbt",),
    "gradle": ("build.gradle", "build.gradle.kts", "settings.gradle", "settings.gradle.kts"),
    "cmake": ("CMakeLists.txt",),
    "go": ("go.mod",),
    "php": ("composer.json",),
    "dart": ("pubspec.yaml",),
    "elixir": ("mix.exs",),
    "haskell": ("stack.yaml",),
    "terraform": (),   # handled by extension below
    "pods": ("Podfile",),
    "zig": ("build.zig",),
}
# dir name -> (required project kinds or None for any, reason, fix)
ARTIFACT_DIRS: Dict[str, Tuple[Optional[Tuple[str, ...]], str, str]] = {
    "node_modules": (None, "Node dependencies", "npm install / pnpm install / yarn"),
    "bower_components": (None, "Bower dependencies", "bower install"),
    "jspm_packages": (None, "jspm dependencies", "jspm install"),
    ".venv": (None, "Python virtual environment", "python -m venv .venv && pip install -r requirements.txt (or uv sync)"),
    "venv": (None, "Python virtual environment", "python -m venv venv && pip install -r requirements.txt"),
    "__pycache__": (None, "Python bytecode cache", "Recreated when Python runs"),
    ".pytest_cache": (None, "pytest cache", "Recreated on the next test run"),
    ".mypy_cache": (None, "mypy cache", "Recreated on the next check"),
    ".ruff_cache": (None, "ruff cache", "Recreated on the next lint"),
    ".tox": (None, "tox environments", "tox"),
    ".nox": (None, "nox environments", "nox"),
    ".hypothesis": (None, "Hypothesis example database", "Recreated on the next test run"),
    "htmlcov": (None, "Coverage HTML report", "coverage html"),
    ".eggs": (("python",), "setuptools eggs", "Recreated on the next build"),
    "bin": (("dotnet",), ".NET build output", "dotnet build"),
    "obj": (("dotnet",), ".NET intermediate build output", "dotnet build"),
    "TestResults": (("dotnet",), ".NET test results", "dotnet test"),
    ".vs": (("dotnet",), "Visual Studio local cache", "Recreated when the solution opens"),
    "target": (("rust", "maven", "sbt"), "Build output", "cargo build / mvn package / sbt compile"),
    "build": (("gradle", "cmake", "python", "node", "dart", "xcode"), "Build output", "Re-run the project's build"),
    "dist": (("node", "python"), "Distribution build", "npm run build / python -m build"),
    "out": (("node",), "Build output", "Re-run the project's build"),
    ".next": (("node",), "Next.js build cache", "next build"),
    ".nuxt": (("node",), "Nuxt build cache", "nuxt build"),
    ".svelte-kit": (("node",), "SvelteKit build cache", "vite build"),
    ".turbo": (("node",), "Turborepo cache", "Recreated on the next turbo run"),
    ".parcel-cache": (("node",), "Parcel cache", "Recreated on the next build"),
    ".angular": (("node",), "Angular CLI cache", "Recreated on the next build"),
    ".vite": (("node",), "Vite cache", "Recreated on the next dev run"),
    ".webpack": (("node",), "webpack cache", "Recreated on the next build"),
    ".cache": (("node", "python"), "Project-local cache", "Recreated on the next run"),
    "coverage": (("node", "python"), "Coverage report", "Re-run tests with coverage"),
    ".nyc_output": (("node",), "nyc coverage data", "Re-run tests with coverage"),
    ".gradle": (("gradle",), "Project Gradle cache", "Recreated on the next build"),
    ".dart_tool": (("dart",), "Dart tool cache", "dart pub get"),
    "Pods": (("pods",), "CocoaPods dependencies", "pod install"),
    "DerivedData": (None, "Xcode DerivedData", "Rebuilt by Xcode"),
    ".terraform": (("terraform",), "Terraform providers and modules", "terraform init"),
    "vendor": (("go", "php"), "Vendored dependencies", "go mod vendor / composer install"),
    "_build": (("elixir",), "Elixir build output", "mix compile"),
    "deps": (("elixir",), "Elixir dependencies", "mix deps.get"),
    ".stack-work": (("haskell",), "Stack build output", "stack build"),
    "zig-cache": (("zig",), "Zig cache", "zig build"),
    ".zig-cache": (("zig",), "Zig cache", "zig build"),
    "zig-out": (("zig",), "Zig build output", "zig build"),
    "elm-stuff": (None, "Elm build cache", "elm make"),
    ".serverless": (("node",), "Serverless framework cache", "Recreated on deploy"),
    ".aws-sam": (None, "AWS SAM build output", "sam build"),
    "cdk.out": (("node", "python"), "CDK synth output", "cdk synth"),
}
# A directory is a venv regardless of its name if it holds this file.
VENV_MARKER = "pyvenv.cfg"

# Folders never entered by the creative walk.
SKIP_DIRS = {".git", ".hg", ".svn", ".bzr", "CVS", ".Spotlight-V100", ".fseventsd", ".TemporaryItems", ".DocumentRevisions-V100",
             "System Volume Information", "$RECYCLE.BIN", ".Trashes", "Photos Library.photoslibrary", "Media.localized", "node_modules.nosync"}
# Top-level entries of the home folder that the creative walk leaves to the rules / cache walk.
SKIP_HOME_TOP = {"mac": {"Library", "Applications", "Public", ".Trash"}, "linux": {"snap"}, "win": {"AppData", "Application Data", "Local Settings", "OneDrive", "OneDrive - Personal"}}
# Bundle suffixes: treat as one unit, never descend.
VM_BUNDLE_SUFFIXES = (".pvm", ".utm", ".vmwarevm", ".vbox-prev", ".hdd")
UNIT_BUNDLE_SUFFIXES = (".app", ".photoslibrary", ".imovielibrary", ".fcpbundle", ".tvlibrary", ".musiclibrary", ".lrcat", ".lrdata", ".xcarchive", ".framework", ".dSYM") + VM_BUNDLE_SUFFIXES

INSTALLER_EXTS = {".dmg", ".pkg", ".mpkg", ".msi", ".msix", ".exe", ".deb", ".rpm", ".appimage", ".snap", ".flatpak", ".xip", ".ipa", ".apk"}
ARCHIVE_EXTS = {".zip", ".tar", ".gz", ".tgz", ".bz2", ".tbz", ".xz", ".txz", ".7z", ".rar", ".zst", ".lz4", ".jar", ".war", ".nupkg", ".whl"}
VM_IMAGE_EXTS = {".vmdk", ".vdi", ".qcow", ".qcow2", ".vhd", ".vhdx", ".ova", ".ovf", ".raw", ".img", ".hdd", ".qed", ".vmem", ".vmss"}
MODEL_EXTS = {".gguf", ".ggml", ".safetensors", ".ckpt", ".pt", ".pth", ".onnx", ".tflite", ".h5", ".mlmodel", ".mlpackage", ".bin"}
MEDIA_EXTS = {".mov", ".mp4", ".m4v", ".mkv", ".avi", ".wmv", ".flv", ".webm", ".mpg", ".mpeg", ".mts", ".m2ts", ".ts", ".3gp",
              ".mp3", ".wav", ".flac", ".aac", ".m4a", ".aiff", ".aif", ".ogg", ".wma", ".opus"}
# Case-insensitive prefixes of screenshot / screen recording file names.
SCREENSHOT_PREFIXES = ("screenshot", "screen shot", "screen recording", "cleanshot", "simulator screenshot", "simulator screen recording", "capture d", "bildschirmfoto", "snipping")
DUP_NAME_RE = re.compile(r"^(?P<base>.+?) ?(?:\((?P<n>\d+)\)|-(?P<m>\d+)| copy(?: \d+)?)(?P<ext>\.[A-Za-z0-9]{1,8})?$")

# ---------- editor extensions ----------
EXTENSION_DIRS = ["~/.vscode/extensions", "~/.vscode-insiders/extensions", "~/.vscode-oss/extensions", "~/.vscode-server/extensions",
                  "~/.vscode-server-insiders/extensions", "~/.cursor/extensions", "~/.windsurf/extensions", "~/.trae/extensions", "~/.positron/extensions"]
EXT_VERSION_RE = re.compile(r"^(?P<id>.+?)-(?P<ver>\d+(?:\.\d+)+)(?P<rest>-[A-Za-z0-9_.-]+)?$")

# VS Code family workspaceStorage roots, per OS.
WORKSPACE_STORAGE: Dict[str, List[str]] = {
    "mac": ["~/Library/Application Support/{app}/User/workspaceStorage"],
    "linux": ["~/.config/{app}/User/workspaceStorage"],
    "win": ["%APPDATA%\\{app}\\User\\workspaceStorage"],
}
VSCODE_FAMILY = ["Code", "Code - Insiders", "VSCodium", "Cursor", "Windsurf", "Positron"]

# ---------- hints: commands that free space but belong to the tool that owns the data ----------
@dataclass(frozen=True)
class Hint:
    id: str
    title: str
    cmd: Tuple[str, ...]              # empty tuple = advice only
    note: str = ""
    needs: Tuple[str, ...] = ()       # executables that must exist for the hint to show
    os: Tuple[str, ...] = ("mac", "linux", "win")
    runnable: bool = True             # False: show and copy only (needs sudo / interactive)
    exists: Tuple[str, ...] = ()      # show only if one of these paths exists


HINTS: List[Hint] = [
    Hint("docker", "Docker: drop unused images, containers, volumes and build cache", ("docker", "system", "prune", "-a", "--volumes", "-f"),
         "Removes every image not used by a running container. On Docker Desktop also shrink the disk: Settings > Resources > Disk image size.", needs=("docker",)),
    Hint("brew", "Homebrew: remove old versions and downloads", ("brew", "cleanup", "--prune=all", "-s"), needs=("brew",), os=UNIX),
    Hint("simctl", "Xcode: delete simulators for runtimes that are no longer installed", ("xcrun", "simctl", "delete", "unavailable"), needs=("xcrun",), os=MAC, exists=("~/Library/Developer/CoreSimulator",)),
    Hint("tmutil", "Time Machine: list local snapshots (they hold 'purgeable' space)", ("tmutil", "listlocalsnapshots", "/"),
         "Delete one with: tmutil deletelocalsnapshots <date>. macOS also purges them when space is low.", needs=("tmutil",), os=MAC),
    Hint("npm", "npm: clear the download cache", ("npm", "cache", "clean", "--force"), needs=("npm",)),
    Hint("yarn", "Yarn: clear the cache", ("yarn", "cache", "clean"), needs=("yarn",)),
    Hint("pnpm", "pnpm: remove store entries no project links any more", ("pnpm", "store", "prune"), needs=("pnpm",)),
    Hint("pip", "pip: purge the wheel cache", ("pip3", "cache", "purge"), needs=("pip3",)),
    Hint("uv", "uv: clear the cache", ("uv", "cache", "clean"), needs=("uv",)),
    Hint("nuget", "NuGet: clear every local cache (packages restore on next build)", ("dotnet", "nuget", "locals", "all", "--clear"), needs=("dotnet",)),
    Hint("go", "Go: clear the module cache", ("go", "clean", "-modcache"), needs=("go",)),
    Hint("conda", "conda: remove unused packages and caches", ("conda", "clean", "--all", "-y"), needs=("conda",)),
    Hint("gradle", "Gradle: stop daemons so cache folders can be removed", ("gradle", "--stop"), needs=("gradle",)),
    Hint("flatpak", "Flatpak: uninstall unused runtimes", ("flatpak", "uninstall", "--unused", "-y"), needs=("flatpak",), os=LINUX),
    Hint("journal", "systemd journal: cap the log size", ("sudo", "journalctl", "--vacuum-size=200M"), needs=("journalctl",), os=LINUX, runnable=False),
    Hint("apt", "APT: clear downloaded .deb files", ("sudo", "apt-get", "clean"), needs=("apt-get",), os=LINUX, runnable=False),
    Hint("cleanmgr", "Windows Disk Cleanup (system files, Windows.old, update leftovers)", ("cleanmgr",), needs=("cleanmgr",), os=WIN),
    Hint("dism", "Windows component store cleanup (run as administrator)", ("Dism", "/Online", "/Cleanup-Image", "/StartComponentCleanup"), os=WIN, runnable=False),
    Hint("wsl", "WSL: compact a distro's virtual disk after deleting files inside it", ("wsl", "--shutdown"),
         "Then in an elevated PowerShell: Optimize-VHD -Path <ext4.vhdx> -Mode Full", needs=("wsl",), os=WIN, runnable=False),
    Hint("about-storage", "macOS: Apple menu > About This Mac > Storage > Manage shows system-managed and purgeable space", (), os=MAC, runnable=False),
    Hint("storage-sense", "Windows: Settings > System > Storage > Storage Sense removes temp files and empties the Recycle Bin on a schedule", (), os=WIN, runnable=False),
]


def category_tier(category: str) -> int:
    return CATEGORIES[category]["tier"]


def cache_dir_category(name: str) -> Optional[str]:
    return CACHE_DIR_NAMES.get(name)


def is_browser_path(path: str) -> bool:
    return any(m in path for m in BROWSER_MARKERS)


def project_kinds(names) -> set:
    kinds = set()
    for kind, markers in PROJECT_MARKERS.items():
        if any(m in names for m in markers):
            kinds.add(kind)
    if any(n.endswith(".tf") for n in names):
        kinds.add("terraform")
    if any(n.endswith((".csproj", ".fsproj", ".vbproj", ".sln", ".slnx")) for n in names):
        kinds.add("dotnet")
    if any(n.endswith((".xcodeproj", ".xcworkspace")) for n in names):
        kinds.add("xcode")
    return kinds


def artifact_for(name: str, kinds: set) -> Optional[Tuple[str, str]]:
    spec = ARTIFACT_DIRS.get(name)
    if not spec:
        return None
    required, reason, fix = spec
    if required is None or any(k in kinds for k in required):
        return reason, fix
    return None


def is_screenshot_name(name: str) -> bool:
    low = name.lower()
    return low.startswith(SCREENSHOT_PREFIXES)


def parse_extension_dir(name: str):
    """'ms-python.python-2026.10.0-darwin-arm64' -> ('ms-python.python', (2026,10,0), '-darwin-arm64')."""
    m = EXT_VERSION_RE.match(name)
    if not m or "." not in m.group("id"):
        return None
    ver = tuple(int(x) for x in m.group("ver").split("."))
    return m.group("id"), ver, m.group("rest") or ""
