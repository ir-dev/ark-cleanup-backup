"""Small helpers shared by the scanner, actions and server."""
from __future__ import annotations

import hashlib
import os
import sys
import time
from pathlib import Path

IS_MAC = sys.platform == "darwin"
IS_WIN = os.name == "nt"
IS_LINUX = sys.platform.startswith("linux")
OS_KEY = "mac" if IS_MAC else ("win" if IS_WIN else "linux")

# macOS: file whose bytes live in iCloud, not on this disk.
SF_DATALESS = 0x40000000
# Windows file attributes for cloud placeholders and reparse points.
WIN_OFFLINE = 0x1000
WIN_RECALL_ON_OPEN = 0x40000
WIN_RECALL_ON_DATA_ACCESS = 0x400000
WIN_REPARSE_POINT = 0x400


def data_dir(home) -> Path:
    """~/.ark-cleanup: the keep list and the running app's instance record.

    Before the rename to ARK Cleanup (0.3.0) this folder was ~/.reclaim; the first call moves it over once, so the
    keep list survives the update. If the move fails (a read-only home, say) the new folder simply starts empty.
    """
    home = Path(home)
    new, old = home / ".ark-cleanup", home / ".reclaim"
    if not new.exists() and old.is_dir() and not old.is_symlink():
        try:
            old.rename(new)
        except OSError:
            pass
    return new


def alloc_size(st: os.stat_result) -> int:
    """Bytes the file really occupies on disk (sparse and cloned files count what they use)."""
    blocks = getattr(st, "st_blocks", None)
    if blocks is not None:
        return int(blocks) * 512
    return int(st.st_size)


def is_placeholder(st: os.stat_result) -> bool:
    """True when the content is not on this disk (iCloud / OneDrive on-demand placeholders)."""
    if getattr(st, "st_flags", 0) & SF_DATALESS:
        return True
    attrs = getattr(st, "st_file_attributes", 0)
    return bool(attrs & (WIN_OFFLINE | WIN_RECALL_ON_OPEN | WIN_RECALL_ON_DATA_ACCESS))


def is_reparse(st: os.stat_result) -> bool:
    return bool(getattr(st, "st_file_attributes", 0) & WIN_REPARSE_POINT)


def item_id(path: str) -> str:
    """Stable id for a path: the same path always gets the same id."""
    return hashlib.sha1(path.encode("utf-8", "surrogateescape")).hexdigest()[:12]


def human(n: float) -> str:
    n = float(n)
    for unit in ("B", "KB", "MB", "GB", "TB"):
        if n < 1024 or unit == "TB":
            if unit == "B":
                return "%d B" % n
            return ("%.1f %s" % (n, unit)).replace(".0 ", " ")
        n /= 1024.0
    return "%.1f TB" % n


def days_since(ts: float, now: float = None) -> int:
    now = time.time() if now is None else now
    return max(0, int((now - ts) // 86400))


def expand(pattern: str, home: Path) -> str:
    """Expand $VARS / %VARS% and a leading ~ against the given home."""
    p = os.path.expandvars(pattern)
    if p == "~" or p.startswith("~/") or p.startswith("~\\"):
        p = str(home) + p[1:]
    return p


def mount_point(path: str) -> str:
    """Walk up until the device changes; that directory is the mount point."""
    path = os.path.abspath(path)
    try:
        dev = os.lstat(path).st_dev
    except OSError:
        return os.path.abspath(os.sep)
    while True:
        parent = os.path.dirname(path)
        if parent == path:
            return path
        try:
            if os.lstat(parent).st_dev != dev:
                return path
        except OSError:
            return path
        path = parent
