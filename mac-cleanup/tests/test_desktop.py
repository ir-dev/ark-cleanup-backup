"""Desktop launcher (what ARK Cleanup.app runs): lifecycle rules, the single-instance record, app-mode
API, the server stopping on Quit, and the packaged entry points."""
from __future__ import annotations

import json
import os
import re
import subprocess
import sys
import tempfile
import threading
import unittest
from pathlib import Path
from urllib.request import Request, urlopen

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

try:
    import flask  # noqa: F401
    HAVE_FLASK = True
except ImportError:
    HAVE_FLASK = False

from ark_cleanup import __version__, desktop  # noqa: E402
from ark_cleanup.scanner import Config, Scanner  # noqa: E402
from ark_cleanup.server import free_port  # noqa: E402


class FakeClock:
    def __init__(self):
        self.t = 1000.0

    def __call__(self):
        return self.t

    def tick(self, seconds):
        self.t += seconds


def quiet_scanner(home: Path) -> Scanner:
    (home / "Downloads").mkdir(parents=True, exist_ok=True)
    cfg = Config(home=home, roots=[home], workers=2, keep_file=home / ".ark-cleanup" / "keep.json",
                 skip_rules=True, skip_cache_walk=True, skip_editors=True)
    return Scanner(cfg)


class LifecycleRules(unittest.TestCase):
    def setUp(self):
        self.clock = FakeClock()
        self.life = desktop.Lifecycle(idle=180, bye_grace=20, clock=self.clock)

    def test_idle_exit_only_after_silence(self):
        self.assertIsNone(self.life.reason_to_exit())
        self.clock.tick(179)
        self.assertIsNone(self.life.reason_to_exit())
        self.clock.tick(1)
        self.assertEqual(self.life.reason_to_exit(), "no screen for 180 s")

    def test_any_request_resets_the_idle_clock(self):
        self.clock.tick(170)
        self.life.begin()
        self.life.end()
        self.clock.tick(170)
        self.assertIsNone(self.life.reason_to_exit())
        self.clock.tick(10)
        self.assertTrue(self.life.reason_to_exit())

    def test_a_running_move_holds_off_idle_and_goodbye_but_not_quit(self):
        moving = {"on": True}
        self.life.hold = lambda: moving["on"]
        self.life.bye()
        self.clock.tick(1000)
        self.assertIsNone(self.life.reason_to_exit())
        moving["on"] = False
        self.assertTrue(self.life.reason_to_exit())
        moving["on"] = True
        self.life.quit()
        self.assertEqual(self.life.reason_to_exit(), "quit from the screen")

    def test_a_request_in_flight_blocks_every_exit(self):
        self.life.begin()
        self.life.quit()
        self.clock.tick(1000)
        self.assertIsNone(self.life.reason_to_exit())
        self.life.end()
        self.assertEqual(self.life.reason_to_exit(), "quit from the screen")

    def test_goodbye_then_silence_exits_sooner_than_idle(self):
        self.life.begin()
        self.life.bye()
        self.life.end()
        self.clock.tick(19)
        self.assertIsNone(self.life.reason_to_exit())
        self.clock.tick(1)
        self.assertEqual(self.life.reason_to_exit(), "the screen was closed")

    def test_goodbye_is_cancelled_when_a_page_comes_back(self):
        self.life.begin()
        self.life.bye()
        self.life.end()
        self.clock.tick(10)
        self.life.begin()   # reload: the new page asks for /
        self.life.end()
        self.clock.tick(15)
        self.assertIsNone(self.life.reason_to_exit())


class InstanceRecord(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.home = Path(self.tmp.name)

    def tearDown(self):
        self.tmp.cleanup()

    def test_write_read_remove(self):
        path = desktop.write_instance(self.home, 4321, "tok", "http://127.0.0.1:4321/?t=tok")
        self.assertEqual(path, self.home / ".ark-cleanup" / "instance.json")
        data = desktop.read_instance(self.home)
        self.assertEqual((data["pid"], data["port"], data["token"], data["version"]), (os.getpid(), 4321, "tok", __version__))
        if os.name != "nt":
            self.assertEqual(path.stat().st_mode & 0o777, 0o600)
        desktop.remove_instance(self.home, pid=os.getpid() + 1)   # someone else's record is left alone
        self.assertTrue(path.exists())
        desktop.remove_instance(self.home, pid=os.getpid())
        self.assertFalse(path.exists())
        self.assertIsNone(desktop.read_instance(self.home))

    def test_find_running_drops_a_dead_process(self):
        proc = subprocess.Popen([sys.executable, "-c", "pass"])
        proc.wait()
        dead = proc.pid
        desktop.state_dir(self.home).mkdir()
        desktop.instance_file(self.home).write_text(json.dumps({"pid": dead, "port": 1, "token": "x", "url": "http://127.0.0.1:1/"}))
        self.assertIsNone(desktop.find_running(self.home))
        self.assertFalse(desktop.instance_file(self.home).exists())

    def test_find_running_drops_a_live_pid_that_does_not_answer(self):
        desktop.write_instance(self.home, free_port(), "x", "http://127.0.0.1:1/")
        self.assertIsNone(desktop.find_running(self.home, timeout=0.5))
        self.assertFalse(desktop.instance_file(self.home).exists())

    def test_garbage_record_is_ignored(self):
        desktop.state_dir(self.home).mkdir()
        desktop.instance_file(self.home).write_text("not json")
        self.assertIsNone(desktop.read_instance(self.home))
        self.assertIsNone(desktop.find_running(self.home))

    @unittest.skipUnless(HAVE_FLASK, "Flask not installed")
    def test_find_running_returns_the_live_url(self):
        from werkzeug.serving import make_server
        from ark_cleanup.web import create_app
        app = create_app(quiet_scanner(self.home), token="tok", lifecycle=desktop.Lifecycle())
        server = make_server("127.0.0.1", 0, app)
        port = server.server_address[1]
        th = threading.Thread(target=server.serve_forever, daemon=True)
        th.start()
        try:
            url = "http://127.0.0.1:%d/?t=tok" % port
            desktop.write_instance(self.home, port, "tok", url)
            self.assertEqual(desktop.find_running(self.home), url)
            self.assertTrue(desktop.instance_file(self.home).exists())
        finally:
            server.shutdown()
            server.server_close()


class FrozenLauncher(unittest.TestCase):
    """Inside the .app the launcher hands the server to a detached process and exits."""

    class FakeProc:
        pid = 4242

        def poll(self):
            return None

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.home = Path(self.tmp.name)
        self.saved = (desktop.FROZEN, desktop.subprocess.Popen, desktop.alert)
        self.spawned, self.alerts = [], []
        desktop.FROZEN = True
        desktop.alert = lambda title, message: self.alerts.append((title, message))

    def tearDown(self):
        desktop.FROZEN, desktop.subprocess.Popen, desktop.alert = self.saved
        self.tmp.cleanup()

    def fake_popen(self, writes_instance):
        def popen(cmd, **kw):
            self.spawned.append((cmd, kw))
            if writes_instance:
                desktop.state_dir(self.home).mkdir(exist_ok=True)
                desktop.instance_file(self.home).write_text(json.dumps({"pid": 4242, "port": 1, "token": "x", "url": "http://127.0.0.1:1/"}))
            return self.FakeProc()
        return popen

    def test_hands_off_and_waits_for_the_server(self):
        desktop.subprocess.Popen = self.fake_popen(writes_instance=True)
        self.assertEqual(desktop.main(["--no-browser", "--large-mb", "7"], home=self.home), 0)
        cmd, kw = self.spawned[0]
        self.assertEqual(cmd, [sys.executable, "--serve", "--no-browser", "--large-mb", "7"])
        self.assertTrue(kw["start_new_session"])
        self.assertEqual(self.alerts, [])

    def test_reports_a_server_that_never_comes_up(self):
        desktop.subprocess.Popen = self.fake_popen(writes_instance=False)
        desktop.START_WAIT, saved = 0.3, desktop.START_WAIT
        try:
            self.assertEqual(desktop.start_server_process(["--no-browser"], self.home, wait=0.3), 1)
        finally:
            desktop.START_WAIT = saved
        self.assertEqual(self.alerts[0][0], "ARK Cleanup could not start")

    @unittest.skipUnless(HAVE_FLASK, "Flask not installed")
    def test_in_a_terminal_it_serves_in_process(self):
        import ark_cleanup.web
        desktop.FROZEN = False
        desktop.subprocess.Popen = self.fake_popen(writes_instance=False)
        calls, saved = [], ark_cleanup.web.serve

        def fake_serve(scanner, port, open_browser, lifecycle, on_ready):
            calls.append((port, open_browser, lifecycle))
            on_ready("http://127.0.0.1:5/?t=tok", 5, "tok")
            self.assertEqual(desktop.read_instance(self.home)["port"], 5)   # recorded while serving

        ark_cleanup.web.serve = fake_serve
        try:
            self.assertEqual(desktop.main(["--no-browser", "--port", "5"], home=self.home), 0)
        finally:
            ark_cleanup.web.serve = saved
        self.assertEqual(self.spawned, [])
        self.assertEqual(calls[0][:2], (5, False))
        self.assertIsInstance(calls[0][2], desktop.Lifecycle)
        self.assertIsNone(desktop.read_instance(self.home))                  # and removed on exit


class LogPaths(unittest.TestCase):
    def test_per_platform(self):
        home = Path("/Users/me")
        self.assertEqual(desktop.log_path(home, "mac"), home / "Library" / "Logs" / "ARK Cleanup" / "ark-cleanup.log")
        saved = {k: os.environ.pop(k, None) for k in ("XDG_STATE_HOME", "LOCALAPPDATA")}
        try:
            self.assertEqual(desktop.log_path(home, "linux"), home / ".local" / "state" / "ark-cleanup" / "ark-cleanup.log")
            self.assertEqual(desktop.log_path(home, "win"), home / "AppData" / "Local" / "ARK Cleanup" / "Logs" / "ark-cleanup.log")
            os.environ["XDG_STATE_HOME"] = "/var/state"
            self.assertEqual(desktop.log_path(home, "linux"), Path("/var/state") / "ark-cleanup" / "ark-cleanup.log")
        finally:
            for k, v in saved.items():
                if v is None:
                    os.environ.pop(k, None)
                else:
                    os.environ[k] = v

    def test_setup_logging_writes_to_the_file_and_rotates(self):
        import logging
        tmp = tempfile.TemporaryDirectory()
        home = Path(tmp.name)
        path = desktop.log_path(home, "mac")
        path.parent.mkdir(parents=True)
        path.write_bytes(b"x" * (desktop.LOG_MAX_BYTES + 1))
        out, err = sys.stdout, sys.stderr
        try:
            got = desktop.setup_logging(home, "mac", always=True)
            print("hello from the launcher")
            logging.getLogger("ark_cleanup.desktop").info("and from logging")
            self.assertEqual(got, path)
            self.assertTrue(path.with_suffix(".log.1").exists())
            text = path.read_text(encoding="utf-8")
        finally:
            stream = sys.stdout
            sys.stdout, sys.stderr = out, err
            logging.basicConfig(force=True)
            stream.close()
            tmp.cleanup()
        self.assertIn("hello from the launcher", text)
        self.assertIn("and from logging", text)


@unittest.skipUnless(HAVE_FLASK, "Flask not installed")
class AppMode(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.home = Path(self.tmp.name)
        self.scanner = quiet_scanner(self.home)
        self.h = {"X-Ark-Cleanup-Token": "t"}

    def tearDown(self):
        self.tmp.cleanup()

    def client(self, lifecycle):
        from ark_cleanup.web import create_app
        app = create_app(self.scanner, token="t", lifecycle=lifecycle)
        app.testing = True
        return app.test_client()

    def test_terminal_mode_has_no_quit(self):
        c = self.client(None)
        page = c.get("/").data
        self.assertNotIn(b'id="quit"', page)
        self.assertIn(b'app_mode: false', page)
        self.assertEqual(c.post("/api/quit", json={}, headers=self.h).status_code, 404)
        self.assertEqual(c.get("/api/ping").status_code, 401)
        r = c.get("/api/ping", headers=self.h)
        self.assertEqual(r.status_code, 200)
        self.assertEqual((r.get_json()["ok"], r.get_json()["app_mode"], r.get_json()["version"]), (True, False, __version__))
        self.assertEqual(c.post("/api/bye?t=t").status_code, 204)

    def test_app_mode_feeds_the_lifecycle(self):
        clock = FakeClock()
        life = desktop.Lifecycle(clock=clock)
        c = self.client(life)
        page = c.get("/").data
        self.assertIn(b'id="quit"', page)
        self.assertIn(b'app_mode: true', page)
        self.assertEqual(life.inflight, 0)
        clock.tick(1000)
        self.assertTrue(life.reason_to_exit())
        c.get("/api/ping", headers=self.h)
        self.assertIsNone(life.reason_to_exit())
        self.assertEqual(c.post("/api/bye?t=t").status_code, 204)   # sendBeacon: token in the query
        self.assertIsNotNone(life.bye_at)
        clock.tick(desktop.BYE_GRACE)
        self.assertEqual(life.reason_to_exit(), "the screen was closed")
        c.get("/api/state", headers=self.h)
        self.assertIsNone(life.bye_at)
        r = c.post("/api/quit", json={}, headers=self.h)
        self.assertEqual((r.status_code, r.get_json()), (200, {"ok": True}))
        self.assertEqual(life.reason_to_exit(), "quit from the screen")

    def test_a_rejected_request_still_balances_inflight(self):
        life = desktop.Lifecycle()
        c = self.client(life)
        self.assertEqual(c.get("/api/state").status_code, 401)
        self.assertEqual(c.get("/api/state", headers={"Host": "evil.example", **self.h}).status_code, 403)
        self.assertEqual(life.inflight, 0)

    def test_serve_stops_after_quit(self):
        from ark_cleanup.web import serve
        life = desktop.Lifecycle(idle=600)
        ready, got = threading.Event(), {}

        def on_ready(url, port, token):
            got.update(url=url, port=port, token=token)
            ready.set()

        th = threading.Thread(target=serve, kwargs=dict(scanner=self.scanner, port=0, open_browser=False, lifecycle=life, on_ready=on_ready), daemon=True)
        th.start()
        self.assertTrue(ready.wait(10), "server did not start")
        with urlopen("http://127.0.0.1:%d/api/ping?t=%s" % (got["port"], got["token"]), timeout=5) as r:
            self.assertEqual(r.status, 200)
        req = Request("http://127.0.0.1:%d/api/quit" % got["port"], data=b"{}", method="POST",
                      headers={"X-Ark-Cleanup-Token": got["token"], "Content-Type": "application/json"})
        with urlopen(req, timeout=5) as r:
            self.assertEqual(json.loads(r.read()), {"ok": True})
        th.join(15)
        self.assertFalse(th.is_alive(), "serve() did not return after /api/quit")


class EntryPoints(unittest.TestCase):
    def test_console_scripts_resolve_to_callables(self):
        text = (ROOT / "pyproject.toml").read_text(encoding="utf-8")
        block = text.split("[project.scripts]", 1)[1].split("\n[", 1)[0]
        scripts = re.findall(r'^([\w-]+) = "([\w.]+):(\w+)"', block, re.M)
        self.assertEqual([s[0] for s in scripts], ["ark-cleanup", "ark-cleanup-app", "ark-cleanup-desktop"])
        import importlib
        for _name, module, func in scripts:
            self.assertTrue(callable(getattr(importlib.import_module(module), func)))

    def test_version_flag_on_every_launcher(self):
        cmds = [[sys.executable, "classic.py", "--version"], [sys.executable, "app.py", "--version"],
                [sys.executable, "-m", "ark_cleanup", "--version"], [sys.executable, "-m", "ark_cleanup.desktop", "--version"],
                [sys.executable, "packaging/macos/launcher.py", "--version"]]
        for cmd in cmds:
            r = subprocess.run(cmd, cwd=str(ROOT), capture_output=True, text=True, env={**os.environ, "PYTHONPATH": str(ROOT)})
            self.assertEqual(r.returncode, 0, cmd)
            self.assertEqual((r.stdout + r.stderr).strip(), "ark-cleanup " + __version__, cmd)

    def test_package_data_lists_every_ui_folder(self):
        text = (ROOT / "pyproject.toml").read_text(encoding="utf-8")
        for pattern in ("static/*", "web/static/*", "web/templates/*"):
            self.assertIn('"%s"' % pattern, text)
        self.assertIn('version = { attr = "ark_cleanup.__init__.__version__" }', text)


if __name__ == "__main__":
    unittest.main()
