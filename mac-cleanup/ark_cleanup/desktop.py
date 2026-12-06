"""Desktop launcher: what ARK Cleanup.app (and the `ark-cleanup-desktop` command) runs.

A double-clicked app has no terminal, so this does what a terminal user does by hand:

* writes its output to a log file (``~/Library/Logs/ARK Cleanup/ark-cleanup.log`` on macOS),
* reuses a ARK Cleanup that is already running for this user instead of starting a second scan,
* opens the guided screen in the default browser, and
* quits by itself when the screen's **Quit** button is pressed, when the page says goodbye and
  does not come back, or when no browser tab has talked to it for a few minutes.

The Flask app feeds a :class:`Lifecycle`; :func:`ark_cleanup.web.serve` polls it and shuts the server
down when it says so. Everything else here is plumbing around that.

Inside the app bundle the launcher does not serve itself: it starts a detached copy of itself with
``--serve`` and exits. macOS only *launches* an app that is not running (a running one is sent a
"reopen" event, which a process without an event loop never sees), so the launcher has to be gone
for the next double-click to work; that next launch finds the server and opens its screen again.
"""
from __future__ import annotations

import argparse
import json
import logging
import os
import subprocess
import sys
import threading
import time
import webbrowser
from pathlib import Path
from typing import Callable, Optional
from urllib.request import urlopen

from . import __version__
from .cli import add_scan_args, add_server_args, build_scanner
from .util import IS_MAC, OS_KEY, data_dir

IDLE_SECONDS = 180       # no request from the screen for this long: the tab is gone, quit
BYE_GRACE = 20           # the page said goodbye (closed, navigated away) and did not come back
LOG_MAX_BYTES = 2_000_000
START_WAIT = 10.0        # how long the launcher gives the server process to come up
FROZEN = bool(getattr(sys, "frozen", False))   # running from a PyInstaller bundle
log = logging.getLogger("ark_cleanup.desktop")


# ----------------------------------------------------------------------- paths
def state_dir(home: Path) -> Path:
    """Where ARK Cleanup keeps its own small files (the keep list lives here too)."""
    return data_dir(home)


def instance_file(home: Path) -> Path:
    return state_dir(home) / "instance.json"


def log_path(home: Path, os_key: str = OS_KEY) -> Path:
    """The platform's place for an app's log: Console.app finds it on macOS."""
    home = Path(home)
    if os_key == "mac":
        return home / "Library" / "Logs" / "ARK Cleanup" / "ark-cleanup.log"
    if os_key == "win":
        base = os.environ.get("LOCALAPPDATA")
        return (Path(base) if base else home / "AppData" / "Local") / "ARK Cleanup" / "Logs" / "ark-cleanup.log"
    base = os.environ.get("XDG_STATE_HOME")
    return (Path(base) if base else home / ".local" / "state") / "ark-cleanup" / "ark-cleanup.log"


# ----------------------------------------------------------------------- lifecycle
class Lifecycle:
    """Decides when a windowless ARK Cleanup should stop.

    The web app calls :meth:`begin` / :meth:`end` around every request, :meth:`bye` when the page
    unloads and :meth:`quit` from the Quit button; :func:`ark_cleanup.web.serve` asks
    :meth:`reason_to_exit` once a second. Nothing exits while a request is still being answered,
    so a delete that is under way always finishes.
    """

    def __init__(self, idle: float = IDLE_SECONDS, bye_grace: float = BYE_GRACE,
                 clock: Callable[[], float] = time.monotonic):
        self.idle = idle
        self.bye_grace = bye_grace
        self.clock = clock
        self.lock = threading.Lock()
        self.last_seen = clock()
        self.inflight = 0
        self.bye_at: Optional[float] = None
        self.quit_requested = False
        self.hold: Optional[Callable[[], bool]] = None   # True while work must not be cut off (a move copying)

    def begin(self) -> None:
        with self.lock:
            self.inflight += 1
            self.last_seen = self.clock()
            self.bye_at = None

    def end(self) -> None:
        with self.lock:
            self.inflight = max(0, self.inflight - 1)
            self.last_seen = self.clock()

    def bye(self) -> None:
        with self.lock:
            self.bye_at = self.clock()

    def quit(self) -> None:
        with self.lock:
            self.quit_requested = True

    def reason_to_exit(self) -> Optional[str]:
        with self.lock:
            now = self.clock()
            if self.inflight > 0:
                return None
            if self.quit_requested:
                return "quit from the screen"
            if self.hold is not None and self.hold():
                return None
            if self.bye_at is not None and now - self.bye_at >= self.bye_grace:
                return "the screen was closed"
            if now - self.last_seen >= self.idle:
                return "no screen for %d s" % self.idle
            return None


# ----------------------------------------------------------------------- single instance
def write_instance(home: Path, port: int, token: str, url: str) -> Path:
    """Record this process so a second launch opens the same screen instead of a second scan."""
    folder = state_dir(home)
    folder.mkdir(parents=True, exist_ok=True)
    path = instance_file(home)
    tmp = path.with_suffix(".tmp")
    data = {"pid": os.getpid(), "port": port, "token": token, "url": url, "version": __version__, "started": time.time()}
    tmp.write_text(json.dumps(data), encoding="utf-8")
    try:
        os.chmod(tmp, 0o600)
    except OSError:
        pass
    os.replace(tmp, path)
    return path


def read_instance(home: Path) -> Optional[dict]:
    try:
        data = json.loads(instance_file(home).read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None
    return data if isinstance(data, dict) else None


def remove_instance(home: Path, pid: Optional[int] = None) -> None:
    """Delete the record; with pid, only when it is that process's record."""
    if pid is not None:
        data = read_instance(home)
        if data and data.get("pid") != pid:
            return
    try:
        instance_file(home).unlink()
    except OSError:
        pass


def pid_alive(pid: int) -> bool:
    if pid <= 0:
        return False
    if os.name == "nt":
        import ctypes
        handle = ctypes.windll.kernel32.OpenProcess(0x1000, False, pid)  # PROCESS_QUERY_LIMITED_INFORMATION
        if handle:
            ctypes.windll.kernel32.CloseHandle(handle)
            return True
        return False
    try:
        os.kill(pid, 0)
    except ProcessLookupError:
        return False
    except PermissionError:
        return True
    return True


def find_running(home: Path, timeout: float = 1.5) -> Optional[str]:
    """URL of a ARK Cleanup already serving for this user, or None. A stale record is removed."""
    data = read_instance(home)
    if not data:
        return None
    url, token, port, pid = data.get("url"), data.get("token"), data.get("port"), data.get("pid")
    if url and token and isinstance(port, int) and pid_alive(int(pid or 0)):
        try:
            with urlopen("http://127.0.0.1:%d/api/ping?t=%s" % (port, token), timeout=timeout) as resp:
                if resp.status == 200:
                    return str(url)
        except (OSError, ValueError):
            pass
    remove_instance(home)
    return None


# ----------------------------------------------------------------------- logging / browser
def setup_logging(home: Path, os_key: str = OS_KEY, always: bool = False) -> Optional[Path]:
    """Send print() output and the logging module to the app's log file.

    Done when there is no terminal to print to (the .app launched from Finder has none) or when
    ``always`` is set. Returns the log path, or None when output stays on the terminal.
    """
    out = sys.stdout
    has_tty = out is not None and hasattr(out, "isatty") and out.isatty()
    if has_tty and not always:
        logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(name)s: %(message)s")
        logging.getLogger("werkzeug").setLevel(logging.WARNING)
        return None
    path = log_path(home, os_key)
    try:
        path.parent.mkdir(parents=True, exist_ok=True)
        if path.exists() and path.stat().st_size > LOG_MAX_BYTES:
            os.replace(path, path.with_suffix(".log.1"))
        stream = open(path, "a", encoding="utf-8", buffering=1)
    except OSError:
        stream = open(os.devnull, "w", encoding="utf-8")
        path = None
    sys.stdout = sys.stderr = stream
    logging.basicConfig(stream=stream, level=logging.INFO, format="%(asctime)s %(levelname)s %(name)s: %(message)s", force=True)
    logging.getLogger("werkzeug").setLevel(logging.WARNING)
    return path


def open_url(url: str) -> None:
    """Open the screen in the default browser. `open` needs no AppleScript, so the app bundle uses it."""
    if IS_MAC:
        try:
            subprocess.Popen(["open", url], stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            return
        except OSError:
            pass
    webbrowser.open(url)


def alert(title: str, message: str) -> None:
    """Tell the user something went wrong when there is no terminal: a macOS alert, else the log."""
    log.error("%s: %s", title, message)
    if IS_MAC:
        script = 'display alert "%s" message "%s" as critical' % (title.replace('"', "'"), message.replace('"', "'"))
        try:
            subprocess.run(["osascript", "-e", script], timeout=60, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        except (OSError, subprocess.TimeoutExpired):
            pass


def start_server_process(argv, home: Path, wait: float = START_WAIT) -> int:
    """Run the server as a detached copy of this program and return once it is serving (0) or gave up (1)."""
    cmd = [sys.executable, "--serve"] + list(argv)
    try:
        proc = subprocess.Popen(cmd, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                                start_new_session=True, close_fds=True)
    except OSError as exc:
        alert("ARK Cleanup could not start", "Starting its server failed: %s" % exc)
        return 1
    log.info("server process %d started: %s", proc.pid, " ".join(cmd))
    deadline = time.monotonic() + wait
    while time.monotonic() < deadline:
        if proc.poll() is not None:
            break
        data = read_instance(home)
        if data and data.get("pid") == proc.pid:
            log.info("serving at %s", data.get("url"))
            return 0
        time.sleep(0.25)
    alert("ARK Cleanup could not start", "Its server did not come up within %.0f seconds (exit code %s). Details are in %s"
          % (wait, proc.poll(), log_path(home)))
    return 1


# ----------------------------------------------------------------------- main
def main(argv=None, home=None) -> int:
    argv = [a for a in (sys.argv[1:] if argv is None else argv) if not a.startswith("-psn_")]  # Finder's process serial number
    if "--backup" in argv:
        # What the LaunchAgent of Back up by itself runs: one quiet run, no screen, no server (backup.py).
        from .backup import main as backup_main
        return backup_main([a for a in argv if a != "--backup"], home)
    p = argparse.ArgumentParser(prog="ark-cleanup-desktop", description=__doc__.split("\n\n")[0])
    add_server_args(p)
    add_scan_args(p)
    p.add_argument("--idle-seconds", type=int, default=IDLE_SECONDS, help="quit when no browser tab has talked to ARK Cleanup for this long (default %d)" % IDLE_SECONDS)
    p.add_argument("--no-detach", action="store_true", help="serve from this process even inside the app bundle (the bundle normally hands the server to a background process so the app can be launched again)")
    p.add_argument("--serve", action="store_true", help=argparse.SUPPRESS)   # internal: this is that background process
    p.add_argument("--version", action="version", version="ark-cleanup " + __version__)
    args = p.parse_args(argv)

    home = Path(home) if home else Path.home()
    log_file = setup_logging(home)
    log.info("ARK Cleanup %s desktop launcher (%s), pid %d%s%s", __version__, OS_KEY, os.getpid(),
             ", server process" if args.serve else "", (", log %s" % log_file) if log_file else "")

    running = find_running(home)
    if running:
        log.info("ARK Cleanup is already running at %s; opening it", running)
        if not args.no_browser:
            open_url(running)
        return 0
    if FROZEN and not args.serve and not args.no_detach:
        return start_server_process(argv, home)

    try:
        from .web import serve
    except ImportError:
        log.error("Flask is not installed; the desktop launcher needs it (pip install flask)")
        return 1

    scanner = build_scanner(args)
    life = Lifecycle(idle=args.idle_seconds)

    def ready(url: str, port: int, token: str) -> None:
        write_instance(home, port, token, url)
        if not args.no_browser:
            threading.Timer(0.8, open_url, [url]).start()

    try:
        serve(scanner, port=args.port, open_browser=False, lifecycle=life, on_ready=ready)
    finally:
        remove_instance(home, os.getpid())
    log.info("ARK Cleanup stopped: %s", life.reason_to_exit() or "interrupted")
    return 0


if __name__ == "__main__":
    sys.exit(main())
