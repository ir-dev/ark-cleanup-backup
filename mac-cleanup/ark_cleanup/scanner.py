"""Scan the disk and turn the rule catalogue into a ranked list of items.

Phases (all deterministic: fixed rules, sorted traversal, no sampling):
  1. rules        - known locations for this OS
  2. cache walk   - cache-named folders inside app data (depth limited)
  3. home walk    - project artifacts, installers, archives, large files, stale downloads,
                    screenshots and duplicate candidates under the scan roots
  4. editors      - superseded extension versions, orphaned workspace storage
  5. duplicates   - hash candidates of equal size
  6. finalize     - drop nested/empty items, apply the keep list, score and sort
"""
from __future__ import annotations

import glob
import hashlib
import json
import math
import os
import re
import shutil
import threading
import time
from concurrent.futures import ThreadPoolExecutor, Future
from dataclasses import dataclass, field, asdict
from pathlib import Path
from typing import Dict, List, Optional, Set, Tuple
from urllib.parse import urlparse, unquote
from urllib.request import url2pathname

from . import rules as R
from .util import OS_KEY, alloc_size, data_dir, days_since, expand, is_placeholder, is_reparse, item_id, human

MB = 1024 * 1024
GB = 1024 * MB


@dataclass
class Item:
    id: str
    path: str
    kind: str               # 'dir' | 'file' | 'trash'
    category: str
    tier: int
    size: int = 0
    files: int = 0
    mtime: float = 0.0
    used: float = 0.0       # last use = max(mtime, atime)
    reason: str = ""
    fix: str = ""
    group: str = ""         # duplicate group id
    keep: bool = False
    score: float = 0.0
    status: str = ""        # '', 'deleted', 'trashed', 'error: ...'
    source: str = ""        # which phase produced it

    @property
    def age_days(self) -> int:
        return days_since(self.used or self.mtime) if (self.used or self.mtime) else 0

    def to_dict(self) -> dict:
        d = asdict(self)
        d["age_days"] = self.age_days
        d["label"] = R.CATEGORIES[self.category]["label"]
        return d


@dataclass
class Config:
    home: Path = field(default_factory=Path.home)
    roots: List[Path] = field(default_factory=list)       # creative walk roots; default [home]
    large_mb: int = 250
    stale_days: int = 180
    dup_min_mb: int = 5
    screenshot_days: int = 90
    installer_days: int = 1
    archive_days: int = 30
    stale_min_mb: int = 10
    big_log_mb: int = 50
    full_hash_max_gb: int = 2
    workers: int = 0
    keep_file: Optional[Path] = None
    skip_rules: bool = False          # tests: only walk the given roots
    skip_cache_walk: bool = False
    skip_editors: bool = False
    os_key: str = OS_KEY

    def __post_init__(self):
        self.home = Path(self.home)
        if not self.roots:
            self.roots = [self.home]
        self.roots = [Path(r) for r in self.roots]
        if not self.workers:
            self.workers = min(32, (os.cpu_count() or 4) * 4)
        if self.keep_file is None:
            self.keep_file = data_dir(self.home) / "keep.json"


def measure(path: str, stop: Optional[threading.Event] = None, progress=None) -> Tuple[int, int, float]:
    """Allocated bytes, file count and newest mtime under path. Skips symlinks,
    cloud placeholders and counts hard-linked files once."""
    total = 0
    files = 0
    newest = 0.0
    seen: Set[Tuple[int, int]] = set()
    stack = [path]
    tick = 0
    while stack:
        if stop is not None and stop.is_set():
            break
        d = stack.pop()
        try:
            it = os.scandir(d)
        except OSError:
            continue
        with it:
            for e in it:
                try:
                    if e.is_symlink():
                        continue
                    if e.is_dir(follow_symlinks=False):
                        stack.append(e.path)
                        continue
                    st = e.stat(follow_symlinks=False)
                except OSError:
                    continue
                if is_placeholder(st):
                    continue
                if st.st_nlink > 1:
                    key = (st.st_dev, st.st_ino)
                    if key in seen:
                        continue
                    seen.add(key)
                total += alloc_size(st)
                files += 1
                if st.st_mtime > newest:
                    newest = st.st_mtime
                tick += 1
                if progress is not None and tick % 2000 == 0:
                    progress(2000)
    if progress is not None and tick % 2000:
        progress(tick % 2000)
    return total, files, newest


def quick_hash(path: str, size: int) -> str:
    h = hashlib.blake2b(digest_size=16)
    h.update(str(size).encode())
    with open(path, "rb") as f:
        h.update(f.read(65536))
        if size > 131072:
            f.seek(-65536, os.SEEK_END)
            h.update(f.read(65536))
    return h.hexdigest()


def full_hash(path: str) -> str:
    h = hashlib.blake2b(digest_size=20)
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(4 * MB), b""):
            h.update(chunk)
    return h.hexdigest()


class Scanner:
    def __init__(self, cfg: Config):
        self.cfg = cfg
        self.lock = threading.Lock()
        self.items: Dict[str, Item] = {}
        self.hints: List[dict] = []
        self.status = "idle"            # idle | running | done | error
        self.phase = ""
        self.error = ""
        self.started = 0.0
        self.finished = 0.0
        self.files_seen = 0
        self.dirs_seen = 0
        self.current = ""
        self.stop = threading.Event()
        self._thread: Optional[threading.Thread] = None
        self._futures: List[Tuple[str, Future]] = []
        self._dup_candidates: Dict[int, List[Tuple[str, float]]] = {}
        self._pool: Optional[ThreadPoolExecutor] = None
        self.keep_paths: Set[str] = self._load_keep()

    # ------------------------------------------------------------------ public
    def start(self) -> bool:
        with self.lock:
            if self.status == "running":
                return False
            self.status = "running"
        self.stop.clear()
        self._thread = threading.Thread(target=self._run_safely, name="ark-cleanup-scan", daemon=True)
        self._thread.start()
        return True

    def join(self, timeout: Optional[float] = None) -> None:
        if self._thread:
            self._thread.join(timeout)

    def cancel(self) -> None:
        self.stop.set()

    def disk(self) -> dict:
        target = str(self.cfg.home)
        try:
            du = shutil.disk_usage(target)
            return {"path": target, "total": du.total, "used": du.used, "free": du.free}
        except OSError:
            return {"path": target, "total": 0, "used": 0, "free": 0}

    def sorted_items(self) -> List[Item]:
        with self.lock:
            items = list(self.items.values())
        items.sort(key=lambda i: (i.tier, -i.size, i.path))
        return items

    def snapshot(self) -> dict:
        items = self.sorted_items()
        by_tier = {t: {"size": 0, "count": 0} for t in (1, 2, 3)}
        total = {"size": 0, "count": 0}
        for it in items:
            if it.status or it.keep:
                continue
            by_tier[it.tier]["size"] += it.size
            by_tier[it.tier]["count"] += 1
            total["size"] += it.size
            total["count"] += 1
        now = time.time()
        return {
            "platform": self.cfg.os_key,
            "home": str(self.cfg.home),
            "roots": [str(r) for r in self.cfg.roots],
            "disk": self.disk(),
            "scan": {
                "status": self.status, "phase": self.phase, "error": self.error,
                "started": self.started, "finished": self.finished,
                "elapsed": round(((self.finished or now) - self.started), 1) if self.started else 0,
                "files": self.files_seen, "dirs": self.dirs_seen, "current": self.current,
            },
            "totals": {"by_tier": by_tier, "all": total},
            "items": [i.to_dict() for i in items],
            "hints": self.hints,
            "categories": R.CATEGORIES,
            "tier_labels": R.TIER_LABELS,
            "config": {"large_mb": self.cfg.large_mb, "stale_days": self.cfg.stale_days, "dup_min_mb": self.cfg.dup_min_mb,
                       "screenshot_days": self.cfg.screenshot_days, "archive_days": self.cfg.archive_days},
        }

    def get(self, item_id_: str) -> Optional[Item]:
        with self.lock:
            return self.items.get(item_id_)

    def set_keep(self, item_id_: str, keep: bool) -> Optional[Item]:
        it = self.get(item_id_)
        if not it:
            return None
        it.keep = keep
        if keep:
            self.keep_paths.add(it.path)
        else:
            self.keep_paths.discard(it.path)
        self._save_keep()
        return it

    # ------------------------------------------------------------------ keep list
    def _load_keep(self) -> Set[str]:
        try:
            with open(self.cfg.keep_file, "r", encoding="utf-8") as f:
                data = json.load(f)
            return set(data.get("paths", []))
        except (OSError, ValueError):
            return set()

    def _save_keep(self) -> None:
        try:
            self.cfg.keep_file.parent.mkdir(parents=True, exist_ok=True)
            with open(self.cfg.keep_file, "w", encoding="utf-8") as f:
                json.dump({"paths": sorted(self.keep_paths)}, f, indent=2)
        except OSError:
            pass

    # ------------------------------------------------------------------ run
    def _run_safely(self) -> None:
        try:
            self._run()
            self.status = "done"
        except Exception as exc:  # noqa: BLE001 - surfaced to the UI
            self.status = "error"
            self.error = "%s: %s" % (type(exc).__name__, exc)
        finally:
            self.finished = time.time()
            self.phase = ""
            self.current = ""

    def _run(self) -> None:
        self.started = time.time()
        self.finished = 0.0
        self.files_seen = 0
        self.dirs_seen = 0
        self.error = ""
        with self.lock:
            self.items = {}
        self._futures = []
        self._dup_candidates = {}
        self._pool = ThreadPoolExecutor(max_workers=self.cfg.workers, thread_name_prefix="ark-cleanup-measure")
        try:
            if not self.cfg.skip_rules:
                self.phase = "Known locations"
                self._apply_rules()
            if not self.cfg.skip_cache_walk:
                self.phase = "App data caches"
                for root in R.CACHE_WALK_ROOTS.get(self.cfg.os_key, []):
                    p = expand(root, self.cfg.home)
                    if os.path.isdir(p):
                        self._cache_walk(p)
            self.phase = "Home folder"
            for root in self.cfg.roots:
                if root.is_dir():
                    self._home_walk(str(root))
            if not self.cfg.skip_editors:
                self.phase = "Editors"
                self._editor_extensions()
                self._workspace_storage()
            self.phase = "Measuring"
            self._collect_measurements()
            self.phase = "Duplicates"
            self._duplicates()
            self.phase = "Ranking"
            self._finalize()
            self.hints = self._hints()
        finally:
            self._pool.shutdown(wait=True)
            self._pool = None

    # ------------------------------------------------------------------ helpers
    def _progress(self, n: int) -> None:
        self.files_seen += n

    def _add(self, path: str, category: str, reason: str = "", fix: str = "", kind: str = "dir",
             size: Optional[int] = None, st: Optional[os.stat_result] = None, group: str = "", source: str = "",
             tier: Optional[int] = None) -> Optional[Item]:
        path = os.path.normpath(path)
        iid = item_id(path)
        cat = R.CATEGORIES[category]
        with self.lock:
            if iid in self.items:
                return None
            it = Item(id=iid, path=path, kind=kind, category=category, tier=tier or cat["tier"],
                      reason=reason or cat["why"], fix=fix or cat["fix"], group=group, source=source)
            self.items[iid] = it
        if st is not None:
            it.mtime = st.st_mtime
            it.used = max(st.st_mtime, getattr(st, "st_atime", 0.0))
        if kind == "file":
            it.size = size if size is not None else 0
            it.files = 1
        elif self._pool is not None:
            fut = self._pool.submit(measure, path, self.stop, self._progress)
            fut.add_done_callback(lambda f, iid=iid: self._apply_measure(iid, f))
            self._futures.append((iid, fut))
        return it

    def _apply_measure(self, iid: str, fut: Future) -> None:
        """Fill in a folder's size as soon as it is measured so the screen fills progressively."""
        try:
            size, files, newest = fut.result()
        except Exception:  # noqa: BLE001
            return
        it = self.get(iid)
        if it is None:
            return
        it.size, it.files = size, files
        if not it.mtime:
            try:
                st = os.lstat(it.path)
                it.mtime = st.st_mtime
                it.used = max(st.st_mtime, getattr(st, "st_atime", 0.0))
            except OSError:
                it.mtime = newest
                it.used = newest

    def _collect_measurements(self) -> None:
        """Wait for every pending measurement; sizes were applied by _apply_measure as they finished."""
        for _iid, fut in self._futures:
            try:
                fut.result()
            except Exception:  # noqa: BLE001
                pass
        self._futures = []

    # ------------------------------------------------------------------ phase 1
    def _apply_rules(self) -> None:
        for rule in R.RULES:
            if self.cfg.os_key not in rule.os:
                continue
            pattern = expand(rule.pattern, self.cfg.home)
            if pattern.startswith("$") or pattern.startswith("%"):
                continue   # variable not set on this machine
            for path in sorted(glob.glob(pattern)):
                if os.path.islink(path):
                    path = os.path.realpath(path)
                if not os.path.exists(path):
                    continue
                self.current = path
                if rule.category == "trash":
                    self._add(path, "trash", rule.note, kind="trash", source="rule")
                    continue
                if rule.children:
                    overrides = dict((k.lower(), v) for k, v in rule.overrides)
                    try:
                        entries = sorted(os.scandir(path), key=lambda e: e.name)
                    except OSError:
                        continue
                    for e in entries:
                        try:
                            if e.is_symlink():
                                continue
                            is_dir = e.is_dir(follow_symlinks=False)
                            st = e.stat(follow_symlinks=False)
                        except OSError:
                            continue
                        if e.name == ".DS_Store":
                            continue
                        cat = overrides.get(e.name.lower(), rule.category)
                        note = rule.note or ("'%s' inside %s" % (e.name, os.path.basename(path)))
                        if is_dir:
                            self._add(e.path, cat, note, rule.fix, st=st, source="rule")
                        else:
                            if is_placeholder(st):
                                continue
                            self._add(e.path, cat, note, rule.fix, kind="file", size=alloc_size(st), st=st, source="rule")
                else:
                    try:
                        st = os.lstat(path)
                    except OSError:
                        continue
                    if os.path.isdir(path):
                        self._add(path, rule.category, rule.note, rule.fix, st=st, source="rule")
                    else:
                        if is_placeholder(st):
                            continue
                        self._add(path, rule.category, rule.note, rule.fix, kind="file", size=alloc_size(st), st=st, source="rule")

    # ------------------------------------------------------------------ phase 2
    def _cache_walk(self, root: str) -> None:
        stack = [(root, 0)]
        large = self.cfg.large_mb * MB
        big_log = self.cfg.big_log_mb * MB
        while stack and not self.stop.is_set():
            d, depth = stack.pop()
            self.current = d
            try:
                entries = sorted(os.scandir(d), key=lambda e: e.name)
            except OSError:
                continue
            self.dirs_seen += 1
            for e in entries:
                name = e.name
                try:
                    if e.is_symlink():
                        continue
                    is_dir = e.is_dir(follow_symlinks=False)
                except OSError:
                    continue
                if is_dir:
                    if name in R.CACHE_WALK_SKIP:
                        continue
                    cat = R.cache_dir_category(name)
                    if cat:
                        if cat == "app-cache" and R.is_browser_path(e.path):
                            cat = "browser-cache"
                        owner = os.path.relpath(os.path.dirname(e.path), root).split(os.sep)[0]
                        self._add(e.path, cat, "'%s' folder of %s" % (name, owner), source="cache-walk")
                        continue
                    if depth < R.CACHE_WALK_MAX_DEPTH:
                        stack.append((e.path, depth + 1))
                else:
                    try:
                        st = e.stat(follow_symlinks=False)
                    except OSError:
                        continue
                    if is_placeholder(st):
                        continue
                    self.files_seen += 1
                    size = alloc_size(st)
                    low = name.lower()
                    if size >= big_log and (low.endswith(".log") or ".log." in low):
                        self._add(e.path, "logs", "Large log file (%s)" % human(size), kind="file", size=size, st=st, source="cache-walk")
                    elif size >= large:
                        owner = os.path.relpath(e.path, root).split(os.sep)[0]
                        self._add(e.path, "large-file", "Large file inside the data of %s" % owner, "Check the app before deleting",
                                  kind="file", size=size, st=st, source="cache-walk")

    # ------------------------------------------------------------------ phase 3
    def _home_walk(self, root: str) -> None:
        cfg = self.cfg
        home = str(cfg.home)
        skip_top = R.SKIP_HOME_TOP.get(cfg.os_key, set())
        downloads = os.path.join(home, "Downloads")
        desktop = os.path.join(home, "Desktop")
        pictures = os.path.join(home, "Pictures")
        stack = [(root, 0)]
        while stack and not self.stop.is_set():
            d, depth = stack.pop()
            self.current = d
            try:
                entries = sorted(os.scandir(d), key=lambda e: e.name)
            except OSError:
                continue
            self.dirs_seen += 1
            names = {e.name for e in entries}
            if R.VENV_MARKER in names and d != root:
                self._add(d, "dev-artifact", "Python virtual environment", "python -m venv + pip install -r requirements.txt (or uv sync)", source="walk")
                continue
            kinds = R.project_kinds(names)
            in_downloads = d == downloads or d.startswith(downloads + os.sep)
            in_screens = d in (desktop, pictures) or d.startswith(desktop + os.sep) or d.startswith(pictures + os.sep)
            at_home_top = (d == home)
            for e in entries:
                name = e.name
                try:
                    if e.is_symlink():
                        continue
                    is_dir = e.is_dir(follow_symlinks=False)
                except OSError:
                    continue
                if is_dir:
                    if at_home_top and (name in skip_top or name.startswith(".")):
                        continue
                    if name in R.SKIP_DIRS:
                        continue
                    if name.endswith(R.UNIT_BUNDLE_SUFFIXES):
                        if name.endswith(R.VM_BUNDLE_SUFFIXES):
                            self._add(e.path, "vm-image", "Virtual machine bundle", source="walk")
                        continue
                    art = R.artifact_for(name, kinds)
                    if art:
                        self._add(e.path, "dev-artifact", art[0], art[1], source="walk")
                        continue
                    if name == ".yarn":
                        cache = os.path.join(e.path, "cache")
                        if os.path.isdir(cache):
                            self._add(cache, "dev-artifact", "Project Yarn cache", "yarn install", source="walk")
                        continue
                    try:
                        st = e.stat(follow_symlinks=False)
                    except OSError:
                        continue
                    if is_placeholder(st) or is_reparse(st):
                        continue
                    stack.append((e.path, depth + 1))
                else:
                    try:
                        st = e.stat(follow_symlinks=False)
                    except OSError:
                        continue
                    if is_placeholder(st):
                        continue
                    self.files_seen += 1
                    size = alloc_size(st)
                    if size <= 0:
                        continue
                    self._classify_file(e.path, name, st, size, in_downloads, in_screens, names)

    def _classify_file(self, path: str, name: str, st: os.stat_result, size: int,
                       in_downloads: bool, in_screens: bool, siblings: Set[str]) -> None:
        cfg = self.cfg
        ext = os.path.splitext(name)[1].lower()
        if name.lower().endswith((".tar.gz", ".tar.bz2", ".tar.xz", ".tar.zst")):
            ext = ".tgz"
        large = cfg.large_mb * MB
        mtime_age = days_since(st.st_mtime)
        use_age = days_since(max(st.st_mtime, getattr(st, "st_atime", 0.0)))
        added = None
        if ext in R.VM_IMAGE_EXTS and size >= 100 * MB:
            added = self._add(path, "vm-image", "Disk image (%s)" % human(size), kind="file", size=size, st=st, source="walk")
        elif ext in R.MODEL_EXTS and size >= large:
            added = self._add(path, "ml-models", "Model weights (%s)" % human(size), kind="file", size=size, st=st, source="walk")
        elif in_downloads and ext in R.INSTALLER_EXTS and mtime_age >= cfg.installer_days:
            added = self._add(path, "installer", "Installer downloaded %d days ago" % mtime_age, kind="file", size=size, st=st, source="walk")
        elif in_downloads and ext in R.ARCHIVE_EXTS and mtime_age >= cfg.archive_days:
            added = self._add(path, "archive", "Archive downloaded %d days ago" % mtime_age, kind="file", size=size, st=st, source="walk")
        if added is None:
            dup_of = self._named_duplicate(path, name, size, siblings)
            if dup_of:
                added = self._add(path, "duplicate", "Re-download or copy of '%s' in the same folder (same size)" % dup_of,
                                  kind="file", size=size, st=st, group="name:" + item_id(os.path.join(os.path.dirname(path), dup_of)), source="walk")
        if added is None and in_screens and R.is_screenshot_name(name) and mtime_age >= cfg.screenshot_days:
            added = self._add(path, "screenshots", "Screen capture from %d days ago" % mtime_age, kind="file", size=size, st=st, source="walk")
        if added is None and in_downloads and use_age >= cfg.stale_days and size >= cfg.stale_min_mb * MB:
            added = self._add(path, "stale-download", "In Downloads, untouched for %d days (%s)" % (use_age, human(size)), kind="file", size=size, st=st, source="walk")
        if added is None and size >= large:
            cat = "large-media" if ext in R.MEDIA_EXTS else "large-file"
            added = self._add(path, cat, "%s, last used %d days ago" % (human(size), use_age), kind="file", size=size, st=st, source="walk")
        if size >= cfg.dup_min_mb * MB:
            self._dup_candidates.setdefault(size, []).append((path, st.st_mtime))

    @staticmethod
    def _named_duplicate(path: str, name: str, size: int, siblings: Set[str]) -> Optional[str]:
        m = R.DUP_NAME_RE.match(name)
        if not m:
            return None
        original = m.group("base") + (m.group("ext") or "")
        if original == name or original not in siblings:
            return None
        try:
            ost = os.lstat(os.path.join(os.path.dirname(path), original))
        except OSError:
            return None
        if alloc_size(ost) != size and ost.st_size != os.lstat(path).st_size:
            return None
        return original

    # ------------------------------------------------------------------ phase 4
    def _editor_extensions(self) -> None:
        for pattern in R.EXTENSION_DIRS:
            root = expand(pattern, self.cfg.home)
            if not os.path.isdir(root):
                continue
            obsolete: Set[str] = set()
            try:
                with open(os.path.join(root, ".obsolete"), "r", encoding="utf-8") as f:
                    obsolete = {k for k, v in json.load(f).items() if v}
            except (OSError, ValueError):
                pass
            groups: Dict[str, List[Tuple[tuple, str, str]]] = {}
            try:
                entries = sorted(os.scandir(root), key=lambda e: e.name)
            except OSError:
                continue
            for e in entries:
                try:
                    if not e.is_dir(follow_symlinks=False):
                        continue
                except OSError:
                    continue
                parsed = R.parse_extension_dir(e.name)
                if not parsed:
                    continue
                ext_id, ver, rest = parsed
                groups.setdefault(ext_id.lower(), []).append((ver, rest, e.path))
            editor = os.path.basename(os.path.dirname(root)).lstrip(".")
            for ext_id, versions in sorted(groups.items()):
                versions.sort(key=lambda v: (v[0], v[1], v[2]))
                newest = versions[-1]
                for ver, rest, path in versions:
                    name = os.path.basename(path)
                    if name in obsolete:
                        self._add(path, "old-ext-version", "Marked obsolete by %s" % editor, source="editors")
                    elif path != newest[2]:
                        self._add(path, "old-ext-version", "Superseded by %s %s" % (ext_id, ".".join(map(str, newest[0]))), source="editors")

    def _workspace_storage(self) -> None:
        for app in R.VSCODE_FAMILY:
            for pattern in R.WORKSPACE_STORAGE.get(self.cfg.os_key, []):
                root = expand(pattern.format(app=app), self.cfg.home)
                if not os.path.isdir(root):
                    continue
                try:
                    entries = sorted(os.scandir(root), key=lambda e: e.name)
                except OSError:
                    continue
                for e in entries:
                    try:
                        if not e.is_dir(follow_symlinks=False):
                            continue
                        with open(os.path.join(e.path, "workspace.json"), "r", encoding="utf-8") as f:
                            meta = json.load(f)
                    except (OSError, ValueError):
                        continue
                    uri = meta.get("folder") or meta.get("workspace") or ""
                    target = _file_uri_to_path(uri)
                    if target and not os.path.exists(target):
                        self._add(e.path, "orphaned-data", "%s workspace storage for missing folder %s" % (app, target), source="editors")

    # ------------------------------------------------------------------ phase 5
    def _duplicates(self) -> None:
        groups = [(size, paths) for size, paths in self._dup_candidates.items() if len(paths) > 1]
        groups.sort(key=lambda g: -g[0])
        max_full = self.cfg.full_hash_max_gb * GB
        for size, paths in groups:
            if self.stop.is_set():
                break
            by_quick: Dict[str, List[Tuple[str, float]]] = {}
            for path, mtime in sorted(paths):
                self.current = path
                try:
                    by_quick.setdefault(quick_hash(path, size), []).append((path, mtime))
                except OSError:
                    continue
            for qh, members in sorted(by_quick.items()):
                if len(members) < 2:
                    continue
                confirmed: Dict[str, List[Tuple[str, float]]] = {}
                sampled = size > max_full
                if sampled:
                    confirmed[qh] = members
                else:
                    for path, mtime in members:
                        try:
                            confirmed.setdefault(full_hash(path), []).append((path, mtime))
                        except OSError:
                            continue
                for fh, same in sorted(confirmed.items()):
                    if len(same) < 2:
                        continue
                    same.sort(key=lambda m: (m[1], len(m[0]), m[0]))
                    keep_path = same[0][0]
                    group = "hash:" + fh[:12]
                    for path, mtime in same[1:]:
                        note = "Identical to %s%s" % (keep_path, " (sampled: first/last 64 KB match)" if sampled else "")
                        existing = self.get(item_id(os.path.normpath(path)))
                        if existing:
                            existing.category = "duplicate"
                            existing.tier = R.category_tier("duplicate")
                            existing.reason = note
                            existing.fix = R.CATEGORIES["duplicate"]["fix"]
                            existing.group = group
                        else:
                            try:
                                st = os.lstat(path)
                            except OSError:
                                continue
                            self._add(path, "duplicate", note, kind="file", size=alloc_size(st), st=st, group=group, source="duplicates")
        self._dup_candidates = {}

    # ------------------------------------------------------------------ phase 6
    def _finalize(self) -> None:
        with self.lock:
            items = sorted(self.items.values(), key=lambda i: i.path)
            kept: List[Item] = []
            last_dir = None
            for it in items:
                if it.size <= 0:
                    continue
                if last_dir is not None and it.path.startswith(last_dir):
                    continue        # nested inside an item we already list
                kept.append(it)
                if it.kind != "file":
                    last_dir = it.path + os.sep
            now = time.time()
            for it in kept:
                it.keep = it.path in self.keep_paths
                it.score = score(it, now)
            self.items = {i.id: i for i in kept}

    def _hints(self) -> List[dict]:
        out = []
        for h in R.HINTS:
            if self.cfg.os_key not in h.os:
                continue
            if h.needs and not all(shutil.which(n) for n in h.needs):
                continue
            if h.exists and not any(os.path.exists(expand(p, self.cfg.home)) for p in h.exists):
                continue
            out.append({"id": h.id, "title": h.title, "cmd": " ".join(h.cmd), "note": h.note, "runnable": bool(h.cmd) and h.runnable})
        return out


TIER_WEIGHT = {1: 1.0, 2: 0.7, 3: 0.4}


def score(it: Item, now: float) -> float:
    """Deterministic priority: bigger, safer and staler ranks higher."""
    age = days_since(it.used or it.mtime or now, now)
    age_w = 1.0 if it.tier == 1 else min(1.0, 0.5 + age / 365.0)
    return round(math.log2(it.size + 1) * TIER_WEIGHT[it.tier] * age_w, 4)


def _file_uri_to_path(uri: str) -> Optional[str]:
    if not uri or not uri.startswith("file:"):
        return None
    parsed = urlparse(uri)
    path = url2pathname(unquote(parsed.path))
    if os.name == "nt" and path.startswith("\\") and len(path) > 2 and path[2] == ":":
        path = path[1:]
    return path
