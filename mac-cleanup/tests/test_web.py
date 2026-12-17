"""Flask guided screen: routes, guards and the delete flow. Skipped when Flask is not installed."""
from __future__ import annotations

import json
import os
import socket
import sys
import tempfile
import threading
import time
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

try:
    import flask  # noqa: F401
    HAVE_FLASK = True
except ImportError:
    HAVE_FLASK = False

from ark_cleanup import movecore as M  # noqa: E402
from ark_cleanup.friendly import owner_of, decorate  # noqa: E402
from ark_cleanup.scanner import Config, Scanner  # noqa: E402

MB = 1024 * 1024


class Friendly(unittest.TestCase):
    H = "/Users/me"

    def test_owner_names(self):
        cases = {
            "/Users/me/Library/Caches/pip": "pip (Python packages)",
            "/Users/me/Library/Caches/com.apple.python": "Python (macOS)",
            "/Users/me/Library/Application Support/Google/Chrome/Default/Service Worker/CacheStorage": "Google Chrome",
            "/Users/me/Library/Application Support/Code/logs": "Visual Studio Code",
            "/Users/me/Library/Containers/com.docker.docker/Data/vms/0/data/Docker.raw": "Docker Desktop",
            "/Users/me/Library/Containers/com.microsoft.teams2/Data/Library/Caches": "Microsoft Teams",
            "/Users/me/Library/Developer/Xcode/DerivedData": "Xcode",
            "/Users/me/.cache/huggingface": "Hugging Face models",
            "/Users/me/.nuget/packages": "NuGet (.NET packages)",
            "/Users/me/Downloads/Tool.dmg": "Downloads",
            "/Users/me/Desktop/mov/film.mkv": "Desktop › mov",
            "/private/var/folders/kq/abc/C/com.apple.foo": "macOS system cache",
        }
        for path, want in cases.items():
            self.assertEqual(owner_of(path, self.H, "app-cache", "mac"), want, path)

    def test_project_owner_for_artifacts(self):
        self.assertEqual(owner_of("/Users/me/Projects/design-tools/svg-designer/bin", self.H, "dev-artifact", "mac"), "Project: svg-designer")
        self.assertEqual(owner_of("/Users/me/Projects/Samples/App1/android/app/build", self.H, "dev-artifact", "mac"), "Project: App1")
        self.assertEqual(owner_of("/Users/me/Projects/proj/.venv", self.H, "dev-artifact", "mac"), "Project: proj")
        self.assertEqual(owner_of("/Users/me/Projects/speech-model/.venv-tf", self.H, "dev-artifact", "mac"), "Project: speech-model")
        self.assertEqual(owner_of("/Users/me/Projects/mono/packages/web/node_modules", self.H, "dev-artifact", "mac"), "Project: mono")

    def test_decorate_adds_plain_fields(self):
        it = decorate({"path": "/Users/me/Library/Caches/pip", "category": "pkg-cache", "label": "x", "reason": "r", "fix": "f"}, self.H, "mac")
        self.assertEqual(it["plain_label"], "Downloaded tool parts")
        self.assertTrue(it["plain_after"])


@unittest.skipUnless(HAVE_FLASK, "Flask not installed")
class FlaskApi(unittest.TestCase):
    def setUp(self):
        from ark_cleanup.web import create_app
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
        self.app = create_app(self.scanner, token="test-token")
        self.app.testing = True
        self.client = self.app.test_client()
        self.h = {"X-Ark-Cleanup-Token": "test-token"}

    def tearDown(self):
        self.tmp.cleanup()

    def wait(self):
        for _ in range(400):
            if self.client.get("/api/state", headers=self.h).get_json()["scan"]["status"] != "running":
                return
            time.sleep(0.05)

    def test_page_and_guards(self):
        r = self.client.get("/")
        self.assertEqual(r.status_code, 200)
        self.assertIn(b"test-token", r.data)
        self.assertIn(b"ARK Cleanup", r.data)
        self.assertEqual(self.client.get("/api/state").status_code, 401)
        self.assertEqual(self.client.get("/api/state", headers={"Host": "evil.example", **self.h}).status_code, 403)
        self.assertEqual(self.client.get("/static/ui.css").status_code, 200)
        self.assertEqual(self.client.get("/static/ui.js").status_code, 200)
        self.assertEqual(self.client.get("/static/move.js").status_code, 200)
        self.assertIn(b"Move to a drive", r.data)
        self.assertIn(b'href="/static/favicon.png"', r.data)
        for name in ("mark.svg", "mark-dark.svg", "favicon.png"):
            img = self.client.get("/static/" + name)
            svg = name.endswith(".svg")
            self.assertEqual((img.status_code, img.mimetype), (200, "image/svg+xml" if svg else "image/png"), name)
            self.assertTrue(img.data.startswith(b"<svg" if svg else b"\x89PNG\r\n\x1a\n"), name)

    def test_state_is_decorated_and_delete_works(self):
        self.assertEqual(self.client.post("/api/scan", json={}, headers=self.h).status_code, 200)
        self.wait()
        snap = self.client.get("/api/state", headers=self.h).get_json()
        self.assertEqual(snap["scan"]["status"], "done")
        self.assertIn("tier_cards", snap)
        item = next(i for i in snap["items"] if i["path"] == str(self.victim))
        self.assertEqual(item["owner"], "Downloads")
        self.assertEqual(item["plain_label"], "Used installers")
        self.assertEqual(self.client.post("/api/delete", json={"ids": [item["id"]], "mode": "nonsense"}, headers=self.h).status_code, 409)
        r = self.client.post("/api/delete", json={"ids": [item["id"]], "mode": "permanent"}, headers=self.h)
        self.assertEqual(r.status_code, 200)
        self.assertTrue(r.get_json()["results"][0]["ok"])
        self.assertFalse(self.victim.exists())
        csv = self.client.get("/api/export?format=csv", headers=self.h)
        self.assertEqual(csv.status_code, 200)
        self.assertTrue(csv.data.startswith(b"tier,category"))

    def test_keep_hides_and_blocks(self):
        self.client.post("/api/scan", json={}, headers=self.h)
        self.wait()
        iid = self.client.get("/api/state", headers=self.h).get_json()["items"][0]["id"]
        self.assertTrue(self.client.post("/api/keep", json={"id": iid, "keep": True}, headers=self.h).get_json()["keep"])
        res = self.client.post("/api/delete", json={"ids": [iid], "mode": "permanent"}, headers=self.h).get_json()
        self.assertEqual(res["results"][0]["error"], "marked as keep")
        self.assertEqual(self.client.post("/api/keep", json={"id": "nope"}, headers=self.h).status_code, 404)


@unittest.skipUnless(HAVE_FLASK, "Flask not installed")
class MoveApi(unittest.TestCase):
    """Move to a drive through the API, with a temporary folder standing in for the drive."""

    def setUp(self):
        from ark_cleanup.web import create_app
        self.tmp = tempfile.TemporaryDirectory()
        root = Path(self.tmp.name)
        self.home, self.drive = root / "home", root / "drive"
        self.drive.mkdir()
        dl = self.home / "Downloads"
        dl.mkdir(parents=True)
        self.victim = dl / "old.dmg"
        self.victim.write_bytes(os.urandom(3 * MB))
        old = time.time() - 400 * 86400
        os.utime(self.victim, (old, old))
        cfg = Config(home=self.home, roots=[self.home], large_mb=1, dup_min_mb=1, workers=2, keep_file=self.home / ".ark-cleanup" / "keep.json",
                     skip_rules=True, skip_cache_walk=True, skip_editors=True)
        self.scanner = Scanner(cfg)
        self.app = create_app(self.scanner, token="t", drive_ok=lambda path: path == str(self.drive))
        self.app.testing = True
        self.mv = self.app.extensions["ark_cleanup_mover"]
        self.mv.battery = lambda: (None, None)
        self.mv.keep_awake = False
        self.c = self.app.test_client()
        self.h = {"X-Ark-Cleanup-Token": "t"}
        self.c.post("/api/scan", json={}, headers=self.h)
        for _ in range(400):
            if self.scanner.status != "running":
                break
            time.sleep(0.05)
        self.item = next(i for i in self.get("/api/state")["items"] if i["path"] == str(self.victim))

    def tearDown(self):
        self.mv.shutdown(5)
        self.tmp.cleanup()

    def get(self, path):
        return self.c.get(path, headers=self.h).get_json()

    def post(self, path, body=None):
        return self.c.post(path, json=body or {}, headers=self.h)

    def drive_rec(self, path=None):
        return {"kind": "folder", "path": str(path or self.drive), "label": "Test drive"}

    def until(self, status, seconds=30):
        for _ in range(int(seconds * 20)):
            st = self.get("/api/move/state")
            if st["status"] in status:
                return st
            time.sleep(0.05)
        self.fail("move never reached %s: %s" % (status, st))

    def test_a_folder_on_this_mac_is_refused(self):
        r = self.post("/api/move/plan", {"ids": [self.item["id"]], "drive": self.drive_rec(self.home / "Documents")})
        self.assertEqual(r.status_code, 409)
        self.assertEqual(r.get_json()["code"], "MoveError")
        self.assertIn("frees no space", r.get_json()["error"])

    def test_a_typed_address_without_ftp_off_the_home_network_is_an_ftp_server(self):
        """SPEC.md "Servers beyond home": file sharing never leaves home, so a bare name beyond home is FTP."""
        far = [(socket.AF_INET, socket.SOCK_STREAM, 6, "", ("203.0.113.7", 21))]
        with mock.patch("socket.getaddrinfo", return_value=far), mock.patch("subprocess.Popen") as opened, \
                mock.patch("socket.create_connection") as conn:
            r = self.post("/api/drives/connect", {"address": "files.example.com"})
            self.assertEqual(r.status_code, 200, r.get_json())
            self.assertEqual(r.get_json(), {"kind": "ftp", "signIn": True, "host": "files.example.com", "user": "",
                                            "address": "ftp://files.example.com/"})
            got = self.post("/api/drives/connect", {"address": "me@files.example.com:2121/Photos"}).get_json()
            self.assertEqual(got["address"], "ftp://me@files.example.com:2121/Photos")
            opened.assert_not_called()          # macOS is never asked to mount it
            conn.assert_not_called()            # and nothing is sent to the server until the person signs in
            # Typed with smb:// it stays a shared drive, and a shared drive never leaves home.
            r = self.post("/api/drives/connect", {"address": "smb://files.example.com/Photos"})
            self.assertEqual((r.status_code, r.get_json()["code"]), (409, "NotHome"))
            opened.assert_not_called()

    def test_a_typed_address_nobody_answers_and_one_at_home(self):
        with mock.patch("socket.getaddrinfo", side_effect=socket.gaierror(8, "nodename nor servname provided")):
            r = self.post("/api/drives/connect", {"address": "no-such-name.invalid"})
        self.assertEqual((r.status_code, r.get_json()["error"]), (409, "Nothing answered at that address."))
        with mock.patch("subprocess.Popen") as opened:
            r = self.post("/api/drives/connect", {"address": "192.168.1.1/USB"})
        self.assertEqual(r.get_json(), {"kind": "smb", "opened": "smb://192.168.1.1/USB", "host": "192.168.1.1", "share": "USB"})
        opened.assert_called_once()

    def test_move_then_bring_back(self):
        want = self.victim.read_bytes()
        r = self.post("/api/move/plan", {"ids": [self.item["id"]], "drive": self.drive_rec()})
        self.assertEqual(r.status_code, 200, r.get_json())
        plan = r.get_json()
        self.assertEqual((plan["files"], plan["fit"]["fits"]), (1, True))
        self.assertTrue(plan["eta"]["text"])
        self.assertEqual(self.post("/api/move/start", {"plan": plan["plan"]}).status_code, 200)
        st = self.until(("done", "failed"))
        self.assertEqual((st["status"], st["moved"]), ("done", 1), st)
        self.assertFalse(self.victim.exists())
        copy = next(self.drive.glob("ARK Cleanup/*/Downloads/old.dmg"))
        self.assertEqual(copy.read_bytes(), want)
        snap = self.get("/api/state")
        self.assertEqual(next(i for i in snap["items"] if i["id"] == self.item["id"])["status"], "moved")
        self.assertEqual(snap["totals"]["all"]["count"], 0)
        moved = self.get("/api/moved")
        self.assertEqual(moved["count"], 1)
        self.assertEqual(moved["moved"][0]["where"], "~/Downloads/old.dmg")
        self.assertEqual(self.post("/api/move/close").get_json()["status"], "idle")
        back = self.post("/api/moved/bring-back", {"id": moved["moved"][0]["id"]})
        self.assertEqual(back.status_code, 200, back.get_json())
        self.assertEqual(back.get_json()["folder"], "~/Downloads")
        self.assertEqual(self.victim.read_bytes(), want)
        self.assertTrue(copy.exists())   # the copy on the drive stays

    def test_items_in_a_move_leave_the_lists_until_it_ends(self):
        from unittest import mock
        from ark_cleanup import mover as Mmod
        from ark_cleanup.dest import FolderDest
        gate = threading.Event()

        class Held(FolderDest):
            def open_writer(self, rel, offset, truncate=True):
                gate.wait(10)
                return super().open_writer(rel, offset, truncate)

        plan = self.post("/api/move/plan", {"ids": [self.item["id"]], "drive": self.drive_rec()}).get_json()
        with mock.patch.object(Mmod, "make_dest", lambda rec, pw=None: Held(str(self.drive), "Test drive")):
            self.post("/api/move/start", {"plan": plan["plan"]})
        snap = self.get("/api/state")
        self.assertEqual(next(i for i in snap["items"] if i["id"] == self.item["id"])["status"], "moving")
        self.assertEqual(snap["totals"]["all"]["count"], 0)
        # a second move cannot start while this one runs
        r = self.post("/api/move/plan", {"ids": [self.item["id"]], "drive": self.drive_rec()})
        self.assertEqual(r.status_code, 409)
        self.post("/api/move/stop")
        gate.set()
        self.until(("stopped",))
        self.assertTrue(self.victim.exists())
        snap = self.get("/api/state")
        self.assertEqual(next(i for i in snap["items"] if i["id"] == self.item["id"])["status"], "")
        self.assertEqual(list(self.drive.rglob("*.ark-part")), [])


class BackupApi(unittest.TestCase):
    """The second round through the API the screen uses: a cloud folder, Back up by itself, Make room, Bring
    everything back (move-spec/SPEC.md)."""

    def setUp(self):
        from ark_cleanup.backup import Backup
        from ark_cleanup.web import create_app
        self.tmp = tempfile.TemporaryDirectory()
        root = Path(self.tmp.name)
        self.home, self.drive, self.cloud = root / "home", root / "drive", root / "OneDrive-Test"
        self.drive.mkdir()
        self.cloud.mkdir()
        pics = self.home / "Pictures"
        pics.mkdir(parents=True)
        self.photo = pics / "a.jpg"
        self.photo.write_bytes(os.urandom(2 * MB))
        cfg = Config(home=self.home, roots=[self.home], large_mb=1, dup_min_mb=1, workers=2, keep_file=self.home / ".ark-cleanup" / "keep.json",
                     skip_rules=True, skip_cache_walk=True, skip_editors=True)
        self.scanner = Scanner(cfg)
        self.power = {"battery": 90, "charging": True, "saver": False}
        self.bk = Backup(self.home, device="Test Mac", power=lambda: dict(self.power),
                         clock=lambda: time.time() + 600, agent=False)
        self.chosen = []         # what macOS's Choose window would give, one answer per click on Add a folder
        self.drives_ok = {str(self.drive)}
        self.app = create_app(self.scanner, token="t", drive_ok=lambda path: path in self.drives_ok, backup=self.bk,
                              cloud_ok=lambda path: path == str(self.cloud),
                              choose=lambda prompt, start: self.chosen.pop(0) if self.chosen else None)
        self.app.testing = True
        self.mv = self.app.extensions["ark_cleanup_mover"]
        self.mv.battery = lambda: (None, None)
        self.mv.keep_awake = False
        self.c = self.app.test_client()
        self.h = {"X-Ark-Cleanup-Token": "t"}

    def tearDown(self):
        self.bk.shutdown(5)
        self.mv.shutdown(5)
        self.tmp.cleanup()

    def get(self, path):
        return self.c.get(path, headers=self.h).get_json()

    def post(self, path, body=None):
        return self.c.post(path, json=body or {}, headers=self.h)

    def checked(self, rec):
        r = self.post("/api/drives/check", {"drive": rec})
        self.assertEqual(r.status_code, 200, r.get_json())
        return r.get_json()["drive"]

    def until_idle(self, seconds=30):
        for _ in range(int(seconds * 20)):
            st = self.get("/api/backup")
            if not st["running"]:
                return st
            time.sleep(0.05)
        self.fail("the backup never finished: %s" % st)

    def test_backup_make_room_and_bring_everything_back(self):
        want = self.photo.read_bytes()
        st = self.get("/api/backup")
        self.assertEqual((st["on"], st["drive"], st["kinds"], st["room"]), (False, None, "memories", "never"))
        self.assertEqual([c["shown"] for c in st["choices"] if c["on"]], ["~/Pictures"])
        self.assertEqual(self.post("/api/backup", {"on": True}).status_code, 409, "turning it on needs a drive")

        drive = self.checked({"kind": "folder", "path": str(self.drive), "label": "Test drive"})
        self.assertFalse(list(self.drive.rglob(".ark-speedtest")))
        st = self.post("/api/backup", {"driveId": drive["id"], "on": True}).get_json()
        self.assertEqual((st["on"], st["drive"]["label"]), (True, "Test drive"))

        st = self.until_idle()                  # turning it on starts the first run by itself
        self.assertIn("1 file is safe on Test drive", st["text"])
        self.assertEqual(self.post("/api/backup/now").status_code, 200)
        st = self.until_idle()
        self.assertIn("1 file is safe on Test drive", st["text"])
        self.assertTrue(self.photo.is_file())
        copy = self.drive / "ARK Cleanup" / "Test Mac" / "Pictures" / "a.jpg"
        self.assertEqual(copy.read_bytes(), want)
        self.assertEqual(st["room_now"], {"files": 1, "bytes": 2 * MB})

        self.assertEqual(self.post("/api/backup/room").status_code, 200)
        made = self.until_idle()                # it works in the background: each copy is read back first
        self.assertEqual(made["made"], {"removed": 1, "bytes": 2 * MB})
        self.assertFalse(self.photo.exists())
        self.assertEqual(self.get("/api/moved")["count"], 1)

        rows = self.get("/api/restore/list?drive=" + drive["id"])["folders"]
        self.assertEqual([(r["folder"], r["files"], r["own"]) for r in rows], [("Test Mac", 1, True)])
        self.assertEqual(self.post("/api/restore/start", {"drive": drive["id"], "folder": "Test Mac"}).status_code, 200)
        for _ in range(400):
            rs = self.get("/api/restore/state")
            if rs["status"] != "running":
                break
            time.sleep(0.05)
        self.assertEqual((rs["status"], rs["done"]), ("done", 1), rs)
        self.assertEqual(self.photo.read_bytes(), want)

    def test_a_folder_of_your_own_and_where_it_goes(self):
        project = self.home / "Projects" / "client-x"
        project.mkdir(parents=True)
        (project / "plan.jpg").write_bytes(b"x" * MB)
        old = time.time() - 3600
        os.utime(project / "plan.jpg", (old, old))
        drive = self.checked({"kind": "folder", "path": str(self.drive), "label": "Test drive"})
        self.post("/api/backup", {"driveId": drive["id"]})

        self.assertEqual(self.post("/api/backup/choose").get_json(), {"cancelled": True})
        self.chosen.append(str(self.home / "Pictures"))
        r = self.post("/api/backup/choose").get_json()
        self.assertEqual(r["problem"], "That folder is already in the list.")
        self.chosen.append(str(project))
        r = self.post("/api/backup/choose").get_json()
        self.assertEqual((r["shown"], r["target"], r["problem"]), ("~/Projects/client-x", "Projects/client-x", ""))

        bad = self.post("/api/backup", {"add": {"path": r["path"], "target": "dot."}})
        self.assertEqual(bad.status_code, 409)
        self.assertIn("do not start or end with a dot", bad.get_json()["error"])
        st = self.post("/api/backup", {"add": {"path": r["path"], "target": "Client X"}}).get_json()
        self.assertEqual([(a["shown"], a["target"], a["on"]) for a in st["added"]], [("~/Projects/client-x", "Client X", True)])
        self.assertNotIn(str(project), [c["path"] for c in st["choices"]], "an added folder is listed once, with its target")
        self.assertEqual(st["deviceFolder"], "Test Mac")

        self.assertEqual(self.post("/api/backup/now").status_code, 200)
        self.until_idle()
        self.assertEqual((self.drive / "ARK Cleanup" / "Test Mac" / "Client X" / "plan.jpg").read_bytes(), b"x" * MB)
        self.assertTrue((self.drive / "ARK Cleanup" / "Test Mac" / "Pictures" / "a.jpg").is_file())

        st = self.post("/api/backup", {"retarget": {"path": str(project), "target": "Clients/X"}}).get_json()
        self.assertEqual(st["added"][0]["target"], "Clients/X")
        st = self.post("/api/backup", {"folders": [str(self.home / "Pictures")]}).get_json()
        self.assertEqual(st["added"][0]["on"], False)
        st = self.post("/api/backup", {"remove": str(project)}).get_json()
        self.assertEqual(st["added"], [])
        self.assertTrue((self.drive / "ARK Cleanup" / "Test Mac" / "Client X" / "plan.jpg").is_file())

    def test_turned_on_while_on_battery_it_says_why_it_waits_and_back_up_now_still_works(self):
        self.power.update(charging=False)
        drive = self.checked({"kind": "folder", "path": str(self.drive), "label": "Test drive"})
        self.post("/api/backup", {"driveId": drive["id"], "on": True})
        st = self.until_idle()
        self.assertEqual(st["text"], "Waiting for the charger.")
        copy = self.drive / "ARK Cleanup" / "Test Mac" / "Pictures" / "a.jpg"
        self.assertFalse(copy.exists())
        self.post("/api/backup/now")
        st = self.until_idle()
        self.assertIn("1 file is safe on Test drive", st["text"])
        self.assertTrue(copy.is_file())

    def test_signing_in_again_must_find_the_backups_own_drive(self):
        """SPEC.md "Signing in again proves the drive": the check after the answer's Sign in ("expect") reads the
        marker and never makes one. Another drive at the address, or one with no marker, changes nothing, writes
        nothing there and is not remembered; picking a drive with Change is the usual check."""
        rec = {"kind": "folder", "path": str(self.drive), "label": "Test drive"}
        drive = self.checked(rec)
        self.post("/api/backup", {"driveId": drive["id"]})
        root = self.drive / M.ROOT
        r = self.post("/api/drives/check", {"drive": rec, "expect": drive["id"]})
        self.assertEqual((r.status_code, r.get_json()["drive"]["id"]), (200, drive["id"]), "its own drive: signed in")

        words = ("Another drive answers at its address. ARK Cleanup backs up only to the drive it was set up with. "
                 "If you replaced Test drive, choose the new one with Change.")
        other = json.dumps({"app": "ARK Cleanup", "v": 1, "id": "someone-elses-drive", "created": "2026-01-01T00:00:00Z"})
        (root / M.MARKER).write_text(other)
        before = sorted(p.relative_to(self.drive) for p in self.drive.rglob("*"))
        r = self.post("/api/drives/check", {"drive": rec, "expect": drive["id"]})
        self.assertEqual((r.status_code, r.get_json()["code"], r.get_json()["error"]), (409, "NotTheDrive", words))
        self.assertEqual((root / M.MARKER).read_text(), other, "the other drive's marker is left as it was")
        self.assertEqual(sorted(p.relative_to(self.drive) for p in self.drive.rglob("*")), before, "nothing written")
        self.assertEqual([d["id"] for d in self.mv.drives.all()], [drive["id"]], "the other drive is not remembered")
        self.assertEqual(self.get("/api/backup")["drive"]["id"], drive["id"], "the backup keeps its drive")

        for p in sorted(root.rglob("*"), reverse=True):          # a new disk in its place: no ARK Cleanup folder at all
            p.rmdir() if p.is_dir() else p.unlink()
        root.rmdir()
        r = self.post("/api/drives/check", {"drive": rec, "expect": drive["id"]})
        self.assertEqual((r.status_code, r.get_json()["code"]), (409, "NotTheDrive"))
        self.assertEqual(list(self.drive.iterdir()), [], "no marker, folder or Read me is made on it")
        self.assertEqual([d["id"] for d in self.mv.drives.all()], [drive["id"]])

        fresh = self.checked(rec)                                 # Change: the usual check makes it a drive of its own
        self.assertNotEqual(fresh["id"], drive["id"])
        self.assertTrue((root / M.MARKER).is_file())

    def test_a_drive_that_holds_the_backup_at_another_place_is_taken_only_for_the_backup(self):
        """SPEC.md "The backup's id at another place": a copy of the drive's ARK Cleanup folder carries its id. Chosen
        for Bring everything back or a move, it is refused before anything is written, and the backup keeps its drive;
        chosen for the backup (Change), it takes the drive's place, as "The drive explains itself" promises."""
        import shutil
        from ark_cleanup.mover import same_place
        rec = {"kind": "folder", "path": str(self.drive), "label": "Test drive"}
        drive = self.checked(rec)
        self.post("/api/backup", {"driveId": drive["id"]})
        bigger = Path(self.tmp.name) / "bigger"
        bigger.mkdir()
        shutil.copytree(str(self.drive / M.ROOT), str(bigger / M.ROOT))
        self.drives_ok.add(str(bigger))
        copy = {"kind": "folder", "path": str(bigger), "label": "Big Disk"}
        words = ("It has the same ARK Cleanup folder as Test drive, the drive your backup uses. To use it here, choose "
                 "it for the backup with Change first.")
        files = lambda: sorted((str(p.relative_to(bigger)), p.stat().st_mtime_ns) for p in bigger.rglob("*"))
        before = files()
        for path, b in (("/api/drives/check", {"drive": copy, "for": "restore"}), ("/api/drives/check", {"drive": copy}),
                        ("/api/move/plan", {"drive": copy, "ids": []})):
            r = self.post(path, b)
            self.assertEqual((r.status_code, r.get_json()["code"], r.get_json()["error"]), (409, "HoldsBackup", words), b)
            self.assertEqual(files(), before, "nothing is written on it")
            self.assertEqual([(d["id"], d["path"]) for d in self.mv.drives.all()], [(drive["id"], str(self.drive))])
            self.assertEqual(self.get("/api/backup")["drive"]["label"], "Test drive", "the backup keeps its drive")
        r = self.post("/api/drives/check", {"drive": rec, "for": "restore"})
        self.assertEqual(r.status_code, 200, "the backup's own drive, at its own place, is used as before")

        r = self.post("/api/drives/check", {"drive": copy, "for": "backup"})      # Change: the bigger drive takes over
        self.assertEqual((r.status_code, r.get_json()["drive"]["id"]), (200, drive["id"]))
        self.assertEqual([(d["id"], d["path"]) for d in self.mv.drives.all()], [(drive["id"], str(bigger))])
        self.assertEqual(self.get("/api/backup")["drive"]["label"], "Big Disk")
        r = self.post("/api/drives/check", {"drive": rec, "for": "restore"})
        self.assertEqual((r.status_code, r.get_json()["code"]), (409, "HoldsBackup"), "now the old one is elsewhere")
        self.assertIn("same ARK Cleanup folder as Big Disk,", r.get_json()["error"])

        self.post("/api/backup", {"driveId": ""})                  # no backup: a copy is remembered as before
        r = self.post("/api/drives/check", {"drive": rec, "for": "restore"})
        self.assertEqual(r.status_code, 200)

        ftp = {"kind": "ftp", "host": "NAS.local", "port": 21, "base": "/usb1/"}
        self.assertTrue(same_place(ftp, dict(ftp, host="nas.local", base="/usb1", user="other")))
        for other in (dict(ftp, host="nas2.local"), dict(ftp, port=2121), dict(ftp, base="/usb2"), rec, dict(ftp, kind="folder")):
            self.assertFalse(same_place(ftp, other), other)
        self.assertTrue(same_place(rec, dict(rec, label="renamed", path=str(self.drive) + "/")))
        self.assertFalse(same_place(rec, dict(rec, kind="cloud")))

    def test_the_answer_everyone_on_the_drive_and_check_my_backup(self):
        """The third round through the API the screen uses (SPEC.md "A backup a family can live with")."""
        st = self.get("/api/backup")
        self.assertEqual((st["health"], st["headline"], st["button"]), ("off", "Not backed up yet", "Set up backup"))
        self.assertEqual((st["family"], st["runway"]["text"], st["checkedWhen"]), ([], "", ""))
        drive = self.checked({"kind": "folder", "path": str(self.drive), "label": "Test drive"})
        self.assertEqual((self.drive / "ARK Cleanup" / "Read me first.txt").read_bytes(),
                         M.readme_text().encode("ascii"), "the check leaves the drive's Read me")
        self.post("/api/backup", {"driveId": drive["id"], "on": True})
        st = self.until_idle()
        self.assertEqual((st["health"], st["headline"], st["button"]), ("safe", "Everything is safe", ""))
        self.assertTrue(st["sentence"].startswith("1 file is on Test drive. Last backed up today at "), st["sentence"])

        # someone else in the house backs up to the same drive; their status file says what it likes
        other = self.drive / "ARK Cleanup" / "Pixel 8"
        other.mkdir()
        (other / M.STATUS).write_text(json.dumps({"device": "<b>Pixel</b>", "system": "Android", "files": 3,
                                                  "bytes": MB, "recent": MB, "lastOk": "2026-01-01T00:00:00Z"}))
        self.post("/api/backup/now")
        st = self.until_idle()
        rows = [(r["folder"], r["own"], r["late"]) for r in st["family"]]
        self.assertEqual(rows, [("Test Mac", True, False), ("Pixel 8", False, True)])
        self.assertTrue(st["family"][0]["line"].startswith("Test Mac (this Mac) · 1 file · 2 MB · safe as of today at "),
                        st["family"][0]["line"])
        self.assertEqual(st["family"][1]["device"], "<b>Pixel</b>", "sent as text; the page sets it with textContent")
        self.assertTrue(st["familyWhen"].startswith("today at "))
        self.assertTrue(st["runway"]["text"].startswith("Test drive "), st["runway"])
        # a Mac that writes times as 7:42 PM: the page says so (ui.js), and every {when} follows
        twelve = self.c.get("/api/backup", headers={**self.h, "X-Ark-Clock": "12"}).get_json()
        for said in (twelve["sentence"], twelve["family"][0]["line"], twelve["familyWhen"]):
            self.assertRegex(said, r"today at (1[0-2]|[1-9]):[0-5][0-9] (AM|PM)", said)
        self.assertNotRegex(st["sentence"], r" (AM|PM)", "without it, the 24-hour clock")

        r = self.post("/api/backup/check")
        self.assertEqual(r.status_code, 200)
        st = self.until_idle()
        self.assertEqual(st["checked"]["text"], "Every copy on Test drive was checked in the last 30 days.")
        self.assertTrue(st["checkedWhen"].startswith("today at "))

        st = self.post("/api/backup", {"ack": True}).get_json()
        self.assertEqual(st["health"], "safe")
        st = self.post("/api/backup", {"on": False}).get_json()
        self.assertEqual((st["health"], st["button"]), ("off", "Set up backup"))

    def test_check_my_backup_waits_for_a_move(self):
        drive = self.checked({"kind": "folder", "path": str(self.drive), "label": "Test drive"})
        self.post("/api/backup", {"driveId": drive["id"]})
        from unittest import mock
        with mock.patch.object(self.mv, "moving", lambda: True):
            r = self.post("/api/backup/check")
        self.assertEqual(r.status_code, 409)
        self.assertIn("a move is running", r.get_json()["error"])

    def test_the_page_has_every_part_of_the_backup_screen(self):
        page = self.c.get("/?t=t").get_data(as_text=True)
        for part in ("bkAnswer", "bkHeadline", "bkSentence", "bkAct", "bkOn", "bkWhere", "bkRunway", "bkChoose",
                     "bkMixed", "bkAdd", "bkBattery", "bkNow", "bkCheck", "bkRestore", "bkChecked", "bkFamily",
                     "bkFamilyRows", "bkRoomNow"):
            self.assertIn('id="%s"' % part, page, part)
        order = [page.index('id="%s"' % part) for part in ("bkAnswer", "bkOn", "bkWhere", "bkMixed", "bkBattery",
                                                            "bkNow", "bkFamily", "bkRoom")]
        self.assertEqual(order, sorted(order), "the parts come in the order of SPEC.md \"The screen in every app\"")
        script = (Path(__file__).resolve().parents[1] / "ark_cleanup" / "web" / "static" / "backup.js").read_text()
        self.assertNotIn("innerHTML = rows", script)
        self.assertIn("li.textContent = r.line", script, "a row that came from a drive is set as text")

    def test_cloud_folders_are_listed_and_only_those_are_accepted(self):
        from unittest import mock
        from ark_cleanup import drives as D
        found = [{"key": str(self.cloud), "kind": "cloud", "provider": "onedrive", "path": str(self.cloud),
                  "label": "OneDrive", "network": False, "free": -1, "id": None}]
        with mock.patch.object(D, "cloud_folders", lambda home: found), mock.patch.object(D, "volumes", lambda home=None: []):
            listed = self.get("/api/drives")
            self.assertEqual([c["label"] for c in listed["clouds"]], ["OneDrive"])
            r = self.post("/api/drives/check", {"drive": {"kind": "cloud", "path": str(self.home / "Documents"), "label": "x"}})
            self.assertEqual(r.status_code, 409)
            drive = self.checked({"kind": "cloud", "path": str(self.cloud), "label": "OneDrive", "provider": "onedrive"})
            self.assertEqual(drive["kind"], "cloud")
            listed = self.get("/api/drives")
            self.assertEqual(listed["clouds"], [], "once remembered it is listed with the remembered drives")
            self.assertEqual([(r["label"], r["connected"]) for r in listed["remembered"]], [("OneDrive", True)])


def _rig_up() -> bool:
    try:
        from tests.test_move import rig_up
        return rig_up()
    except ImportError:
        return False


@unittest.skipUnless(HAVE_FLASK and _rig_up(), "Flask or the test drive (move-spec/test-drive/rig.sh up) missing")
class FtpFolderApi(unittest.TestCase):
    """Choose a folder on an FTP server, through the API the screen uses, against the test drive's FTP."""

    def setUp(self):
        import ftplib
        import uuid
        from tests.test_move import RIG
        from ark_cleanup.web import create_app
        self.rig = RIG
        self.tmp = tempfile.TemporaryDirectory()
        home = Path(self.tmp.name) / "home"
        home.mkdir()
        cfg = Config(home=home, roots=[home], large_mb=1, dup_min_mb=1, workers=1, keep_file=home / ".ark-cleanup" / "keep.json",
                     skip_rules=True, skip_cache_walk=True, skip_editors=True)
        self.app = create_app(Scanner(cfg), token="t")
        self.app.testing = True
        self.mv = self.app.extensions["ark_cleanup_mover"]
        self.c = self.app.test_client()
        self.h = {"X-Ark-Cleanup-Token": "t"}
        self.top = "/drive/api-" + uuid.uuid4().hex[:8]
        f = ftplib.FTP()
        f.connect(RIG[0], RIG[1], timeout=10)
        f.login(RIG[2], RIG[3])
        for d in ("", "/Photos", "/Photos/2025", "/.trash"):
            f.mkd(self.top + d)
        f.quit()

    def tearDown(self):
        import ftplib
        from tests.test_move import ftp_rmtree
        self.mv.shutdown(5)
        self.tmp.cleanup()
        f = ftplib.FTP()
        f.connect(self.rig[0], self.rig[1], timeout=10)
        f.login(self.rig[2], self.rig[3])
        ftp_rmtree(f, self.top)
        f.quit()

    def post(self, path, body=None):
        return self.c.post(path, json=body or {}, headers=self.h)

    def ok(self, path, body):
        r = self.post(path, dict(body, password=self.rig[3]))
        self.assertEqual(r.status_code, 200, r.get_json())
        return r.get_json()

    def test_connect_choose_open_up_create_use_then_check(self):
        host, port, user, pw = self.rig
        # A new server: the person chooses next, starting at the typed folder.
        r = self.ok("/api/drives/connect", {"address": "ftp://%s:%d%s" % (host, port, self.top), "user": user, "label": "Rig"})
        self.assertTrue(r["choose"])
        drive = r["drive"]
        self.assertEqual(drive["base"], self.top)
        got = self.ok("/api/drives/folders", {"drive": drive, "path": drive["base"]})
        self.assertEqual((got["path"], got["folders"], got["here"]), (self.top, ["Photos"], False))
        got = self.ok("/api/drives/folders", {"drive": drive, "path": got["path"], "open": "Photos"})
        self.assertEqual((got["path"], got["folders"]), (self.top + "/Photos", ["2025"]))
        got = self.ok("/api/drives/folders", {"drive": drive, "path": got["path"], "open": ".."})
        self.assertEqual(got["path"], self.top)
        r = self.post("/api/drives/folders", {"drive": drive, "path": self.top, "open": ".trash", "password": pw})
        self.assertEqual((r.status_code, r.get_json()["error"]), (409, "That folder cannot be opened."))
        r = self.post("/api/drives/folders", {"drive": drive, "path": self.top, "create": "a/b", "password": pw})
        self.assertEqual((r.status_code, r.get_json()["error"]), (409, "Use a name without / or \\ that does not start with a dot."))
        got = self.ok("/api/drives/folders", {"drive": drive, "path": self.top, "create": "For ARK"})
        self.assertEqual((got["path"], got["folders"]), (self.top + "/For ARK", []))
        # Use this folder: tested, then it is the drive's base, and the usual check remembers it there.
        used = self.ok("/api/drives/folder", {"drive": drive, "path": got["path"]})["drive"]
        self.assertEqual(used["base"], self.top + "/For ARK")
        checked = self.ok("/api/drives/check", {"drive": used})["drive"]
        self.assertEqual(checked["base"], self.top + "/For ARK")
        listed = self.ok("/api/drives/folders", {"drive": checked, "path": checked["base"]})
        self.assertEqual((listed["folders"], listed["here"]), ([], True))
        # Signing in again to the remembered drive keeps its folder and goes straight to the check.
        again = self.ok("/api/drives/connect", {"kind": "ftp", "host": host, "port": port, "base": checked["base"],
                                                "user": user, "known": True, "label": "Rig"})
        self.assertEqual((again["choose"], again["drive"]["base"]), (False, self.top + "/For ARK"))

    def test_no_folder_typed_starts_where_the_server_puts_you(self):
        host, port, user, _pw = self.rig
        r = self.ok("/api/drives/connect", {"address": "ftp://%s:%d" % (host, port), "user": user, "label": "Rig"})
        self.assertEqual((r["choose"], r["drive"]["base"]), (True, "/"))
        r = self.ok("/api/drives/connect", {"address": "ftp://%s:%d/no/such/folder" % (host, port), "user": user})
        self.assertEqual(r["drive"]["base"], "/", "a typed folder that is not there: start where the server puts you")
        got = self.ok("/api/drives/folders", {"drive": r["drive"], "path": "/"})
        self.assertIn("drive", got["folders"])
        r = self.post("/api/drives/folders", {"drive": {"kind": "folder", "path": "/tmp"}, "path": "/"})
        self.assertEqual(r.status_code, 409)


if __name__ == "__main__":
    unittest.main()
