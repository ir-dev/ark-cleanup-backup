"""Plain-language names for the guided screen: which app an item belongs to and what removing it means."""
from __future__ import annotations

import os
import re
from typing import Dict, Tuple

# Category -> how a non-technical person should read it.
PLAIN: Dict[str, Dict[str, str]] = {
    "trash": dict(label="Trash", what="Things you already deleted, still taking space.", after="Gone for good. The space comes back right away."),
    "app-cache": dict(label="Temporary app files", what="Copies an app keeps so it opens faster next time.", after="The app makes new ones. The first launch may take a moment longer."),
    "browser-cache": dict(label="Saved website files", what="Pages, pictures and scripts your browser stored to load sites faster.", after="Sites load from the internet again. You stay signed in."),
    "pkg-cache": dict(label="Downloaded tool parts", what="Pieces a developer tool downloaded and kept in case they are needed again.", after="Downloaded again automatically if a project needs them."),
    "build-cache": dict(label="Build scratch files", what="Intermediate files a development tool wrote while building.", after="Rebuilt the next time you build. Nothing of yours is lost."),
    "logs": dict(label="Activity logs", what="Notes apps write about what they did, for troubleshooting.", after="Nothing to lose. Quit the app first if it is running."),
    "updater-leftover": dict(label="Old update files", what="Downloads kept after an update was already installed.", after="Nothing to lose."),
    "old-ext-version": dict(label="Old editor extension versions", what="A newer version of the same extension is installed.", after="The current version keeps working."),
    "orphaned-data": dict(label="Leftovers from deleted folders", what="Settings for project folders that no longer exist.", after="Nothing to lose."),
    "dev-artifact": dict(label="Developer packages & build output", what="Files a coding project downloaded or generated. Your own code is untouched.", after="One command recreates them when you next work on that project."),
    "restorable-pkgs": dict(label="Re-downloadable tool data", what="Libraries and components a tool keeps on hand.", after="Downloaded again the next time a project needs them."),
    "ml-cache": dict(label="Cached AI models & datasets", what="Models a framework downloaded while you ran it.", after="Downloaded again on the next run. Can be large."),
    "installer": dict(label="Used installers", what="Setup files for apps you have most likely already installed.", after="Download again from the maker if you ever need it."),
    "archive": dict(label="Old downloaded archives", what="Zip and similar files in Downloads, usually already unpacked.", after="Download again if needed."),
    "duplicate": dict(label="Duplicate copies", what="Exactly the same as another file that stays.", after="The other copy remains."),
    "screenshots": dict(label="Old screenshots & recordings", what="Screen captures older than three months.", after="Nothing to lose unless you still need them."),
    "simulator": dict(label="Phone simulators", what="Virtual phones used by developer tools.", after="Recreated by the tool when used again."),
    "large-file": dict(label="Big files", what="Large files only you can judge.", after="Up to you."),
    "large-media": dict(label="Big videos & audio", what="Large movies, recordings or music.", after="Up to you. Consider moving them to an external drive."),
    "stale-download": dict(label="Forgotten downloads", what="Files in Downloads you have not touched in months.", after="Up to you."),
    "vm-image": dict(label="Virtual machines & containers", what="Disk images that hold whole virtual computers or containers.", after="Everything inside is lost. Prune from the tool first."),
    "ml-models": dict(label="Downloaded AI models", what="Model files you downloaded on purpose.", after="Download again from the model site if needed."),
    "backup": dict(label="Phone backups", what="Backups of an iPhone or iPad.", after="Make a fresh backup first if you still need one."),
    "xcode-archives": dict(label="App release archives", what="Needed to read crash reports of apps you shipped.", after="Keep the ones for versions still in use."),
    "app-data": dict(label="Large app data", what="A big folder inside an app's data that is usually regenerable.", after="Check the app before removing."),
}

TIER_CARDS: Dict[int, Dict[str, str]] = {
    1: dict(title="Safe to clean", tagline="Temporary files your apps keep to start faster. They come back on their own, so there is nothing to lose.", cta="Clean all of this", tone="green"),
    2: dict(title="Easy to get back", tagline="Installers you already used, developer packages and tool downloads. Anything here can be downloaded or rebuilt again in minutes.", cta="Choose what to remove", tone="amber"),
    3: dict(title="Worth a look", tagline="Large files only you can judge: videos, virtual machines, AI models, forgotten downloads. Nothing here goes unless you pick it.", cta="Have a look", tone="violet"),
}

# Folder or bundle name -> the name people know.
KNOWN: Dict[str, str] = {
    "google": "Google Chrome", "google-chrome": "Google Chrome", "chrome": "Google Chrome", "chromium": "Chromium",
    "bravesoftware": "Brave Browser", "com.brave.browser": "Brave Browser", "firefox": "Firefox", "mozilla": "Firefox",
    "microsoft edge": "Microsoft Edge", "com.microsoft.edgemac": "Microsoft Edge", "company.thebrowser.browser": "Arc",
    "code": "Visual Studio Code", "code - insiders": "Visual Studio Code Insiders", "com.microsoft.vscode": "Visual Studio Code",
    "com.microsoft.vscode.shipit": "Visual Studio Code updates", ".vscode": "Visual Studio Code", "cursor": "Cursor", ".cursor": "Cursor",
    "claude": "Claude", ".claude": "Claude Code", "com.anthropic.claudefordesktop": "Claude",
    "com.docker.docker": "Docker Desktop", ".docker": "Docker", "com.microsoft.teams2": "Microsoft Teams", "ubf8t346g9.com.microsoft.teams": "Microsoft Teams",
    "com.microsoft.m365copilot": "Microsoft 365 Copilot", "com.microsoft.word": "Microsoft Word", "com.microsoft.excel": "Microsoft Excel",
    "com.microsoft.powerpoint": "Microsoft PowerPoint", "com.microsoft.outlook": "Microsoft Outlook", "com.microsoft.onenote.mac": "Microsoft OneNote",
    "onedrive": "OneDrive", "com.apple.mail": "Mail", "com.apple.safari": "Safari", "com.apple.python": "Python (macOS)",
    "com.apple.dt.xcode": "Xcode", "xcode": "Xcode", "coresimulator": "iOS Simulator", "xcpgdevices": "Xcode Playgrounds",
    "com.apple.wallpaper": "macOS wallpapers", "com.apple.mediaanalysisd": "macOS photo analysis", "com.apple.geod": "Apple Maps",
    "com.apple.preview": "Preview", "geoservices": "Apple Maps", "com.apple.quicklook.thumbnailsd": "macOS previews",
    "slack": "Slack", "discord": "Discord", "spotify": "Spotify", "postman": "Postman", "pgadmin 4": "pgAdmin", "zoom.us": "Zoom", "us.zoom.xos": "Zoom",
    "notion": "Notion", "figma": "Figma", "whatsapp": "WhatsApp", "telegram": "Telegram", "steam": "Steam", "adobe": "Adobe",
    "pip": "pip (Python packages)", "uv": "uv (Python packages)", "pypoetry": "Poetry (Python packages)", ".npm": "npm (JavaScript packages)",
    "yarn": "Yarn (JavaScript packages)", ".yarn": "Yarn (JavaScript packages)", "pnpm": "pnpm (JavaScript packages)", ".bun": "Bun",
    "homebrew": "Homebrew", "cocoapods": "CocoaPods (iOS packages)", ".cocoapods": "CocoaPods (iOS packages)", "ms-playwright": "Playwright browsers",
    "puppeteer": "Puppeteer browser", "huggingface": "Hugging Face models", "torch": "PyTorch", ".nuget": "NuGet (.NET packages)", "nuget": "NuGet (.NET packages)",
    ".dotnet": ".NET", ".gradle": "Gradle (Android/Java)", ".m2": "Maven (Java)", ".cargo": "Rust packages", "go": "Go packages",
    ".android": "Android emulator", "android": "Android SDK", ".pub-cache": "Dart/Flutter packages", ".lmstudio": "LM Studio", ".ollama": "Ollama",
    "codex-runtimes": "Codex", ".codex": "Codex", "node-gyp": "Node.js build tools", "typescript": "TypeScript", "deno": "Deno", "prisma": "Prisma",
    "reactnative": "React Native", "dotslash": "DotSlash", "mobilesync": "iPhone backups", "itunes": "iTunes / iPhone updates", ".trash": "Trash",
    "crashreporter": "macOS crash reports", "diagnosticreports": "macOS crash reports", "saved application state": "macOS window states",
    "visualstudio": "Visual Studio", "microsoft": "Microsoft", "jetbrains": "JetBrains IDEs", "googleupdater": "Google updater",
    "downloads": "Downloads", "desktop": "Desktop", "documents": "Documents", "movies": "Movies", "pictures": "Pictures", "music": "Music",
    "temp": "Windows temporary files", "crashdumps": "Windows crash dumps", "wer": "Windows error reports", "packages": "Windows Store apps",
}

_GENERIC_SUBDIRS = {"android", "ios", "macos", "web", "app", "apps", "src", "source", "packages", "api", "server", "client", "frontend",
                    "backend", "lib", "libs", "services", "modules", "tests", "test", "samples", "sample", "examples", "example", "scripts", "tools"}
_PROJECT_ARTIFACTS = {"bin", "obj", "node_modules", "target", "build", "dist", "out", ".next", ".nuxt", ".venv", "venv", "env", "pods", ".dart_tool",
                      ".gradle", "__pycache__", ".pytest_cache", ".mypy_cache", ".ruff_cache", ".tox", "coverage", "testresults", ".vs", ".terraform",
                      "vendor", "_build", "deps", "derivedata", ".turbo", ".parcel-cache", ".angular", ".vite", ".cache", "htmlcov", ".eggs"}


def pretty(name: str) -> str:
    low = name.lower()
    if low in KNOWN:
        return KNOWN[low]
    for prefix in ("com.", "org.", "net.", "io."):
        if low.startswith(prefix):
            parts = name.split(".")
            return parts[-1] if parts[-1].lower() not in ("mac", "osx", "app") else parts[-2]
    return name


def owner_of(path: str, home: str, category: str, os_key: str) -> str:
    """The app, tool or folder a person would say this belongs to."""
    norm = path.replace("\\", "/")
    home_n = home.replace("\\", "/").rstrip("/") + "/"
    if not norm.startswith(home_n):
        if "/var/folders/" in norm or norm.startswith("/private/var/folders/"):
            return "macOS system cache"
        return "System"
    parts = norm[len(home_n):].split("/")
    if not parts or not parts[0]:
        return "Home folder"
    top = parts[0]
    if os_key == "mac" and top == "Library" and len(parts) > 1:
        sub = parts[1]
        if sub in ("Caches", "Logs", "Containers", "Group Containers", "Application Support", "Saved Application State") and len(parts) > 2:
            app = parts[2]
            if app == "Google" and len(parts) > 3:
                app = parts[3]
            if sub == "Logs" and len(parts) == 3 and not os.path.isdir(path):
                return "macOS logs"
            return pretty(app)
        if sub == "Developer" and len(parts) > 2:
            return pretty(parts[2])
        if sub == "Android":
            return "Android SDK"
        if sub == "iTunes":
            return "iPhone updates"
        if sub == "pnpm":
            return "pnpm (JavaScript packages)"
        return pretty(sub)
    if os_key == "win" and top == "AppData" and len(parts) > 2:
        app = parts[2]
        if app in ("Microsoft", "Google", "Packages") and len(parts) > 3:
            app = parts[3]
        return pretty(app)
    if os_key == "linux" and top in (".config", ".local", ".var", "snap") and len(parts) > 1:
        app = parts[1]
        if top == ".local" and len(parts) > 2:
            app = parts[2]
        if top == ".var" and len(parts) > 2:
            app = parts[2]
        return pretty(app)
    if top == ".cache" and len(parts) > 1:
        return pretty(parts[1])
    if top.startswith("."):
        return pretty(top)
    if category == "dev-artifact":
        # The last component is the artifact itself. The project is the nearest ancestor that is
        # neither another artifact folder nor a generic sub-folder name such as "src" or "android".
        idx = len(parts) - 2
        while idx > 0 and parts[idx].lower() in _PROJECT_ARTIFACTS | _GENERIC_SUBDIRS:
            idx -= 1
        return "Project: " + parts[max(idx, 0)]
    if len(parts) > 2:
        return pretty(top) + " › " + parts[1]
    return pretty(top)


def decorate(item: dict, home: str, os_key: str) -> dict:
    plain = PLAIN.get(item["category"]) or {"label": item.get("label", ""), "what": item.get("reason", ""), "after": item.get("fix", "")}
    item["owner"] = owner_of(item["path"], home, item["category"], os_key)
    item["plain_label"] = plain["label"]
    item["plain_what"] = plain["what"]
    item["plain_after"] = plain["after"]
    return item
