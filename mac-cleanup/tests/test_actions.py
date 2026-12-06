"""Delete / trash guards and the HTTP API, exercised against a temp folder."""
from __future__ import annotations

import json
import os
import sys
import tempfile
import threading
import time
import unittest
import urllib.request
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from ark_cleanup import actions  # noqa: E402
from ark_cleanup.scanner import Config, Scanner  # noqa: E402
from ark_cleanup.server import make_server  # noqa: E402

MB = 1024 * 1024


class Guards(unittest.TestCase):
    def test_protected_paths_refused(self):
        home = Path.home()
        for p in (str(home), str(home / "Documents"), os.path.abspath(os.sep)):
            with self.assertRaises(actions.ActionError):
                actions.assert_deletable(p, home)

    def test_trash_and_permanent(self):
        with tempfile.TemporaryDirectory() as tmp:
            tmp = Path(tmp)
            trash = tmp / "trash"
            victim = tmp / "a" / "b" / "victim"
            (victim / "sub").mkdir(parents=True)
            (victim / "sub" / "f.txt").write_text("x")
            os.chmod(victim / "sub" / "f.txt", 0o444)
            dest = actions.move_to_trash(str(victim), tmp, trash_dir=str(trash))
            self.assertFalse(victim.exists())
            self.assertTrue(Path(dest).exists())
            (victim / "sub").mkdir(parents=True)
            (victim / "sub" / "g.txt").write_text("y")
            os.chmod(victim / "sub" / "g.txt", 0o444)
            dest2 = actions.move_to_trash(str(victim), tmp, trash_dir=str(trash))
            self.assertNotEqual(dest, dest2)             # name collision gets a suffix
            actions.delete_permanently(dest)
            actions.delete_permanently(dest2)
            self.assertEqual(os.listdir(trash), [])


class Api(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.home = Path(self.tmp.name) / "home"
        dl = self.home / "Downloads"
        dl.mkdir(parents=True)
        self.victim = dl / "old.dmg"
        self.victim.write_bytes(b"\0" * (2 * MB))
        old = time.time() - 400 * 86400
        os.utime(self.victim, (old, old))
        cfg = Config(home=self.home, roots=[self.home], large_mb=1, dup_min_mb=1, workers=2, keep_file=self.home / ".ark-cleanup" / "keep.json",
                     skip_rules=True, skip_cache_walk=True, skip_editors=True)
        self.scanner = Scanner(cfg)
        self.httpd, self.app = make_server(self.scanner, 0)
        self.port = self.httpd.server_address[1]
        threading.Thread(target=self.httpd.serve_forever, daemon=True).start()

    def tearDown(self):
        self.httpd.shutdown()
        self.httpd.server_close()
        self.tmp.cleanup()

    def call(self, path, body=None, token=True, host="127.0.0.1"):
        req = urllib.request.Request("http://127.0.0.1:%d%s" % (self.port, path), method="POST" if body is not None else "GET")
        if token:
            req.add_header("X-Ark-Cleanup-Token", self.app.token)
        req.add_header("Host", host)
        data = json.dumps(body).encode() if body is not None else None
        if data:
            req.add_header("Content-Type", "application/json")
        try:
            with urllib.request.urlopen(req, data, timeout=10) as r:
                return r.status, json.loads(r.read() or b"{}")
        except urllib.error.HTTPError as e:
            return e.code, json.loads(e.read() or b"{}")

    def test_auth_and_host_checks(self):
        self.assertEqual(self.call("/api/state", token=False)[0], 401)
        self.assertEqual(self.call("/api/state", host="evil.example")[0], 403)
        self.assertEqual(self.call("/api/delete", {"ids": ["x"]}, token=False)[0], 401)

    def test_brand_images_are_served(self):
        page = urllib.request.urlopen("http://127.0.0.1:%d/" % self.port, timeout=10).read().decode("utf-8")
        self.assertIn('href="/static/favicon.png"', page)
        for name in ("mark.svg", "mark-dark.svg", "favicon.png"):
            with urllib.request.urlopen("http://127.0.0.1:%d/static/%s" % (self.port, name), timeout=10) as r:
                svg = name.endswith(".svg")
                self.assertTrue(r.headers["Content-Type"].startswith("image/svg+xml" if svg else "image/png"), name)
                self.assertTrue(r.read(8).startswith(b"<svg" if svg else b"\x89PNG\r\n\x1a\n"), name)

    def test_scan_then_delete_permanently(self):
        status, body = self.call("/api/scan", {})
        self.assertEqual(status, 200)
        for _ in range(200):
            if self.call("/api/state")[1]["scan"]["status"] != "running":
                break
            time.sleep(0.05)
        snap = self.call("/api/state")[1]
        self.assertEqual(snap["scan"]["status"], "done")
        ids = [i["id"] for i in snap["items"] if i["path"] == str(self.victim)]
        self.assertEqual(len(ids), 1)
        self.assertEqual(self.call("/api/delete", {"ids": ["nope"], "mode": "permanent"})[1]["results"][0]["ok"], False)
        status, res = self.call("/api/delete", {"ids": ids, "mode": "permanent"})
        self.assertEqual(status, 200)
        self.assertTrue(res["results"][0]["ok"])
        self.assertFalse(self.victim.exists())
        snap = self.call("/api/state")[1]
        self.assertEqual(snap["totals"]["all"]["count"], 0)
        self.assertEqual(self.call("/api/delete", {"ids": ids, "mode": "permanent"})[1]["results"][0]["error"], "already removed")

    def test_keep_blocks_delete(self):
        self.call("/api/scan", {})
        while self.call("/api/state")[1]["scan"]["status"] == "running":
            time.sleep(0.05)
        iid = self.call("/api/state")[1]["items"][0]["id"]
        self.assertEqual(self.call("/api/keep", {"id": iid, "keep": True})[1]["keep"], True)
        res = self.call("/api/delete", {"ids": [iid], "mode": "permanent"})[1]
        self.assertEqual(res["results"][0]["error"], "marked as keep")
        self.assertTrue(self.victim.exists())


if __name__ == "__main__":
    unittest.main()
