"""Things the screen can do to the disk: move to Trash, delete, empty Trash, reveal, run a hint."""
from __future__ import annotations

import os
import shutil
import stat
import subprocess
import sys
import time
import urllib.parse
from pathlib import Path
from typing import Iterable, List, Optional, Tuple

from .util import IS_LINUX, IS_MAC, IS_WIN, mount_point


class ActionError(Exception):
    pass


# ----------------------------------------------------------------------- guards
def protected_paths(home: Path) -> set:
    base = {os.path.abspath(os.sep), str(home), os.path.dirname(str(home))}
    for name in ("Library", "Documents", "Desktop", "Downloads", "Pictures", "Movies", "Music", ".ssh", ".gnupg", ".claude",
                 "AppData", ".config", ".local", ".local/share", "Applications"):
        base.add(os.path.normpath(os.path.join(str(home), name)))
    for sysdir in ("/System", "/Library", "/Applications", "/usr", "/bin", "/sbin", "/etc", "/var", "/private", "/opt",
                   "C:\\Windows", "C:\\Program Files", "C:\\Program Files (x86)", "C:\\Users"):
        base.add(os.path.normpath(sysdir))
    return base


def assert_deletable(path: str, home: Path) -> None:
    norm = os.path.normpath(os.path.abspath(path))
    if norm in protected_paths(home):
        raise ActionError("refusing to delete a protected location: %s" % norm)
    if len(Path(norm).parts) < 3:
        raise ActionError("refusing to delete a top-level path: %s" % norm)
    if not os.path.lexists(norm):
        raise ActionError("already gone")


# ----------------------------------------------------------------------- delete
def _on_rm_error(func, path, exc_info):
    try:
        os.chmod(path, stat.S_IWRITE | stat.S_IREAD | stat.S_IEXEC)
        func(path)
    except OSError:
        raise


def delete_permanently(path: str) -> None:
    if os.path.islink(path) or not os.path.isdir(path):
        os.unlink(path)
        return
    if sys.version_info >= (3, 12):
        shutil.rmtree(path, onexc=lambda f, p, e: _on_rm_error(f, p, e))
    else:
        shutil.rmtree(path, onerror=_on_rm_error)


def empty_directory(path: str) -> Tuple[int, List[str]]:
    """Delete everything inside path, keep path itself (used for the Trash folder)."""
    removed, errors = 0, []
    try:
        entries = sorted(os.scandir(path), key=lambda e: e.name)
    except OSError as exc:
        return 0, [str(exc)]
    for e in entries:
        try:
            delete_permanently(e.path)
            removed += 1
        except OSError as exc:
            errors.append("%s: %s" % (e.name, exc))
    return removed, errors


# ----------------------------------------------------------------------- trash
def _unique_dest(folder: str, name: str) -> str:
    dest = os.path.join(folder, name)
    if not os.path.lexists(dest):
        return dest
    stem, ext = os.path.splitext(name)
    stamp = time.strftime("%H.%M.%S")
    dest = os.path.join(folder, "%s %s%s" % (stem, stamp, ext))
    n = 1
    while os.path.lexists(dest):
        n += 1
        dest = os.path.join(folder, "%s %s-%d%s" % (stem, stamp, n, ext))
    return dest


def trash_folder_for(path: str, home: Path) -> str:
    """The Trash folder on the same volume as path (macOS / Linux)."""
    home_mount = mount_point(str(home))
    path_mount = mount_point(path)
    if IS_MAC:
        if path_mount == home_mount:
            return str(home / ".Trash")
        return os.path.join(path_mount, ".Trashes", str(os.getuid()))
    xdg = os.environ.get("XDG_DATA_HOME") or str(home / ".local" / "share")
    if path_mount == home_mount:
        return os.path.join(xdg, "Trash")
    return os.path.join(path_mount, ".Trash-%d" % os.getuid())


def move_to_trash(path: str, home: Path, trash_dir: Optional[str] = None) -> str:
    """Move path into the Trash / Recycle Bin and return where it went."""
    if IS_WIN and trash_dir is None:
        _windows_recycle(path)
        return "Recycle Bin"
    folder = trash_dir or trash_folder_for(path, home)
    name = os.path.basename(path.rstrip(os.sep))
    if IS_LINUX and trash_dir is None:
        files_dir = os.path.join(folder, "files")
        info_dir = os.path.join(folder, "info")
        os.makedirs(files_dir, exist_ok=True)
        os.makedirs(info_dir, exist_ok=True)
        dest = _unique_dest(files_dir, name)
        info = os.path.join(info_dir, os.path.basename(dest) + ".trashinfo")
        with open(info, "w", encoding="utf-8") as f:
            f.write("[Trash Info]\nPath=%s\nDeletionDate=%s\n" % (urllib.parse.quote(os.path.abspath(path)), time.strftime("%Y-%m-%dT%H:%M:%S")))
        os.rename(path, dest)
        return dest
    os.makedirs(folder, exist_ok=True)
    dest = _unique_dest(folder, name)
    os.rename(path, dest)
    return dest


def _windows_recycle(path: str) -> None:
    import ctypes
    from ctypes import wintypes

    class SHFILEOPSTRUCTW(ctypes.Structure):
        _fields_ = [("hwnd", wintypes.HWND), ("wFunc", wintypes.UINT), ("pFrom", wintypes.LPCWSTR), ("pTo", wintypes.LPCWSTR),
                    ("fFlags", ctypes.c_uint16), ("fAnyOperationsAborted", wintypes.BOOL), ("hNameMappings", ctypes.c_void_p),
                    ("lpszProgressTitle", wintypes.LPCWSTR)]

    FO_DELETE, FOF_ALLOWUNDO, FOF_NOCONFIRMATION, FOF_SILENT, FOF_NOERRORUI = 3, 0x40, 0x10, 0x4, 0x400
    op = SHFILEOPSTRUCTW()
    op.wFunc = FO_DELETE
    op.pFrom = os.path.abspath(path) + "\0\0"
    op.fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI
    result = ctypes.windll.shell32.SHFileOperationW(ctypes.byref(op))
    if result != 0 or op.fAnyOperationsAborted:
        raise OSError("Recycle Bin refused the file (code %d)" % result)


def empty_trash(home: Path) -> Tuple[int, List[str]]:
    """Permanently remove the Trash / Recycle Bin contents."""
    if IS_WIN:
        import ctypes
        SHERB_NOCONFIRMATION, SHERB_NOPROGRESSUI, SHERB_NOSOUND = 1, 2, 4
        r = ctypes.windll.shell32.SHEmptyRecycleBinW(None, None, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND)
        return (1, []) if r in (0, -2147418113) else (0, ["SHEmptyRecycleBin returned %d" % r])
    if IS_MAC:
        folders = [str(home / ".Trash")]
        vols = "/Volumes"
        if os.path.isdir(vols):
            for v in sorted(os.listdir(vols)):
                t = os.path.join(vols, v, ".Trashes", str(os.getuid()))
                if os.path.isdir(t):
                    folders.append(t)
    else:
        xdg = os.environ.get("XDG_DATA_HOME") or str(home / ".local" / "share")
        folders = [os.path.join(xdg, "Trash", "files"), os.path.join(xdg, "Trash", "info")]
    removed, errors = 0, []
    for f in folders:
        if os.path.isdir(f):
            r, e = empty_directory(f)
            removed += r
            errors += e
    return removed, errors


# ----------------------------------------------------------------------- reveal
def reveal(path: str) -> None:
    if IS_MAC:
        subprocess.Popen(["open", "-R", path])
    elif IS_WIN:
        subprocess.Popen(["explorer", "/select,", os.path.normpath(path)])
    else:
        target = path if os.path.isdir(path) else os.path.dirname(path)
        subprocess.Popen(["xdg-open", target])


# The prompt and the starting folder travel as arguments, never inside the script, so no name can change what it does.
_CHOOSE_FOLDER = ("on run argv", "activate",
                  "set f to choose folder with prompt (item 1 of argv) default location ((item 2 of argv) as POSIX file)",
                  "return POSIX path of f", "end run")


def choose_folder(prompt: str, start: str) -> Optional[str]:
    """Ask for a folder in macOS's own Choose window, in front of everything. Its absolute path, or None when the
    person cancelled. Raises ActionError when the window could not be shown."""
    if not IS_MAC:
        raise ActionError("choosing a folder here needs macOS")
    cmd = ["/usr/bin/osascript"]
    for line in _CHOOSE_FOLDER:
        cmd += ["-e", line]
    try:
        proc = subprocess.run(cmd + [prompt, start], capture_output=True, text=True, timeout=1800,
                              stdin=subprocess.DEVNULL)
    except (OSError, subprocess.TimeoutExpired):
        raise ActionError("ARK Cleanup could not open the window to choose a folder")
    if proc.returncode != 0:
        if "-128" in (proc.stderr or ""):          # "User canceled."
            return None
        raise ActionError("ARK Cleanup could not open the window to choose a folder")
    path = proc.stdout.strip()
    return os.path.normpath(path) if path else None


# ----------------------------------------------------------------------- hints
def run_command(cmd: Iterable[str], timeout: int = 900) -> Tuple[int, str]:
    try:
        proc = subprocess.run(list(cmd), capture_output=True, text=True, timeout=timeout)
    except FileNotFoundError as exc:
        return 127, str(exc)
    except subprocess.TimeoutExpired:
        return 124, "timed out after %d s" % timeout
    out = (proc.stdout or "") + (("\n" + proc.stderr) if proc.stderr else "")
    return proc.returncode, out.strip()[-20000:]
