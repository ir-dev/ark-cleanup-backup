# -*- mode: python ; coding: utf-8 -*-
"""PyInstaller spec for ARK Cleanup.app.

Run it through packaging/macos/build.sh, which prepares the icon and a Python for the bundle, or
directly from a venv that has flask and pyinstaller:  pyinstaller packaging/macos/ark_cleanup.spec

Environment:
  ARK_CLEANUP_ICON        path to the .icns (default build/macos/AppIcon.icns; skipped when missing)
  CODESIGN_IDENTITY   "Developer ID Application: Name (TEAMID)"; unset = ad-hoc signature
"""
import os
import sys
from pathlib import Path

ROOT = Path(SPECPATH).resolve().parents[1]  # noqa: F821  (SPECPATH is set by PyInstaller)
sys.path.insert(0, str(ROOT))
from ark_cleanup import __version__  # noqa: E402

ICON = os.environ.get("ARK_CLEANUP_ICON") or str(ROOT / "build" / "macos" / "AppIcon.icns")
IDENTITY = os.environ.get("CODESIGN_IDENTITY") or None
ENTITLEMENTS = str(ROOT / "packaging" / "macos" / "entitlements.plist") if IDENTITY else None
BUNDLE_ID = "co.immanuel.arkcleanup"

a = Analysis(
    [str(ROOT / "packaging" / "macos" / "launcher.py")],
    pathex=[str(ROOT)],
    binaries=[],
    datas=[
        (str(ROOT / "ark_cleanup" / "static"), "ark_cleanup/static"),
        (str(ROOT / "ark_cleanup" / "web" / "static"), "ark_cleanup/web/static"),
        (str(ROOT / "ark_cleanup" / "web" / "templates"), "ark_cleanup/web/templates"),
    ],
    hiddenimports=["ark_cleanup.web", "ark_cleanup.desktop", "ark_cleanup.backup"],
    hookspath=[],
    runtime_hooks=[],
    excludes=["tkinter", "unittest", "pydoc", "pydoc_data", "test", "lib2to3", "xmlrpc", "curses", "sqlite3"],
    noarchive=False,
)
pyz = PYZ(a.pure)
exe = EXE(
    pyz,
    a.scripts,
    [],
    exclude_binaries=True,
    name="ARKCleanup",  # the executable inside Contents/MacOS; people see the bundle name
    debug=False,
    bootloader_ignore_signals=False,
    strip=False,
    upx=False,
    console=False,
    disable_windowed_traceback=False,
    argv_emulation=False,
    target_arch=None,  # the CPU of the building Mac
    codesign_identity=IDENTITY,
    entitlements_file=ENTITLEMENTS,
)
coll = COLLECT(exe, a.binaries, a.datas, strip=False, upx=False, name="ARKCleanup")
app = BUNDLE(
    coll,
    name="ARK Cleanup.app",
    icon=ICON if os.path.exists(ICON) else None,
    bundle_identifier=BUNDLE_ID,
    version=__version__,
    info_plist={
        "CFBundleName": "ARK Cleanup",
        "CFBundleDisplayName": "ARK Cleanup",
        "CFBundleShortVersionString": __version__,
        "CFBundleVersion": __version__,
        "LSMinimumSystemVersion": "11.0",
        # No Dock icon or menu bar: the screen lives in the browser and has its own Quit button.
        "LSUIElement": True,
        "LSApplicationCategoryType": "public.app-category.utilities",
        "NSHighResolutionCapable": True,
        "NSHumanReadableCopyright": "Immanuel R",
        # Move to a drive (macOS 15+ asks before an app reaches devices on the home network): FTP to the router's
        # drive, the router check on ports 445/21 and Bonjour browsing, only when the person asks.
        "NSLocalNetworkUsageDescription": "ARK Cleanup connects to the drive on your router or NAS, only when you "
                                          "ask it to find a drive, or to move or back up files to one.",
        "NSBonjourServices": ["_smb._tcp", "_ftp._tcp"],
    },
)
