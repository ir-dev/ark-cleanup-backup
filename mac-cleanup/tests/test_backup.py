"""The second round of move-spec/SPEC.md: Back up by itself, Make room by itself, Bring everything back, cloud
folders and servers beyond home. Everything runs against folders in a temp directory; the FTP part needs the test
drive (move-spec/test-drive) and skips itself without it."""
from __future__ import annotations

import hashlib
import json
import os
import plistlib
import sys
import threading
import time
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from ark_cleanup import backup as Bmod  # noqa: E402
from ark_cleanup import mover as Mmod  # noqa: E402
from ark_cleanup import movecore as M  # noqa: E402
from ark_cleanup.backup import Backup  # noqa: E402
from ark_cleanup.dest import (AskCert, AskPlain, CertChanged, CloudDest, DriveGone, FolderDest, FtpDest,  # noqa: E402
                              NotHome, Refused, SignIn)
from ark_cleanup.mover import Mover, Releases, WorkLock, check_drive, remembered  # noqa: E402

from tests.test_move import MB, RIG, Base, rig_up, sha  # noqa: E402

DAY = 86400
ON_POWER = {"battery": 80, "charging": True, "saver": False}
ON_BATTERY = {"battery": 80, "charging": False, "saver": False}


class BackupBase(Base):
    def setUp(self):
        super().setUp()
        (self.home / "Pictures").mkdir()
        self.power = dict(ON_POWER)
        self.skew = 600.0          # the clock runs ten minutes ahead, so files made just now count as settled
        self.rec = self.check(self.drive)

    def check(self, path: Path, kind: str = "folder") -> dict:
        """What choosing a drive in the screen does: check it, remember it."""
        rec = {"kind": kind, "path": str(path), "label": "Test drive"}
        dest = Mmod.make_dest(rec)
        try:
            info = check_drive(dest, "Test Mac", measure=False)
        finally:
            dest.close()
        rec = remembered(rec, info, dest)
        Mmod.Drives(Mmod.data_dir(self.home) / "drives.json").remember(rec)
        return rec

    def backup(self, **kw) -> Backup:
        b = Backup(self.home, device="Test Mac", power=lambda: dict(self.power),
                   clock=lambda: time.time() + self.skew, agent=False, **kw)
        b._save(on=True, driveId=self.rec["id"], folders=[str(self.home / "Pictures"), str(self.home / "Movies")])
        return b

    def index(self, device: str = "Test Mac") -> dict:
        return json.loads((self.drive / M.ROOT / M.device_folder(device) / M.INDEX).read_text())


class Runs(BackupBase):
    def test_copied_checked_and_kept_then_nothing_to_do(self):
        a = self.make_file("Pictures/2026/a.jpg", 5 * MB + 7, 1)
        v = self.make_file("Movies/clip.mp4", 9 * MB, 2)
        self.make_file("Pictures/notes.txt", MB, 3)                       # not a photo or a video
        self.make_file("Pictures/.thumbs/t.jpg", MB, 4)                   # hidden
        self.make_file("Pictures/Photos Library.photoslibrary/originals/x.jpg", MB, 5)   # a package
        b = self.backup()
        out = b.run()
        self.assertEqual((out["ran"], out["wait"], out["copied"], out["failed"]), (True, "", 2, 0), out)
        for p, rel in ((a, "Pictures/2026/a.jpg"), (v, "Movies/clip.mp4")):
            self.assertTrue(p.is_file(), "the original stays")
            self.assertEqual(sha(self.remote(rel)), sha(p))
        files = self.index()["files"]
        self.assertEqual(sorted(e["remote"] for e in files), ["Movies/clip.mp4", "Pictures/2026/a.jpg"])
        self.assertTrue(all(e.get("kept") is True for e in files))
        self.assertEqual(b.mover.moved.all(), [], "a backup is not a move")
        self.assertFalse(list(self.drive.rglob("*" + M.PART_SUFFIX)))
        self.assertFalse(list(self.drive.rglob(".ark-speedtest")), "no speed test in a backup run")
        st = b.settings()
        self.assertEqual((st["failures"], st["wait"], st["safe"], st["waiting"]), (0, "", 2, 0))
        self.assertIn("2 files are safe on Test drive", b.status()["text"])

        # A second run, an hour later: nothing to copy, nothing written.
        before = {p: p.stat().st_mtime_ns for p in self.drive.rglob("*") if p.is_file()}
        self.skew += M.AUTO_EVERY
        out = b.run()
        self.assertEqual((out["ran"], out["copied"]), (True, 0), out)
        self.assertEqual(before, {p: p.stat().st_mtime_ns for p in self.drive.rglob("*") if p.is_file()})

    def test_everything_kind_takes_other_files_too(self):
        self.make_file("Pictures/notes.txt", MB, 3)
        b = self.backup()
        b._save(kinds="all")
        self.assertEqual(b.run()["copied"], 1)

    def test_changed_file_goes_again_beside_the_old_version(self):
        a = self.make_file("Pictures/a.jpg", 2 * MB, 1)
        b = self.backup()
        self.assertEqual(b.run()["copied"], 1)
        first = sha(a)
        self.make_file("Pictures/a.jpg", 3 * MB, 9)
        self.skew += M.AUTO_EVERY
        self.assertEqual(b.run()["copied"], 1)
        self.assertEqual(sha(self.remote("Pictures/a.jpg")), first, "the older version is still there")
        self.assertEqual(sha(self.remote("Pictures/a (2).jpg")), sha(a))
        self.assertEqual(sorted(e["remote"] for e in self.index()["files"]), ["Pictures/a (2).jpg", "Pictures/a.jpg"])

    def test_not_due_yet(self):
        self.make_file("Pictures/a.jpg", MB, 1)
        b = self.backup()
        self.assertTrue(b.run()["ran"])
        self.make_file("Pictures/b.jpg", MB, 2)
        self.skew += M.AUTO_EVERY - 30
        self.assertFalse(b.run()["ran"], "an hour has not passed")
        self.assertTrue(b.run(force=True)["ran"], "Back up now does not wait")

    def test_on_battery_it_waits_and_touches_nothing(self):
        self.make_file("Pictures/a.jpg", MB, 1)
        self.power = dict(ON_BATTERY)
        b = self.backup()
        with mock.patch.object(Bmod, "make_dest", side_effect=AssertionError("the drive must not be touched")):
            out = b.run()
        self.assertEqual((out["ran"], out["wait"]), (False, "wait_charger"))
        self.assertEqual(b.settings()["failures"], 0)
        self.assertEqual(b.status()["text"], "Waiting for the charger.")
        b._save(onBattery=True)
        self.assertEqual(b.run()["copied"], 1, "allowed on battery above 40%")

    def test_drive_away_backs_off(self):
        self.make_file("Pictures/a.jpg", MB, 1)
        b = self.backup()
        away = self.drive.with_name("drive-away")
        self.drive.rename(away)
        b.locate = lambda rec: None
        out = b.run()
        self.assertEqual((out["ran"], out["wait"]), (True, "wait_drive"))
        self.assertEqual(b.settings()["failures"], 1)
        self.assertEqual(b.status()["text"], "Waiting for Test drive.")
        self.skew += M.AUTO_RETRY_FIRST - 30
        self.assertFalse(b.run()["ran"], "15 minutes have not passed")
        away.rename(self.drive)
        self.skew += 60
        out = b.run()
        self.assertEqual((out["wait"], out["copied"]), ("", 1))
        self.assertEqual(b.settings()["failures"], 0)

    def test_cut_mid_file_carries_on_by_itself(self):
        big = self.make_file("Movies/big.mp4", 7 * M.CHUNK + 99, 1)
        writes = []

        class Flaky(FolderDest):
            """The drive goes away after three chunks and stays away until it is mended."""
            broken, down = True, False

            def connect(self):
                if Flaky.down:
                    raise DriveGone()
                super().connect()

            def open_writer(self, rel, offset, truncate=True):
                w = super().open_writer(rel, offset, truncate)
                if rel.endswith(M.PART_SUFFIX) and M.INDEX not in rel:
                    writes.append(offset)
                    inner, n = w.write, [0]

                    def write(data):
                        if Flaky.broken and offset // M.CHUNK + n[0] >= 3:
                            Flaky.down = True
                            raise DriveGone()
                        inner(data)
                        n[0] += 1
                    w.write = write
                return w

        b = self.backup()
        flaky = lambda rec, pw=None: Flaky(rec["path"], rec.get("label", ""), rec.get("fs"))  # noqa: E731
        with mock.patch.object(Mmod, "make_dest", flaky):
            out = b.run()
        self.assertEqual((out["wait"], out["copied"]), ("wait_drive", 0), out)
        part = self.remote("Movies/.big.mp4" + M.PART_SUFFIX)
        self.assertEqual(part.stat().st_size, 3 * M.CHUNK, "three checked chunks are on the drive")
        self.assertTrue((Mmod.data_dir(self.home) / "moves" / "auto.json").is_file())

        Flaky.broken = Flaky.down = False
        writes.clear()
        self.skew += M.AUTO_RETRY_FIRST + 1
        b2 = self.backup()                                   # another process, later
        with mock.patch.object(Mmod, "make_dest", flaky):
            out = b2.run()
        self.assertEqual((out["wait"], out["copied"]), ("", 1), out)
        self.assertEqual(writes, [3 * M.CHUNK], "it carried on from the fourth chunk, not from the start")
        self.assertEqual(sha(self.remote("Movies/big.mp4")), sha(big))
        self.assertTrue(big.is_file())

    def test_a_move_by_hand_takes_over(self):
        self.make_file("Movies/one.mp4", 6 * M.CHUNK, 1)
        mine = self.make_file("Movies/mine.bin", 2 * MB, 2)
        started = threading.Event()

        class Slow(FolderDest):
            def open_writer(self, rel, offset, truncate=True):
                w = super().open_writer(rel, offset, truncate)
                if rel.endswith("one.mp4" + M.PART_SUFFIX):
                    inner = w.write

                    def write(data):
                        started.set()
                        time.sleep(0.3)
                        inner(data)
                    w.write = write
                return w

        b = self.backup()
        slow = lambda rec, pw=None: Slow(rec["path"], rec.get("label", ""), rec.get("fs"))  # noqa: E731
        result = {}
        with mock.patch.object(Mmod, "make_dest", slow):
            t = threading.Thread(target=lambda: result.update(b.run()))
            t.start()
            self.assertTrue(started.wait(10))
            m = self.mover()
            plan, st = self.run_move(m, [self.item(mine)], rec=dict(self.rec))
            t.join(30)
        self.assertEqual(st["status"], "done", st)
        self.assertFalse(mine.exists(), "the move by hand went through")
        self.assertEqual(result.get("wait"), "busy", result)
        self.assertEqual(b.settings()["failures"], 0, "stepping aside is not a failure")
        out = b.run()                                        # no back-off: it may carry straight on
        self.assertEqual((out["wait"], out["copied"]), ("", 1), out)
        self.assertEqual(len(self.index()["files"]), 2)

    def test_backup_waits_while_a_move_holds_the_lock(self):
        self.make_file("Pictures/a.jpg", MB, 1)
        b = self.backup()
        other = WorkLock(Mmod.data_dir(self.home))
        self.assertTrue(other.acquire())
        try:
            self.assertEqual(b.run()["wait"], "busy")
        finally:
            other.release()
        self.assertEqual(b.run()["copied"], 1)


class Room(BackupBase):
    def backed_up(self, names):
        files = [self.make_file("Pictures/" + n, MB, i) for i, n in enumerate(names)]
        b = self.backup()
        self.assertEqual(b.run()["copied"], len(names))
        return b, files

    def test_age_rule_removes_only_what_has_been_safe_for_30_days(self):
        b, (a, c) = self.backed_up(["a.jpg", "c.jpg"])
        b._save(room="age")
        self.skew += 29 * DAY
        self.assertEqual(b.make_room()["removed"], 0)
        self.assertTrue(a.is_file() and c.is_file())
        self.skew += 2 * DAY
        out = b.make_room()
        self.assertEqual((out["removed"], out["bytes"]), (2, 2 * MB))
        self.assertFalse(a.exists() or c.exists())
        self.assertTrue(all("kept" not in e for e in self.index()["files"]))
        moved = b.mover.moved.all()
        self.assertEqual(sorted(m["name"] for m in moved), ["a.jpg", "c.jpg"])
        # Bring back works on it like on any moved file.
        m = self.mover()
        back = m.bring_back(next(x["id"] for x in moved if x["name"] == "a.jpg"))
        self.assertEqual(sha(back["path"]), sha(self.remote("Pictures/a.jpg")))

    def test_tight_rule_only_when_almost_full(self):
        b, (a,) = self.backed_up(["a.jpg"])
        b._save(room="tight")
        self.skew += 2 * DAY
        roomy = mock.Mock(free=200 * 1024 ** 3, total=500 * 1024 ** 3)
        full = mock.Mock(free=1 * 1024 ** 3, total=500 * 1024 ** 3)
        with mock.patch.object(Bmod.shutil, "disk_usage", return_value=roomy):
            self.assertEqual(b.make_room()["removed"], 0)
        with mock.patch.object(Bmod.shutil, "disk_usage", return_value=full):
            self.assertEqual(b.make_room()["removed"], 1)
        self.assertFalse(a.exists())

    def test_moved_rule_removes_each_original_in_the_run_that_copied_it(self):
        a = self.make_file("Pictures/a.jpg", MB, 1)
        want = sha(a)
        b = self.backup()
        self.assertEqual(b.configure({"room": "moved"})["room"], "moved")
        self.assertEqual(b.settings()["room"], "moved", "kept, not read back as never")
        out = b.run()
        self.assertEqual((out["copied"], out["room"]), (1, MB))
        self.assertFalse(a.exists(), "no 30 days, no almost full: it goes as soon as its copy is checked")
        self.assertEqual(sha(self.remote("Pictures/a.jpg")), want)
        self.assertEqual([m["name"] for m in b.mover.moved.all()], ["a.jpg"])
        # A file that arrives later goes in the next run the same way; one whose copy went bad stays.
        c = self.make_file("Pictures/c.jpg", MB, 2)
        d = self.make_file("Pictures/d.jpg", MB, 3)
        real = Bmod.Backup._same_copy
        with mock.patch.object(Bmod.Backup, "_same_copy",
                               lambda svc, dest, full, e: False if full.endswith("d.jpg") else real(svc, dest, full, e)):
            self.assertEqual(b.run(force=True)["copied"], 2)
        self.assertFalse(c.exists())
        self.assertTrue(d.is_file(), "its copy did not read back the same, so the original stays")

    def test_a_copy_with_the_same_size_but_other_content_keeps_the_original(self):
        b, (a, c) = self.backed_up(["a.jpg", "c.jpg"])
        copy = self.remote("Pictures/a.jpg")
        data = bytearray(copy.read_bytes())
        data[len(data) // 2] ^= 0xFF                                    # one byte went bad on the drive
        copy.write_bytes(bytes(data))
        out = b.make_room(everything=True)
        self.assertEqual(out["removed"], 1)
        self.assertTrue(a.is_file(), "its copy no longer matches, so the original stays")
        self.assertFalse(c.exists())
        self.assertNotIn("Pictures/a.jpg", [e["remote"] for e in self.index()["files"]], "it is copied again next run")
        self.assertEqual(b.run(force=True)["copied"], 1)
        copies = [sha(p) for p in self.remote("Pictures/a.jpg").parent.iterdir() if p.name.startswith("a")]
        self.assertIn(sha(a), copies, "a good copy is on the drive again")

    def test_the_drives_index_cannot_choose_what_is_removed(self):
        b, (a,) = self.backed_up(["a.jpg"])
        doc = self.make_file("Documents/thesis.docx", MB, 9)            # not in a folder that is backed up
        hid = self.make_file("Pictures/.private/p.jpg", MB, 10)         # hidden: the backup never copies it
        index = self.index()
        for k, victim in enumerate((doc, hid)):
            rel = "Pictures/planted-%d.jpg" % k
            planted = self.remote(rel)
            planted.write_bytes(victim.read_bytes())                    # even with an identical copy on the drive
            st = victim.stat()
            index["files"].append({"remote": rel, "source": str(victim), "size": st.st_size,
                                   "mtime": int(st.st_mtime_ns // 1_000_000), "sha256": sha(victim), "kept": True,
                                   "moved": "2026-01-01T00:00:00Z"})
        index["files"].append({"remote": "../../../" + a.name, "source": str(a), "size": MB, "mtime": 1, "kept": True})
        (self.drive / M.ROOT / "Test Mac" / M.INDEX).write_text(json.dumps(index))
        out = b.make_room(everything=True)
        self.assertEqual(out["removed"], 1, "only the file this Mac backed up from a chosen folder")
        self.assertFalse(a.exists())
        self.assertTrue(doc.is_file() and hid.is_file())
        self.assertEqual(b.room_size()["files"], 0)

    def test_make_room_now_works_in_the_background_and_reports(self):
        b, files = self.backed_up(["a.jpg", "c.jpg", "d.jpg"])
        st = b.start_room()
        self.assertTrue(st["running"])
        made = b.wait_room(30)
        self.assertEqual(made, {"removed": 3, "bytes": 3 * MB})
        st = b.status()
        self.assertFalse(st["running"])
        self.assertEqual(st["made"], made)
        self.assertFalse(any(f.exists() for f in files))

    def test_copy_gone_or_changed_keeps_the_original(self):
        b, (a, c, d) = self.backed_up(["a.jpg", "c.jpg", "d.jpg"])
        self.remote("Pictures/a.jpg").unlink()                         # its copy is gone
        with open(self.remote("Pictures/c.jpg"), "ab") as fh:           # its copy is not the size it was
            fh.write(b"x")
        self.make_file("Pictures/d.jpg", 2 * MB, 77)                    # the original changed after the backup
        out = b.make_room(everything=True)
        self.assertEqual(out["removed"], 0)
        self.assertTrue(a.is_file() and c.is_file() and d.is_file())
        left = sorted(e["remote"] for e in self.index()["files"])
        self.assertEqual(left, ["Pictures/d.jpg"], "entries without a good copy are dropped, to be copied again")

    def test_make_room_now_and_its_size(self):
        b, (a, c) = self.backed_up(["a.jpg", "c.jpg"])
        self.assertEqual(b.room_size(), {"files": 2, "bytes": 2 * MB})
        self.assertEqual(b.make_room(everything=True)["removed"], 2)
        self.assertEqual(b.room_size(), {"files": 0, "bytes": 0})

    def test_runs_after_a_backup_when_switched_on(self):
        a = self.make_file("Pictures/a.jpg", MB, 1)
        b = self.backup()
        b._save(room="age")
        self.assertEqual(b.run()["room"], 0)
        self.skew += 31 * DAY
        self.assertEqual(b.run()["room"], MB)
        self.assertFalse(a.exists())


class Restore(BackupBase):
    def test_bring_everything_back_gives_the_same_bytes_and_dates(self):
        a = self.make_file("Pictures/2026/a.jpg", 5 * MB + 3, 1)
        v = self.make_file("Movies/clip.mp4", 2 * M.CHUNK + 5, 2)
        os.utime(a, (1_700_000_000, 1_700_000_000))
        b = self.backup()
        self.assertEqual(b.run()["copied"], 2)
        sums = {p: (sha(p), p.stat().st_mtime) for p in (a, v)}
        a.unlink()
        v.unlink()
        rows = b.restore_list(self.rec["id"])
        self.assertEqual([(r["folder"], r["files"], r["own"]) for r in rows], [("Test Mac", 2, True)])
        b.restore(self.rec["id"], "Test Mac")
        st = b.wait_restore(60)
        self.assertEqual((st["status"], st["done"], st["already"], st["failed"]), ("done", 2, 0, 0), st)
        for p, (digest, mtime) in sums.items():
            self.assertEqual(sha(p), digest)
            self.assertEqual(int(p.stat().st_mtime * 1000), int(mtime * 1000), "the date comes back, to the millisecond")
        self.assertTrue(self.remote("Movies/clip.mp4").is_file(), "the copies on the drive stay")
        # Twice changes nothing.
        b.restore(self.rec["id"], "Test Mac")
        st = b.wait_restore(60)
        self.assertEqual((st["status"], st["done"], st["already"]), ("done", 0, 2), st)
        self.assertEqual(sorted(p.name for p in (self.home / "Movies").iterdir()), ["clip.mp4"])

    def test_a_different_file_in_the_way_is_never_overwritten(self):
        a = self.make_file("Pictures/a.jpg", MB, 1)
        b = self.backup()
        b.run()
        good = sha(a)
        self.make_file("Pictures/a.jpg", 2 * MB, 50)
        mine = sha(a)
        b.restore(self.rec["id"], "Test Mac")
        self.assertEqual(b.wait_restore(60)["done"], 1)
        self.assertEqual(sha(a), mine)
        self.assertEqual(sha(self.home / "Pictures" / "a (2).jpg"), good)
        b.restore(self.rec["id"], "Test Mac")
        self.assertEqual(b.wait_restore(60)["already"], 1, "the (2) copy counts as already here")

    def test_another_devices_folder_and_an_index_that_is_not_trusted(self):
        other = self.drive / M.ROOT / "Pixel 8"
        files = {"DCIM/Camera/v.mp4": b"video" * 1000, "Other/sd/x.bin": b"x" * 10,
                 "Library/LaunchAgents/evil.plist": b"<plist/>", "Pictures/.hidden/h.jpg": b"h",
                 "ok/../../../climb.txt": b"c"}
        entries = []
        for k, (rel, data) in enumerate(files.items()):
            stored = "/".join(M.safe_name(p) for p in rel.split("/") if p not in ("..",)) if ".." in rel else rel
            path = other / stored
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(data)
            entries.append({"remote": rel if ".." not in rel else stored, "size": len(data), "mtime": 1_700_000_000_000,
                            "sha256": __import__("hashlib").sha256(data).hexdigest(), "moved": "2026-12-01T00:00:00Z",
                            # a tampered index claims every file belongs somewhere dangerous
                            "source": str(self.home / "Library" / "LaunchAgents" / ("run-me-%d.plist" % k))})
        (other / M.INDEX).write_text(json.dumps({"app": "ARK Cleanup", "v": 1, "device": "Pixel 8", "files": entries}))
        b = self.backup()
        rows = b.restore_list(self.rec["id"])
        self.assertEqual([r["folder"] for r in rows], ["Test Mac", "Pixel 8"][-len(rows):])
        b.restore(self.rec["id"], "Pixel 8")
        st = b.wait_restore(60)
        self.assertEqual(st["status"], "done", st)
        self.assertTrue((self.home / "DCIM" / "Camera" / "v.mp4").is_file())
        self.assertTrue((self.home / M.RESTORED / "Other" / "sd" / "x.bin").is_file())
        self.assertTrue((self.home / M.RESTORED / "Library" / "LaunchAgents" / "evil.plist").is_file())
        self.assertTrue((self.home / M.RESTORED / "Pictures" / ".hidden" / "h.jpg").is_file())
        self.assertFalse((self.home / "Library").exists(), "nothing lands in the system's own folders")
        self.assertFalse((self.home.parent / "climb.txt").exists())

    def test_entries_that_point_out_of_the_folder_are_ignored_and_a_longer_copy_is_refused(self):
        import hashlib
        other = self.drive / M.ROOT / "Pixel 8"
        (other / "DCIM").mkdir(parents=True)
        secret = self.drive / "not-yours.txt"                   # on the drive, outside the ARK Cleanup folder
        secret.write_bytes(b"secret")
        (other / "DCIM" / "long.jpg").write_bytes(b"0123456789" * 100)
        (other / "DCIM" / "good.jpg").write_bytes(b"good")
        def entry(remote, data, size=None):
            return {"remote": remote, "size": len(data) if size is None else size, "mtime": 1_700_000_000_000,
                    "sha256": hashlib.sha256(data).hexdigest(), "moved": "2026-12-01T00:00:00Z", "source": "/sdcard/" + remote}
        entries = [entry("../../not-yours.txt", b"secret"), entry("/etc/hosts", b"x"), entry("DCIM//x.jpg", b"x"),
                   entry("DCIM/./y.jpg", b"y"), entry("DCIM/long.jpg", b"0123456789", size=10),
                   entry("DCIM/good.jpg", b"good"), {"remote": "DCIM/neg.jpg", "size": -1, "mtime": 1}]
        (other / M.INDEX).write_text(json.dumps({"app": "ARK Cleanup", "v": 1, "device": "Pixel 8", "files": entries}))
        b = self.backup()
        row = [r for r in b.restore_list(self.rec["id"]) if r["folder"] == "Pixel 8"][0]
        self.assertEqual(row["files"], 2, "only the two entries inside the folder count")
        b.restore(self.rec["id"], "Pixel 8")
        st = b.wait_restore(60)
        self.assertEqual((st["status"], st["done"], st["failed"]), ("done", 1, 1), st)
        self.assertEqual((self.home / "DCIM" / "good.jpg").read_bytes(), b"good")
        self.assertFalse((self.home / "DCIM" / "long.jpg").exists(), "a copy longer than the index says is not kept")
        self.assertEqual([p.name for p in (self.home / "DCIM").iterdir()], ["good.jpg"], "no part file is left behind")
        self.assertFalse(any(p.name == "not-yours.txt" for p in self.home.rglob("*")))

    def test_own_folder_with_a_tampered_source_does_not_leave_its_place(self):
        a = self.make_file("Pictures/a.jpg", MB, 1)
        b = self.backup()
        b.run()
        index = self.index()
        index["files"][0]["source"] = str(self.home / ".ssh" / "authorized_keys")
        (self.drive / M.ROOT / "Test Mac" / M.INDEX).write_text(json.dumps(index))
        a.unlink()
        b.restore(self.rec["id"], "Test Mac")
        self.assertEqual(b.wait_restore(60)["done"], 1)
        self.assertFalse((self.home / ".ssh").exists())
        self.assertTrue(a.is_file(), "it went to where its place on the drive says")

    def test_a_restore_cut_short_carries_on_from_its_part_file(self):
        v = self.make_file("Movies/clip.mp4", 3 * M.CHUNK + 5, 2)
        b = self.backup()
        b.run()
        digest = sha(v)
        data = v.read_bytes()
        v.unlink()
        part = self.home / "Movies" / M.part_name("clip.mp4")
        part.write_bytes(data[: M.CHUNK + 1000])                 # an earlier try got this far
        reads = []
        real = FolderDest.read

        def read(self_, rel, offset=0, chunk=M.CHUNK):
            if rel.endswith("clip.mp4"):
                reads.append(offset)
            return real(self_, rel, offset, chunk)
        with mock.patch.object(FolderDest, "read", read):
            b.restore(self.rec["id"], "Test Mac")
            st = b.wait_restore(60)
        self.assertEqual(st["done"], 1, st)
        self.assertEqual(reads, [M.CHUNK], "it carried on from the last whole chunk")
        self.assertEqual(sha(v), digest)
        self.assertFalse(part.exists())

    def test_not_enough_room_says_so_before_copying(self):
        a = self.make_file("Pictures/a.jpg", MB, 1)
        b = self.backup()
        b.run()
        a.unlink()
        with mock.patch.object(Bmod.shutil, "disk_usage", return_value=mock.Mock(free=10, total=100)):
            b.restore(self.rec["id"], "Test Mac")
            st = b.wait_restore(60)
        self.assertEqual(st["status"], "failed")
        self.assertFalse(a.exists())


class Cloud(BackupBase):
    """A cloud folder on this Mac, stood in for by a plain folder on the same disk."""

    def setUp(self):
        super().setUp()
        self.cloud = Path(self.tmp.name) / "OneDrive-Test"
        self.cloud.mkdir()
        self.crec = self.check(self.cloud, "cloud")

    def test_move_into_a_cloud_folder_waits_for_the_sync_app_to_free_the_space(self):
        a = self.make_file("Movies/a.mov", 2 * M.CHUNK + 9, 1)
        digest = sha(a)
        m = self.mover()
        cloned = []
        real = CloudDest.clone_from

        def clone(self_, source, rel):
            ok = real(self_, source, rel)
            cloned.append(ok)
            return ok
        with mock.patch.object(CloudDest, "clone_from", clone):
            plan, st = self.run_move(m, [self.item(a)], rec=dict(self.crec))
        self.assertIsNone(plan["eta"], "no speed test is written into a cloud folder")
        self.assertFalse(list(self.cloud.rglob(".ark-speedtest")))
        self.assertEqual(st["status"], "done", st)
        self.assertTrue(st["cloud"])
        self.assertFalse(a.exists())
        target = self.cloud / M.remote_path("Test Mac", "Movies/a.mov")
        self.assertEqual(sha(target), digest)
        self.assertEqual(st["freed"], 0, "nothing counts as freed until the sync app has made it online-only")
        self.assertEqual([f["path"] for f in m.releases.waiting()], [str(target)])
        if sys.platform == "darwin":
            self.assertEqual(cloned, [True], "on the same disk the copy is a clone")

    def test_space_counts_once_the_file_is_online_only(self):
        r = Releases(Path(self.tmp.name) / "release.json")
        f1, f2 = self.cloud / "one.bin", self.cloud / "two.bin"
        f1.write_bytes(b"1" * 100)
        f2.write_bytes(b"2" * 50)
        r.add(str(f1), 100)
        r.add(str(f2), 50)
        evicted = set()
        asked = []

        def uploaded(paths):
            return [p == str(f1) for p in paths]              # two.bin is still uploading

        def release(paths):
            asked.extend(paths)
            evicted.update(paths)
            return [True] * len(paths)
        with mock.patch.object(Mmod, "is_placeholder", lambda st: any(os.path.samestat(st, os.lstat(p)) for p in evicted)):
            out = r.work(uploaded, release)
            self.assertEqual(asked, [str(f1)], "a file still uploading is left alone")
            self.assertEqual((out["freed"], out["waiting"], out["total"]), (100, 1, 100))
            out = r.work(lambda paths: [True] * len(paths), release)
            self.assertEqual((out["freed"], out["waiting"], out["total"]), (50, 0, 150))

    def test_backup_into_a_cloud_folder_then_make_room(self):
        a = self.make_file("Pictures/a.jpg", MB, 1)
        b = self.backup()
        b._save(driveId=self.crec["id"])
        self.assertEqual(b.conditions(self.crec)["local"], True, "the sync app does the network part")
        self.assertEqual(b.run()["copied"], 1)
        self.assertTrue(a.is_file())
        self.assertEqual(b.make_room(everything=True)["removed"], 1)
        self.assertEqual(len(b.mover.releases.waiting()), 1)

    def test_a_phones_folder_is_used_when_it_is_there(self):
        from ark_cleanup.drives import cloud_base
        self.assertEqual(cloud_base(str(self.cloud)), str(self.cloud))
        (self.cloud / "Apps" / M.ROOT).mkdir(parents=True)
        self.assertEqual(cloud_base(str(self.cloud)), str(self.cloud / "Apps"))

    def test_cloud_folders_are_found_not_typed(self):
        from ark_cleanup.drives import cloud_folders
        home = Path(self.tmp.name) / "h"
        for name in ("OneDrive-Personal", "Dropbox", "GoogleDrive-me@example.com/My Drive", "Unknown-Thing", ".hidden"):
            (home / "Library" / "CloudStorage" / name).mkdir(parents=True)
        (home / "Library" / "Mobile Documents" / "com~apple~CloudDocs").mkdir(parents=True)
        found = {c["label"]: c for c in cloud_folders(home)}
        self.assertEqual(sorted(found), ["Dropbox", "Google Drive (me@example.com)", "OneDrive", "iCloud Drive"])
        self.assertTrue(found["Google Drive (me@example.com)"]["path"].endswith("My Drive"))
        self.assertTrue(all(c["kind"] == "cloud" for c in found.values()))


class OwnFolders(BackupBase):
    """SPEC.md "Folders of your own": any folder the person adds, each going to a folder on the drive they name."""

    def drive_file(self, below: str) -> Path:
        return self.drive / M.ROOT / "Test Mac" / below

    def refused(self, b: Backup, changes: dict) -> str:
        before = b.settings()
        with self.assertRaises(Bmod.MoveError) as cm:
            b.configure(changes)
        self.assertEqual(b.settings(), before, "a refusal saves nothing")
        return cm.exception.reason

    def test_an_added_folder_goes_to_the_folder_named_for_it(self):
        a = self.make_file("Projects/client-x/a.jpg", 2 * MB, 1)
        v = self.make_file("Projects/client-x/2026/b.mp4", 3 * MB, 2)
        p = self.make_file("Pictures/p.jpg", MB, 3)
        b = self.backup()
        st = b.configure({"add": {"path": str(self.home / "Projects/client-x"), "target": " Work / Client X/ "}})
        self.assertEqual([(x["shown"], x["target"], x["on"], x["here"]) for x in st["added"]],
                         [("~/Projects/client-x", "Work/Client X", True, True)])
        self.assertEqual(st["deviceFolder"], "Test Mac")
        out = b.run()
        self.assertEqual((out["copied"], out["failed"]), (3, 0), out)
        self.assertEqual(sha(self.drive_file("Work/Client X/a.jpg")), sha(a))
        self.assertEqual(sha(self.drive_file("Work/Client X/2026/b.mp4")), sha(v))
        self.assertEqual(sha(self.drive_file("Pictures/p.jpg")), sha(p), "the usual folders keep their place")
        self.assertFalse(self.drive_file("Projects").exists())
        self.assertTrue(a.is_file() and v.is_file(), "the originals stay")
        self.assertEqual(sorted(e["remote"] for e in self.index()["files"]),
                         ["Pictures/p.jpg", "Work/Client X/2026/b.mp4", "Work/Client X/a.jpg"])

    def test_the_innermost_ticked_folder_decides_and_an_unticked_one_falls_back(self):
        self.make_file("Pictures/Holidays/x.jpg", MB, 1)
        self.make_file("Pictures/y.jpg", MB, 2)
        b = self.backup()
        b.configure({"add": {"path": str(self.home / "Pictures/Holidays"), "target": "Holidays 2026"}})
        self.assertEqual(b.run()["copied"], 2)
        self.assertTrue(self.drive_file("Holidays 2026/x.jpg").is_file())
        self.assertTrue(self.drive_file("Pictures/y.jpg").is_file())
        b.configure({"folders": [str(self.home / "Pictures"), str(self.home / "Movies")]})     # Holidays unticked
        self.assertEqual([x["on"] for x in b.status()["added"]], [False], "an unticked folder stays in the list")
        self.make_file("Pictures/Holidays/z.jpg", MB, 3)
        self.skew += M.AUTO_EVERY
        self.assertEqual(b.run()["copied"], 1)
        self.assertTrue(self.drive_file("Pictures/Holidays/z.jpg").is_file(), "backed up with Pictures, as before")

    def test_folders_that_cannot_be_added(self):
        b = self.backup()
        (self.home / "Library" / "Caches").mkdir(parents=True)
        (self.home / ".secret").mkdir()
        (self.home / "Pictures" / "Old.photoslibrary" / "originals").mkdir(parents=True)
        (self.home / "Real").mkdir()
        os.symlink(str(self.home / "Real"), str(self.home / "Link"))

        def why(path):
            return self.refused(b, {"add": {"path": str(path), "target": "X"}})

        self.assertEqual(why(self.home / "nope"), "That folder is not on this Mac any more.")
        self.assertEqual(why(self.home / "Pictures"), "That folder is already in the list.")
        self.assertEqual(why(self.home), "That folder holds too much to back up as one. Choose a folder inside it.")
        self.assertEqual(why(self.home.parent), "That folder holds too much to back up as one. Choose a folder inside it.")
        self.assertEqual(why("/"), "That folder holds too much to back up as one. Choose a folder inside it.")
        self.assertEqual(why(self.home / "Library" / "Caches"), "ARK Cleanup does not back up the folders of macOS or of your apps.")
        if os.path.isdir("/usr/share"):
            self.assertEqual(why("/usr/share"), "ARK Cleanup does not back up the folders of macOS or of your apps.")
        hidden = "ARK Cleanup does not back up hidden folders, links or app packages."
        self.assertEqual(why(self.home / ".secret"), hidden)
        self.assertEqual(why(self.home / "Pictures" / "Old.photoslibrary" / "originals"), hidden)
        self.assertEqual(why(self.home / "Link"), hidden)
        (self.drive / "inside").mkdir()
        with mock.patch.object(Bmod, "SYSTEM_DIRS", ()):        # the temp folder is under /var, which macOS owns
            self.assertEqual(why(self.drive), "That folder is on Test drive, where the backup goes.")
            self.assertEqual(why(self.drive / "inside"), "That folder is on Test drive, where the backup goes.")
        b.configure({"add": {"path": str(self.home / "Real"), "target": "Real"}})
        self.assertEqual(why(self.home / "Real"), "That folder is already in the list.")

    def test_names_on_the_drive_that_cannot_be_used(self):
        b = self.backup()
        for n in ("A", "B"):
            (self.home / n).mkdir()
        b.configure({"add": {"path": str(self.home / "A"), "target": "Work"}})

        def why(target):
            return self.refused(b, {"add": {"path": str(self.home / "B"), "target": target}})

        self.assertEqual(why("  /  "), "Type the name of a folder on Test drive.")
        bad = 'Use names without \\ : * ? " < > | that do not start or end with a dot.'
        for t in (".hidden", "a/.b", "dot.", "a:b", "x\\y", "q?", "a\tb", "x" * 121):
            self.assertEqual(why(t), bad, t)
        self.assertEqual(why("Stuff/ark cleanup"), "ARK Cleanup is the name of its own folder there. Choose another name.")
        self.assertEqual(why("work"), "~/A already goes to Work. Choose another name.")
        self.assertEqual(why("Pictures"), "~/Pictures already goes to Pictures. Choose another name.")
        self.assertEqual(self.refused(b, {"retarget": {"path": str(self.home / "B"), "target": "Z"}}),
                         "that folder is not one you added")
        b.configure({"add": {"path": str(self.home / "B"), "target": "Work/B"}})       # inside another's: allowed
        b.configure({"retarget": {"path": str(self.home / "A"), "target": "Work"}})    # its own name again: allowed

    def test_the_name_offered_first(self):
        outside = self.drive.parent / "Elsewhere"
        for p in (self.home / "Projects" / "client: x", outside / "Scans", outside / "ARK Cleanup"):
            p.mkdir(parents=True)
        self.assertEqual(Bmod.default_target(str(self.home / "Projects" / "client: x"), self.home), "Projects/client_ x")
        self.assertEqual(Bmod.default_target(str(outside / "Scans"), self.home), "Scans", "outside home: its own name")
        self.assertEqual(Bmod.default_target(str(outside / "ARK Cleanup"), self.home), "", "nothing usable: the person types one")

    def test_another_folder_on_the_drive_keeps_what_is_there(self):
        a = self.make_file("Projects/a.jpg", MB, 1)
        b = self.backup()
        b.configure({"add": {"path": str(self.home / "Projects"), "target": "P1"}})
        self.assertEqual(b.run()["copied"], 1)
        b.configure({"retarget": {"path": str(self.home / "Projects"), "target": "P2"}})
        n = self.make_file("Projects/n.jpg", MB, 2)
        self.skew += M.AUTO_EVERY
        self.assertEqual(b.run()["copied"], 1, "what is already on the drive is not copied again")
        self.assertEqual(sha(self.drive_file("P1/a.jpg")), sha(a))
        self.assertEqual(sha(self.drive_file("P2/n.jpg")), sha(n))
        self.assertFalse(self.drive_file("P2/a.jpg").exists())

    def test_make_room_and_removing_the_folder(self):
        a = self.make_file("Projects/a.jpg", MB, 1)
        k = self.make_file("Scans/k.jpg", MB, 2)
        b = self.backup()
        b.configure({"add": {"path": str(self.home / "Projects"), "target": "Work"}})
        b.configure({"add": {"path": str(self.home / "Scans"), "target": "Paper"}})
        self.assertEqual(b.run()["copied"], 2)
        st = b.configure({"remove": str(self.home / "Scans")})
        self.assertEqual([x["target"] for x in st["added"]], ["Work"])
        self.assertNotIn(str(self.home / "Scans"), st["folders"])
        made = b.make_room(everything=True)
        self.assertEqual(made["removed"], 1, made)
        self.assertFalse(a.exists(), "a file of an added folder is made room for like any other")
        self.assertTrue(k.is_file(), "a folder no longer backed up is never touched by Make room")
        self.assertTrue(self.drive_file("Paper/k.jpg").is_file(), "its copies on the drive stay")

    def test_bring_everything_back_puts_each_file_where_it_was(self):
        inside = self.make_file("Projects/client-x/a.jpg", MB, 1)
        outside = self.drive.parent / "Elsewhere" / "Scans"
        outside.mkdir(parents=True)
        (outside / "s.jpg").write_bytes(os.urandom(MB))
        want = {"in": sha(inside), "out": sha(outside / "s.jpg")}
        b = self.backup()
        b.configure({"add": {"path": str(self.home / "Projects/client-x"), "target": "Client X"}})
        with mock.patch.object(Bmod, "SYSTEM_DIRS", ()):
            b.configure({"add": {"path": str(outside), "target": "Scans"}})
        self.assertEqual(b.run()["copied"], 2)
        inside.unlink()
        (outside / "s.jpg").unlink()
        b.restore(self.rec["id"], "Test Mac")
        st = b.wait_restore(60)
        self.assertEqual((st["status"], st["done"]), ("done", 2), st)
        self.assertEqual(sha(inside), want["in"], "in the home folder: back where it was, not in ~/Client X")
        self.assertFalse((self.home / "Client X").exists())
        self.assertEqual(sha(self.home / "Scans" / "s.jpg"), want["out"],
                         "outside the home folder: below home, at its folder on the drive")
        self.assertFalse((outside / "s.jpg").exists(), "a restore never writes outside the home folder")

    def test_unsound_settings_are_dropped(self):
        b = self.backup()
        s = json.loads(b.path.read_text())
        s["added"] = [{"path": "relative/x", "target": "X"}, {"path": "/abs/y", "target": "../up"},
                      {"path": "/abs/z", "target": "Z"}, {"path": "/abs/z", "target": "Z2"}, "junk"]
        b.path.write_text(json.dumps(s))
        self.assertEqual(b.settings()["added"], [{"path": "/abs/z", "target": "Z"}])


class Agent(BackupBase):
    def test_the_launch_agent_is_written_but_never_loaded_for_a_scratch_home(self):
        calls = []
        path = Bmod.install_agent(self.home, launchctl=calls.append)
        if sys.platform != "darwin":
            self.assertIsNone(path)
            return
        with open(path, "rb") as fh:
            plist = plistlib.load(fh)
        self.assertEqual(plist["Label"], "co.immanuel.arkcleanup.backup")
        self.assertEqual(plist["StartInterval"], M.AUTO_EVERY)
        self.assertTrue(plist["StartOnMount"] and plist["RunAtLoad"])
        self.assertEqual(plist["ProcessType"], "Background")
        self.assertEqual(calls, [], "launchd is only told for the real home folder")
        Bmod.remove_agent(self.home, launchctl=calls.append)
        self.assertFalse(path.exists())
        self.assertEqual(calls, [])

    def test_an_app_opened_from_its_disk_image_does_not_turn_it_on(self):
        b = Backup(self.home, device="Test Mac", power=lambda: dict(self.power), agent=True)
        b._save(driveId=self.rec["id"])
        ro = mock.Mock(f_flag=os.ST_RDONLY)
        with mock.patch.object(Bmod.sys, "frozen", True, create=True), \
                mock.patch.object(Bmod.sys, "executable", "/Volumes/ARK Cleanup/ARK Cleanup.app/Contents/MacOS/ARKCleanup"), \
                mock.patch.object(Bmod.os, "statvfs", lambda p: ro):
            with self.assertRaises(Bmod.MoveError) as cm:
                b.configure({"on": True})
            self.assertIn("Applications folder", cm.exception.reason)
        self.assertFalse(b.settings()["on"])
        self.assertFalse(Bmod.agent_path(self.home).exists(), "no agent that would point into the disk image")
        moved = "/private/var/folders/x/AppTranslocation/1234/d/ARK Cleanup.app/Contents/MacOS/ARKCleanup"
        with mock.patch.object(Bmod.sys, "frozen", True, create=True), mock.patch.object(Bmod.sys, "executable", moved), \
                mock.patch.object(Bmod.os, "statvfs", lambda p: mock.Mock(f_flag=0)):
            self.assertTrue(Bmod.agent_location_problem())
        with mock.patch.object(Bmod.sys, "frozen", True, create=True), \
                mock.patch.object(Bmod.sys, "executable", "/Applications/ARK Cleanup.app/Contents/MacOS/ARKCleanup"), \
                mock.patch.object(Bmod.os, "statvfs", lambda p: mock.Mock(f_flag=0)):
            self.assertEqual(Bmod.agent_location_problem(), "")
            st = b.configure({"on": True})
            self.assertTrue(st["on"])
            with open(Bmod.agent_path(self.home), "rb") as fh:
                plist = plistlib.load(fh)
            self.assertEqual(plist["ProgramArguments"], ["/Applications/ARK Cleanup.app/Contents/MacOS/ARKCleanup", "--backup"])
            self.assertNotIn("WorkingDirectory", plist, "the app carries its code inside it")

    def test_at_start_an_agent_whose_program_is_gone_is_pointed_at_this_copy(self):
        b = Backup(self.home, device="Test Mac", power=lambda: dict(self.power), agent=True)
        self.assertFalse(b.ensure_agent(), "off: nothing to do")
        b._save(driveId=self.rec["id"], on=True)
        self.assertTrue(b.ensure_agent(), "on but missing: written")
        path = Bmod.agent_path(self.home)
        with open(path, "rb") as fh:
            plist = plistlib.load(fh)
        self.assertEqual(plist["ProgramArguments"], Bmod.agent_command())
        self.assertFalse(b.ensure_agent(), "already right: left alone")
        plist["ProgramArguments"] = ["/Volumes/Gone/ARK Cleanup.app/Contents/MacOS/ARKCleanup", "--backup"]
        with open(path, "wb") as fh:
            plistlib.dump(plist, fh)
        self.assertTrue(b.ensure_agent(), "its program is gone (an ejected disk image): pointed at this copy")
        with open(path, "rb") as fh:
            self.assertEqual(plistlib.load(fh)["ProgramArguments"], Bmod.agent_command())
        plist["ProgramArguments"] = ["/bin/sh", "--backup"]          # another copy that still exists
        with open(path, "wb") as fh:
            plistlib.dump(plist, fh)
        self.assertFalse(b.ensure_agent(), "another working copy is left alone")

    def test_from_a_source_checkout_the_agent_starts_in_the_package_folder(self):
        import subprocess
        path = Bmod.install_agent(self.home, launchctl=lambda args: None)
        if path is None:
            return
        with open(path, "rb") as fh:
            plist = plistlib.load(fh)
        self.assertEqual(plist["ProgramArguments"], [sys.executable, "-m", "ark_cleanup.backup"])
        self.assertEqual(plist["WorkingDirectory"], str(Path(Bmod.__file__).resolve().parents[1]))
        # What launchd will do: run that command from that folder, with no PYTHONPATH.
        env = {k: v for k, v in os.environ.items() if k != "PYTHONPATH"}
        r = subprocess.run(plist["ProgramArguments"][:1] + ["-c", "import ark_cleanup.backup"], cwd=plist["WorkingDirectory"],
                           env=env, capture_output=True, text=True, timeout=60)
        self.assertEqual(r.returncode, 0, r.stderr)

    def test_turning_it_on_needs_a_drive(self):
        b = Backup(self.home, device="Test Mac", power=lambda: dict(self.power), agent=False)
        with self.assertRaises(Bmod.MoveError):
            b.configure({"on": True})
        st = b.configure({"driveId": self.rec["id"], "on": True, "room": "age", "onBattery": True})
        self.assertEqual((st["on"], st["room"], st["onBattery"], st["drive"]["label"]), (True, "age", True, "Test drive"))
        self.assertEqual(st["shown"], ["~/Pictures", "~/Movies"])

    def test_the_agents_entry_point_runs_one_quiet_run(self):
        self.make_file("Pictures/a.jpg", MB, 1)
        os.utime(self.home / "Pictures" / "a.jpg", (time.time() - 600, time.time() - 600))
        b = self.backup()
        from ark_cleanup.drives import device_name
        # Backup's default for power= was bound when the class was made, so stand in for the readings it calls.
        with mock.patch.object(Bmod, "read_battery", lambda: (80, True)):
            self.assertEqual(Bmod.main([], self.home), 0)
        self.assertEqual(len(self.index(device_name())["files"]), 1)


class Lock(unittest.TestCase):
    def test_one_at_a_time_and_asking_to_step_aside(self):
        import tempfile
        with tempfile.TemporaryDirectory() as tmp:
            a, b = WorkLock(Path(tmp)), WorkLock(Path(tmp))
            self.assertTrue(a.acquire())
            self.assertTrue(b.held_elsewhere())
            self.assertFalse(b.acquire())
            self.assertFalse(a.asked())
            t = threading.Thread(target=lambda: b.acquire(wait=5, ask=True))
            t.start()
            deadline = time.time() + 3
            while not a.asked() and time.time() < deadline:
                time.sleep(0.05)
            self.assertTrue(a.asked(), "the running job is asked to step aside")
            a.release()
            t.join(5)
            self.assertIsNotNone(b.fd)
            self.assertFalse(a.asked(), "the request is withdrawn once the lock changed hands")
            b.release()


class Beyond(unittest.TestCase):
    """Servers beyond home, against the test drive's FTP (self-made certificate), with the name lookup stood in
    for: the rig is on 127.0.0.1, and these tests tell FtpDest it is not at home."""

    def setUp(self):
        if not rig_up():
            self.skipTest("the test drive is not running (move-spec/test-drive/rig.sh up)")
        self.away = mock.patch.object(FtpDest, "is_home", staticmethod(lambda host, port=0: False))
        self.away.start()
        self.addCleanup(self.away.stop)

    def dest(self, **kw) -> FtpDest:
        return FtpDest(RIG[0], RIG[1], RIG[2], RIG[3], "/drive", **kw)

    def test_a_drive_not_marked_beyond_never_leaves_home(self):
        with self.assertRaises(NotHome):
            self.dest().connect()

    def test_unchecked_certificate_asks_then_the_pin_passes_and_another_is_refused(self):
        with self.assertRaises(AskCert) as ctx:
            self.dest(beyond=True).connect()
        pin = ctx.exception.fingerprint
        self.assertEqual(len(pin), 64)
        d = self.dest(beyond=True, pin=pin)
        d.connect()
        try:
            self.assertEqual((d.trust, d.tls), ("ok", True))
            d.makedirs("ARK Cleanup")
            d.write_text("ARK Cleanup/.beyond-test", "hello")           # an encrypted data connection works
            self.assertEqual(d.read_text("ARK Cleanup/.beyond-test"), "hello")
            d.delete("ARK Cleanup/.beyond-test")
            self.assertEqual(d.describe()["pin"], pin)
        finally:
            d.close()
        with self.assertRaises(CertChanged):
            self.dest(beyond=True, pin="00" * 32).connect()

    def test_plain_ftp_beyond_home_asks_first(self):
        with self.assertRaises(AskPlain):
            self.dest(beyond=True, tls=False).connect()
        d = self.dest(beyond=True, tls=False, plain_ok=True)
        d.connect()
        try:
            self.assertEqual((d.trust, d.tls), ("plain", False))
        finally:
            d.close()

    def test_a_server_that_was_encrypted_is_never_used_plain(self):
        d = self.dest(beyond=True, tls=True, plain_ok=True, pin="00" * 32)
        with self.assertRaises(CertChanged):
            d.connect()


if __name__ == "__main__":
    unittest.main()


# ---------------------------------------------------------------------------------------------- the third round
# move-spec/SPEC.md "A backup a family can live with": one plain answer, everyone on the drive, a drive that explains
# itself, Check my backup, and the room that is left.

class Family(BackupBase):
    def backed_up(self, names):
        files = [self.make_file("Pictures/" + n, MB, i) for i, n in enumerate(names)]
        b = self.backup()
        self.assertEqual(b.run()["copied"], len(names))
        return b, files

    def status_file(self, device: str = "Test Mac") -> Path:
        return self.drive / M.ROOT / M.device_folder(device) / M.STATUS

    def spoil(self, rel: str) -> bytes:
        """One byte goes bad on the drive: the same length, other content."""
        copy = self.remote(rel)
        data = bytearray(copy.read_bytes())
        data[len(data) // 2] ^= 0xFF
        copy.write_bytes(bytes(data))
        return bytes(data)

    # -- the drive explains itself
    def test_the_drive_explains_itself(self):
        readme = self.drive / M.ROOT / M.README
        self.assertEqual(readme.read_bytes(), M.readme_text().encode("ascii"), "written when the drive is first checked")
        b, _files = self.backed_up(["a.jpg"])
        before = readme.stat().st_mtime_ns
        self.skew += M.AUTO_EVERY
        b.run()
        self.assertEqual(readme.stat().st_mtime_ns, before, "it is not written again while it says the same")

        noted = M.readme_text().encode("ascii") + b"Granny: the blue drive is the backup, the red one is the spare.\r\n"
        readme.write_bytes(noted)
        self.skew += M.AUTO_EVERY
        b.run()
        self.assertEqual(readme.read_bytes(), noted, "notes the family added to it are kept")

        older = (M.README_FIRST + "\r\nAn older text of the app's own.\r\n").encode("ascii")
        readme.write_bytes(older)
        self.skew += M.AUTO_EVERY
        b.run()
        self.assertEqual(readme.read_bytes(), older, "a text no version of the app wrote is left alone")
        self.skew += M.AUTO_EVERY
        with mock.patch.object(M, "README_OLD", (hashlib.sha256(older).hexdigest(),)):
            b.run()
        self.assertEqual(readme.read_bytes(), M.readme_text().encode("ascii"), "exactly a text an earlier version wrote: renewed")

        readme.write_text("Granny's notes about this disk.\n")
        self.skew += M.AUTO_EVERY
        b.run()
        self.assertEqual(readme.read_text(), "Granny's notes about this disk.\n", "someone's own file is left alone")

        readme.unlink()
        self.skew += M.AUTO_EVERY
        b.run()
        self.assertTrue(readme.is_file(), "a drive without one gets it back at the next run")

    def test_a_link_where_the_read_me_goes_is_never_written_through(self):
        target = self.home / "victim.txt"
        target.write_text("mine")
        readme = self.drive / M.ROOT / M.README
        readme.unlink()
        os.symlink(target, readme)
        b, _files = self.backed_up(["a.jpg"])
        self.assertEqual(target.read_text(), "mine")
        self.assertEqual(b.run(force=True)["failed"], 0, "and the run does not mind")

    # -- this device's status, and everyone on the drive
    def test_a_run_leaves_this_devices_status_and_reads_the_others(self):
        b, _files = self.backed_up(["a.jpg", "b.jpg"])
        mine = json.loads(self.status_file().read_text())
        self.assertEqual((mine["app"], mine["v"], mine["device"], mine["system"]), ("ARK Cleanup", 1, "Test Mac", "macOS"))
        self.assertEqual((mine["files"], mine["bytes"], mine["recent"]), (2, 2 * MB, 2 * MB))
        self.assertEqual(M.iso_seconds(mine["lastOk"]), b.settings()["lastOk"])
        self.assertTrue(M.iso_seconds(mine["written"]) > 0)

        now = int(time.time() + self.skew)
        root = self.drive / M.ROOT
        for folder, status in (
                ("Pixel 8", {"app": "ARK Cleanup", "v": 1, "device": "Pixel 8", "system": "Android", "files": 4212,
                             "bytes": 38 * 10 ** 9, "recent": 3 * 10 ** 9, "lastOk": Bmod.iso_of(now - 3600)}),
                ("Home PC", {"app": "ARK Cleanup", "v": 1, "device": "HOME-PC", "system": "Windows", "files": 880,
                             "bytes": 9 * 10 ** 9, "recent": 0, "lastOk": Bmod.iso_of(now - 23 * DAY)}),
                ("Old phone", None), ("Liar", "[" * 5000), ("Huge", " " * (M.STATUS_MAX_BYTES + 1)),
                ("Script", {"device": "<img src=x onerror=alert(1)>", "files": "many", "lastOk": "soon"})):
            (root / folder).mkdir()
            if status is not None:
                (root / folder / M.STATUS).write_text(status if isinstance(status, str) else json.dumps(status))
        (root / ".hidden").mkdir()
        self.skew += M.AUTO_EVERY
        b.run()
        st = b.status()
        rows = {r["folder"]: r for r in st["family"]}
        self.assertEqual(st["family"][0]["folder"], "Test Mac", "this Mac's own row comes first")
        self.assertEqual(sorted(rows), ["Home PC", "Huge", "Liar", "Old phone", "Pixel 8", "Script", "Test Mac"])
        self.assertTrue(rows["Test Mac"]["own"] and rows["Test Mac"]["line"].startswith("Test Mac (this Mac) · 2 files · "))
        self.assertIn(" · safe as of today at ", rows["Test Mac"]["line"])
        self.assertEqual((rows["Pixel 8"]["files"], rows["Pixel 8"]["late"], rows["Pixel 8"]["system"]), (4212, False, "Android"))
        self.assertTrue(rows["Home PC"]["late"])
        self.assertTrue(rows["Home PC"]["line"].endswith(" · not backed up for 23 days"), rows["Home PC"]["line"])
        for name in ("Old phone", "Liar", "Huge"):
            self.assertEqual((rows[name]["device"], rows[name]["files"], rows[name]["lastOk"]), (name, -1, 0), name)
            self.assertEqual(rows[name]["line"], name + " · no backup date yet")
        self.assertEqual(rows["Script"]["device"], "<img src=x onerror=alert(1)>", "kept as text; the screen must show it as text")
        self.assertEqual((rows["Script"]["files"], rows["Script"]["lastOk"]), (-1, 0))
        self.assertEqual(st["familyAt"], b.settings()["lastOk"])
        self.assertFalse(list(self.drive.rglob("*" + M.PART_SUFFIX)))

    def test_everyone_on_the_drive_belongs_to_that_drive_only(self):
        b, _files = self.backed_up(["a.jpg"])
        self.assertEqual(len(b.status()["family"]), 1)
        second = Path(self.tmp.name) / "second"
        second.mkdir()
        rec2 = self.check(second)
        b.configure({"driveId": rec2["id"]})
        st = b.status()
        self.assertEqual((st["family"], st["familyAt"], st["runway"]["text"]), ([], 0, ""), "nothing is known of the new drive yet")
        self.assertGreater(st["since"], 0)

    def test_an_idle_run_leaves_the_drive_untouched_and_a_day_later_says_it_is_still_safe(self):
        b, _files = self.backed_up(["a.jpg"])
        first = json.loads(self.status_file().read_text())
        before = {p: p.stat().st_mtime_ns for p in self.drive.rglob("*") if p.is_file()}
        self.skew += M.AUTO_EVERY
        self.assertEqual(b.run()["copied"], 0)
        self.assertEqual(before, {p: p.stat().st_mtime_ns for p in self.drive.rglob("*") if p.is_file()})
        self.skew += DAY
        self.assertEqual(b.run()["copied"], 0)
        later = json.loads(self.status_file().read_text())
        self.assertGreaterEqual(M.iso_seconds(later["lastOk"]) - M.iso_seconds(first["lastOk"]), DAY)
        self.assertEqual((later["files"], later["bytes"]), (first["files"], first["bytes"]))

    def test_room_on_the_drive(self):
        b, _files = self.backed_up(["a.jpg"])
        st = b.status()
        self.assertGreaterEqual(st["runway"]["days"], 0, "a folder says how much room it has, and a file was just made")
        self.assertTrue(st["runway"]["text"].startswith("Test drive "), st["runway"])
        note = Bmod.read_json(b.dir / "family.json", {})
        note["free"] = MB // 4                                          # a quarter of what the last 90 days added
        Bmod.write_json(b.dir / "family.json", note)
        self.assertEqual(b.status()["runway"], M.runway(MB // 4, MB, "Test drive"))
        self.assertEqual(b.status()["runway"]["text"], "Test drive is filling up: room for about 3 more weeks of new files.")
        self.assertTrue(b.status()["runway"]["tight"])
        note["free"] = -1                                               # a drive that does not say (FTP, a cloud folder)
        Bmod.write_json(b.dir / "family.json", note)
        self.assertEqual(b.status()["runway"]["text"], "")

    def test_a_bigger_drive_carries_on_where_the_old_one_stopped(self):
        import shutil
        b, _files = self.backed_up(["a.jpg", "b.jpg"])
        bigger = Path(self.tmp.name) / "bigger"
        bigger.mkdir()
        shutil.copytree(self.drive / M.ROOT, bigger / M.ROOT)          # what the Read me tells people to do
        rec2 = self.check(bigger)
        self.assertEqual(rec2["id"], self.rec["id"], "the marker came along, so it is the same drive to the app")
        self.assertEqual(rec2["path"], str(bigger))
        self.make_file("Pictures/new.jpg", MB, 9)
        self.skew += M.AUTO_EVERY
        out = b.run()
        self.assertEqual((out["copied"], out["failed"]), (1, 0), "only what is new is copied")
        self.assertTrue((bigger / M.ROOT / "Test Mac" / "Pictures" / "new.jpg").is_file())
        self.assertFalse((self.drive / M.ROOT / "Test Mac" / "Pictures" / "new.jpg").exists())

    # -- is everything safe?
    def test_the_one_plain_answer(self):
        self.make_file("Pictures/a.jpg", MB, 1)
        b = Backup(self.home, device="Test Mac", power=lambda: dict(self.power),
                   clock=lambda: time.time() + self.skew, agent=False)
        st = b.status()
        self.assertEqual((st["health"], st["headline"], st["button"]), ("off", "Not backed up yet", "Set up backup"))

        b.configure({"driveId": self.rec["id"], "on": True})
        st = b.status()
        self.assertEqual((st["health"], st["headline"]), ("first", "The first backup is not finished yet"))
        self.assertEqual(b.run()["copied"], 1)
        st = b.status()
        self.assertEqual((st["health"], st["headline"]), ("safe", "Everything is safe"))
        self.assertTrue(st["sentence"].startswith("1 file is on Test drive. Last backed up today at "), st["sentence"])

        self.power = dict(ON_BATTERY)
        self.make_file("Pictures/b.jpg", MB, 2)
        self.skew += M.AUTO_EVERY
        b.run()
        st = b.status()
        self.assertEqual((st["health"], st["sentence"].split(".")[0]), ("waiting", "Waiting for the charger"))
        self.assertTrue(st["headline"].startswith("Safe as of today at "), st["headline"])

        self.skew += 8 * DAY                                            # a week on battery, away from home
        b.run()
        st = b.status()
        self.assertEqual((st["health"], st["days"], st["button"]), ("late", 8, "Back up now"))
        self.assertEqual(st["headline"], "Not backed up for 8 days")
        self.assertEqual(st["sentence"], "Waiting for the charger. Anything new since then is only on this Mac.")

        self.power = dict(ON_POWER)
        self.assertEqual(b.run()["copied"], 1)
        self.assertEqual(b.status()["health"], "safe")

    def test_a_drive_that_stays_away_is_said_plainly(self):
        import shutil
        b, _files = self.backed_up(["a.jpg"])
        shutil.rmtree(self.drive)
        self.skew += 9 * DAY
        self.assertEqual(b.run()["wait"], "wait_drive")
        st = b.status()
        self.assertEqual((st["health"], st["headline"]), ("late", "Not backed up for 9 days"))
        self.assertEqual(st["sentence"], "Waiting for Test drive. Check that it is plugged in and switched on. "
                                         "Anything new since then is only on this Mac.")

    def test_photos_only_with_a_folder_of_papers_is_pointed_out(self):
        (self.home / "Documents").mkdir()
        b = self.backup()
        self.assertFalse(b.status()["mixed"])
        b.configure({"folders": [str(self.home / "Pictures"), str(self.home / "Documents")]})
        self.assertTrue(b.status()["mixed"], "papers in Documents are not being copied: the screen says so")
        b.configure({"kinds": "all"})
        self.assertFalse(b.status()["mixed"])

    # -- check my backup
    def test_check_my_backup_reads_copies_back_and_leaves_fresh_ones_alone(self):
        b, _files = self.backed_up(["a.jpg", "b.jpg", "c.jpg"])
        out = b.check_now()
        self.assertEqual((out["checked"], out["text"]), (0, "Every copy on Test drive was checked in the last 30 days."))
        self.skew += 31 * DAY
        out = b.check_now()
        self.assertEqual((out["checked"], out["damaged"], out["lost"]), (3, 0, 0))
        self.assertEqual(out["text"], "Checked 3 copies on Test drive. All of them are intact.")
        now = int(time.time() + self.skew)
        self.assertTrue(all(abs(M.iso_seconds(e["checked"]) - now) < 60 for e in self.index()["files"]))
        self.assertEqual(b.settings()["checkedAt"] // 60, now // 60)
        self.assertEqual(b.check_now()["checked"], 0, "found right just now: left alone for 30 days")
        self.assertEqual(b.status()["health"], "late", "(the clock ran a month on without a backup)")

    def test_a_helping_at_a_time(self):
        b, _files = self.backed_up(["a.jpg", "b.jpg", "c.jpg", "d.jpg"])
        self.skew += 31 * DAY
        self.assertEqual(b.check_now(max_files=3)["checked"], 3)
        self.assertEqual(b.check_now(max_files=3)["checked"], 1, "the next helping takes what is left")
        self.skew += 31 * DAY
        self.assertEqual(b.check_now(max_bytes=MB + 1)["checked"], 2, "the copy that crosses the line is included")

    def test_a_damaged_copy_is_put_aside_and_copied_again(self):
        b, (a, c) = self.backed_up(["a.jpg", "c.jpg"])
        bad = self.spoil("Pictures/a.jpg")
        self.skew += 31 * DAY
        out = b.check_now()
        self.assertEqual((out["checked"], out["damaged"], out["lost"]), (2, 1, 0))
        self.assertEqual(out["text"], "Checked 2 copies on Test drive. 1 could not be read back correctly.")
        folder = self.remote("Pictures/a.jpg").parent
        self.assertFalse((folder / "a.jpg").exists(), "out of the way of the good copy to come")
        self.assertEqual((folder / "a (damaged).jpg").read_bytes(), bad, "kept, not deleted")
        self.assertEqual([e["remote"] for e in self.index()["files"]], ["Pictures/c.jpg"])
        self.assertTrue(a.is_file() and c.is_file(), "a check never removes an original")

        st = b.status()
        self.assertEqual((st["health"], st["headline"], st["button"]), ("damaged", "Some copies on Test drive are damaged", "OK"))
        self.assertEqual(st["sentence"], "1 copy could not be read back correctly. The original is still on this Mac, "
                                         "so nothing is lost. If it happens again, the drive may be wearing out.")
        self.assertEqual(b.run(force=True)["copied"], 1)
        self.assertEqual(sha(folder / "a.jpg"), sha(a), "the good copy has its own name again")
        self.assertEqual(sorted(e["remote"] for e in self.index()["files"]), ["Pictures/a.jpg", "Pictures/c.jpg"])
        self.assertEqual(b.status()["health"], "damaged", "it stays said until the person has seen it")
        b.configure({"ack": True})
        st = b.settings()
        self.assertEqual((st["damaged"], st["lost"], st["lostNames"]), (0, 0, []))
        self.assertEqual(b.status()["health"], "safe")

    def test_a_copy_that_went_missing_is_copied_again(self):
        b, (a,) = self.backed_up(["a.jpg"])
        self.remote("Pictures/a.jpg").unlink()
        self.skew += 31 * DAY
        out = b.check_now()
        self.assertEqual((out["checked"], out["damaged"], out["lost"]), (1, 1, 0))
        self.assertEqual(b.run(force=True)["copied"], 1)
        self.assertEqual(sha(self.remote("Pictures/a.jpg")), sha(a))

    def test_a_damaged_copy_whose_original_is_gone_is_reported_and_left_alone(self):
        b, (a, c) = self.backed_up(["a.jpg", "c.jpg"])
        bad = self.spoil("Pictures/a.jpg")
        a.unlink()                                                      # as after Make room: the drive has the only copy
        self.skew += 31 * DAY
        out = b.check_now()
        self.assertEqual((out["checked"], out["damaged"], out["lost"], out["names"]), (2, 0, 1, ["a.jpg"]))
        self.assertEqual(self.remote("Pictures/a.jpg").read_bytes(), bad, "what is left of it is not touched")
        entry = next(e for e in self.index()["files"] if e["remote"] == "Pictures/a.jpg")
        self.assertTrue(M.iso_seconds(entry["damaged"]) > 0)
        self.assertNotIn("checked", entry)
        st = b.status()
        self.assertEqual((st["health"], st["lost"]), ("damaged", 1))
        self.assertEqual(st["sentence"], "1 file could not be read back correctly, and it is no longer on this Mac: a.jpg. "
                                         "The drive may be wearing out. Copy your ARK Cleanup folder to a new drive soon.")
        self.skew += 31 * DAY
        again = b.check_now()
        self.assertEqual((again["checked"], again["damaged"], again["lost"]), (1, 0, 0),
                         "a month on only the sound copy is read again; the damaged one is not counted twice")
        after = next(e for e in self.index()["files"] if e["remote"] == "Pictures/a.jpg")
        self.assertEqual(after["damaged"], entry["damaged"])
        self.assertEqual(b.settings()["lost"], 1)
        self.assertEqual(self.remote("Pictures/a.jpg").read_bytes(), bad)

    def test_a_damaged_copy_of_an_edited_file_gives_way_to_the_version_on_this_mac(self):
        b, (a,) = self.backed_up(["a.jpg"])
        bad = self.spoil("Pictures/a.jpg")
        self.make_file("Pictures/a.jpg", MB, 77)                       # edited since: the file here is newer than its copy
        self.skew += 31 * DAY
        out = b.check_now()
        self.assertEqual((out["checked"], out["damaged"], out["lost"]), (1, 1, 0), "the file is still on this Mac")
        folder = self.remote("Pictures/a.jpg").parent
        self.assertEqual((folder / "a (damaged).jpg").read_bytes(), bad, "put aside, not deleted")
        self.assertEqual(b.run(force=True)["copied"], 1)
        self.assertEqual(sha(folder / "a.jpg"), sha(a), "the version on this Mac has the copy's name")

    def test_a_drive_that_stops_answering_is_not_called_damaged(self):
        b, _files = self.backed_up(["a.jpg"])
        self.skew += 31 * DAY

        class Dropping(FolderDest):
            def read(self, rel, offset=0, chunk=M.CHUNK):
                if rel.endswith("a.jpg"):
                    raise DriveGone()
                return super().read(rel, offset, chunk)

        with mock.patch.object(Bmod, "make_dest", lambda rec, pw=None: Dropping(rec["path"], rec.get("label", ""))):
            out = b.check_now()
        self.assertEqual((out["checked"], out["damaged"], out["lost"]), (0, 0, 0))
        self.assertNotIn("checked", self.index()["files"][0])
        self.assertEqual(b.status()["damaged"], 0)

    def test_one_bad_read_is_not_enough(self):
        b, _files = self.backed_up(["a.jpg"])
        self.skew += 31 * DAY
        calls = {"n": 0}

        class FlakyOnce(FolderDest):
            def read(self, rel, offset=0, chunk=M.CHUNK):
                if rel.endswith("a.jpg"):
                    calls["n"] += 1
                    if calls["n"] == 1:
                        return iter([b"\x00" * MB])                    # the right length, the wrong bytes, once
                return super().read(rel, offset, chunk)

        with mock.patch.object(Bmod, "make_dest", lambda rec, pw=None: FlakyOnce(rec["path"], rec.get("label", ""))):
            out = b.check_now()
        self.assertEqual((out["checked"], out["damaged"], out["lost"], calls["n"]), (1, 0, 0, 2))
        self.assertIn("checked", self.index()["files"][0])

    def test_the_index_cannot_make_the_check_touch_anything_outside_the_device_folder(self):
        b, (a,) = self.backed_up(["a.jpg"])
        outside = self.drive / "keep.txt"
        outside.write_text("not ours")
        index_path = self.drive / M.ROOT / "Test Mac" / M.INDEX
        index = json.loads(index_path.read_text())
        good = index["files"][0]
        index["files"] += [dict(good, remote="../../keep.txt"), dict(good, remote="/etc/hosts"),
                           dict(good, remote="Pictures\\a.jpg"), dict(good, remote=""), dict(good, sha256="short"),
                           dict(good, size="1048576"), "not an entry"]
        index_path.write_text(json.dumps(index))
        self.skew += 31 * DAY
        out = b.check_now()
        self.assertEqual((out["checked"], out["damaged"], out["lost"]), (1, 0, 0), "only the sound entry is looked at")
        self.assertEqual(outside.read_text(), "not ours")
        self.assertTrue(a.is_file())

    def test_an_automatic_run_checks_a_little_once_a_day(self):
        b, _files = self.backed_up(["a.jpg", "b.jpg"])
        self.assertGreater(b.settings()["checkedAt"], 0, "the first run looked, and found nothing old enough")
        self.skew += 31 * DAY
        self.assertEqual(b.run()["copied"], 0)
        self.assertTrue(all("checked" in e for e in self.index()["files"]), "an automatic run read both back")
        first = b.settings()["checkedAt"]
        self.skew += M.AUTO_EVERY
        b.run()
        self.assertEqual(b.settings()["checkedAt"], first, "not again within the day")

    def test_back_up_now_does_not_wait_for_a_check(self):
        b, _files = self.backed_up(["a.jpg"])
        self.skew += 31 * DAY
        b.run(force=True)
        self.assertNotIn("checked", self.index()["files"][0], "Back up now copies and is done; the check has its own button")

    def test_check_my_backup_from_the_screen_works_in_the_background_and_copies_again(self):
        b, (a,) = self.backed_up(["a.jpg"])
        self.spoil("Pictures/a.jpg")
        self.skew += 31 * DAY
        st = b.start_check()
        self.assertTrue(st["running"])
        found = b.wait_check(30)
        self.assertEqual((found["checked"], found["damaged"], found.get("error")), (1, 1, None), found)
        self.assertEqual(sha(self.remote("Pictures/a.jpg")), sha(a), "the copy was made again straight away")
        st = b.status()
        self.assertFalse(st["running"] or st["checking"]["running"])
        self.assertEqual(st["checked"]["text"], "Checked 1 copy on Test drive. 1 could not be read back correctly.")

    def test_settings_from_before_this_round_read_as_they_were(self):
        b = self.backup()
        old = {k: v for k, v in b.settings().items() if k not in ("since", "checkedAt", "damaged", "lost", "lostNames")}
        Bmod.write_json(b.path, old)
        st = b.settings()
        self.assertEqual((st["since"], st["checkedAt"], st["damaged"], st["lost"], st["lostNames"]), (0, 0, 0, 0, []))
        Bmod.write_json(b.path, dict(old, since="x", damaged=-3, lost=True, lostNames=["a", 7, "b", "c", "d"]))
        st = b.settings()
        self.assertEqual((st["since"], st["damaged"], st["lost"], st["lostNames"]), (0, 0, 0, ["a", "b", "c"]))
        self.assertIn(b.status()["health"], ("first", "late"))


    # -- what the review of the Mac reference found (2026-12-15): a check calls nothing damaged on a drive that has
    #    gone away; a damaged copy never goes on counting as safe; a file that cannot be copied is said, and does not
    #    make the backup late; one bad entry, a busy lock or a switch of drives never leaves a wrong answer behind.
    def test_a_drive_that_goes_away_during_a_check_calls_nothing_damaged(self):
        b, _files = self.backed_up(["a.jpg", "c.jpg"])
        before = self.index()
        checked_at = b.settings()["checkedAt"]
        root, away = str(self.drive), str(self.drive) + ".away"

        class Blip(FolderDest):
            def size(self, rel):
                if rel.endswith(".jpg") and os.path.isdir(root):
                    os.rename(root, away)                               # unplugged in the middle of the check
                return super().size(rel)

        self.skew += 31 * DAY
        try:
            with mock.patch.object(Bmod, "make_dest", lambda rec, pw=None: Blip(rec["path"], rec.get("label", ""))):
                out = b.check_now()
        finally:
            os.rename(away, root)
        self.assertEqual((out["checked"], out["damaged"], out["lost"], out["skipped"], out["gone"]), (0, 0, 0, 1, True))
        self.assertEqual(out["text"], "Could not check the copies on Test drive just now. ARK Cleanup tries again later.")
        self.assertEqual(self.index(), before, "nothing marked, nothing put aside")
        st = b.settings()
        self.assertEqual((st["damaged"], st["lost"], st["checkedAt"]), (0, 0, checked_at), "and a check cut short is not dated")

    def test_another_drive_in_its_place_calls_nothing_damaged(self):
        b, _files = self.backed_up(["a.jpg"])
        self.remote("Pictures/a.jpg").unlink()
        marker = self.drive / M.ROOT / M.MARKER
        kept = marker.read_bytes()

        class Swapped(FolderDest):
            def size(self, rel):
                if rel.endswith(".jpg"):                                # another drive answers at the same place
                    marker.write_text(json.dumps({"app": "ARK Cleanup", "v": 1, "id": "someone-elses-drive"}))
                return super().size(rel)

        self.skew += 31 * DAY
        try:
            with mock.patch.object(Bmod, "make_dest", lambda rec, pw=None: Swapped(rec["path"], rec.get("label", ""))):
                out = b.check_now()
        finally:
            marker.write_bytes(kept)
        self.assertEqual((out["checked"], out["damaged"], out["lost"], out["gone"]), (0, 0, 0, True))
        self.assertNotIn("damaged", self.index()["files"][0])

    def test_an_original_this_mac_cannot_look_at_leaves_the_copy_for_next_time(self):
        b, (a,) = self.backed_up(["a.jpg"])
        self.spoil("Pictures/a.jpg")
        self.skew += 31 * DAY
        os.chmod(a.parent, 0)                                           # Pictures cannot be looked into just now
        try:
            out = b.check_now()
        finally:
            os.chmod(a.parent, 0o755)
        self.assertEqual((out["checked"], out["damaged"], out["lost"], out["skipped"]), (0, 0, 0, 1))
        self.assertEqual(out["text"], "Could not check the copies on Test drive just now. ARK Cleanup tries again later.")
        self.assertNotIn("damaged", self.index()["files"][0])
        out = b.check_now()
        self.assertEqual((out["checked"], out["damaged"], out["lost"]), (1, 1, 0), "it comes first again, and is found")

    def test_an_original_the_app_may_not_read_is_never_called_lost(self):
        b, (a,) = self.backed_up(["a.jpg"])
        self.spoil("Pictures/a.jpg")
        self.skew += 31 * DAY
        os.chmod(a, 0)
        try:
            out = b.check_now()
            self.assertEqual((out["checked"], out["damaged"], out["lost"]), (1, 1, 0), "it is still on this Mac")
            self.assertEqual(self.index()["files"], [], "put aside, so the next backup copies it again")
            self.skew += M.AUTO_EVERY
            out = b.run(force=True)
            self.assertEqual((out["copied"], out["failed"], out["cannot"]), (0, 0, 1))
            b.configure({"ack": True})
            st = b.status()
            self.assertEqual((st["health"], st["headline"]), ("cannot", "1 file cannot be backed up"))
            self.assertTrue(st["sentence"].startswith("ARK Cleanup is not allowed to read a.jpg. Everything else is safe. "
                                                      "Last backed up today at "), st["sentence"])
        finally:
            os.chmod(a, 0o644)
        self.skew += M.AUTO_EVERY
        self.assertEqual(b.run()["copied"], 1)
        self.assertEqual((b.status()["health"], b.settings()["cannot"]), ("safe", 0))
        self.assertEqual(sha(self.remote("Pictures/a.jpg")), sha(a))

    def test_an_added_folder_on_a_disk_that_is_not_connected(self):
        disk = self.home / "PhotoDisk"
        (disk / "Trips").mkdir(parents=True)
        t = disk / "Trips" / "t.jpg"
        t.write_bytes(os.urandom(MB))
        b = self.backup()
        b.configure({"add": {"path": str(disk / "Trips"), "target": "Trips"}})
        self.assertEqual(b.run(force=True)["copied"], 1)
        copy = self.drive / M.ROOT / "Test Mac" / "Trips" / "t.jpg"
        data = bytearray(copy.read_bytes())
        data[10] ^= 0xFF
        copy.write_bytes(bytes(data))
        os.rename(disk, str(disk) + ".unplugged")
        self.skew += 31 * DAY
        try:
            out = b.check_now()
        finally:
            os.rename(str(disk) + ".unplugged", disk)
        self.assertEqual((out["checked"], out["damaged"], out["lost"], out["skipped"]), (0, 0, 0, 1), "not lost: not here")
        out = b.check_now()
        self.assertEqual((out["checked"], out["damaged"], out["lost"]), (1, 1, 0), "the disk is back")
        self.skew += M.AUTO_EVERY
        self.assertEqual(b.run(force=True)["copied"], 1)
        self.assertEqual(sha(copy), sha(t))

    def test_a_copy_marked_damaged_no_longer_counts_as_one(self):
        b, (a, c) = self.backed_up(["a.jpg", "c.jpg"])
        bad = self.spoil("Pictures/a.jpg")
        path = self.drive / M.ROOT / "Test Mac" / M.INDEX
        index = json.loads(path.read_text())
        for e in index["files"]:
            if e["remote"] == "Pictures/a.jpg":
                e["damaged"] = "2026-12-01T00:00:00Z"                   # as a check leaves it while the original is away
        path.write_text(json.dumps(index))
        self.skew += M.AUTO_EVERY
        self.assertEqual(b.run()["copied"], 1, "its original is here: a good copy is made again")
        folder = self.remote("Pictures/a.jpg").parent
        self.assertEqual(sha(folder / "a (2).jpg"), sha(a))
        self.assertEqual((folder / "a.jpg").read_bytes(), bad, "what is left of the damaged one is not touched")
        self.assertEqual(b.settings()["safe"], 2, "the damaged copy is not counted as safe")
        mine = json.loads(self.status_file().read_text())
        self.assertEqual((mine["files"], mine["bytes"]), (2, 2 * MB))
        self.assertEqual(b._kept(self.index(), b.settings(), self.rec)[0]["remote"], "Pictures/c.jpg",
                         "Make room never counts on a damaged copy")

    def test_a_busy_check_or_make_room_says_so_and_stops(self):
        b, _files = self.backed_up(["a.jpg"])
        b.lock.acquire()
        try:
            b.start_check()
            found = b.wait_check(10)
            b.start_room()
            made = b.wait_room(10)
        finally:
            b.lock.release()
        self.assertEqual((found["error"], made["error"]), (Bmod.BUSY, Bmod.BUSY))
        st = b.status()
        self.assertFalse(st["checking"]["running"] or b.rooming["running"] or st["running"])
        self.assertEqual(st["health"], "safe")

    def test_a_check_asked_for_while_another_runs_leaves_its_progress_shown(self):
        b, _files = self.backed_up(["a.jpg"])
        b.lock.acquire()                                                # a run holds the backup, and checks as it ends
        try:
            under_way = {"running": True, "done": 1, "count": 3}
            b.checking = under_way
            b.start_check()
            found = b.wait_check(10)
            self.assertEqual(found["error"], Bmod.BUSY)
            self.assertIs(b.checking, under_way, "the check under way still shows how far it is")
            self.assertEqual(b.status()["text"], "Checking: 1 of 3")
        finally:
            b.lock.release()

    def test_a_file_no_longer_of_the_kinds_chosen_is_marked_not_put_aside(self):
        doc = self.make_file("Pictures/notes.txt", MB, 3)
        b = self.backup()
        b.configure({"kinds": "all"})
        self.assertEqual(b.run(force=True)["copied"], 1)
        self.assertEqual(len(b._kept(self.index(), b.settings(), self.rec)), 1)
        b.configure({"kinds": "memories"})                              # photos and videos only, from now on
        self.assertEqual(b._kept(self.index(), b.settings(), self.rec), [],
                         "Make room leaves alone a file the backup no longer copies")
        bad = self.spoil("Pictures/notes.txt")
        self.skew += 31 * DAY
        out = b.check_now()
        self.assertEqual((out["checked"], out["damaged"], out["lost"]), (1, 1, 0), "its original is still here")
        self.assertEqual(self.remote("Pictures/notes.txt").read_bytes(), bad, "not put aside: no run would copy it again")
        self.assertTrue(M.is_damaged(self.index()["files"][0]), "marked, and it stays")
        self.assertTrue(doc.is_file())

    def test_bring_everything_back_leaves_out_a_damaged_copy(self):
        b, (a, c) = self.backed_up(["a.jpg", "c.jpg"])
        self.spoil("Pictures/a.jpg")
        a.unlink()
        c.unlink()                                                      # as after Make room: the drive has the only copies
        self.skew += 31 * DAY
        self.assertEqual(b.check_now()["lost"], 1)
        rows = b.restore_list(self.rec["id"])
        self.assertEqual([(r["folder"], r["files"], r["bytes"]) for r in rows], [("Test Mac", 1, MB)])
        b.restore(self.rec["id"], "Test Mac")
        st = b.wait_restore(60)
        self.assertEqual((st["status"], st["done"], st["already"], st["failed"]), ("done", 1, 0, 0), st)
        self.assertTrue(c.is_file())
        self.assertFalse(a.exists(), "what is left of a damaged copy is not brought back")

    def test_a_drive_that_wants_a_new_sign_in_during_a_check_calls_nothing_damaged(self):
        b, _files = self.backed_up(["a.jpg", "c.jpg"])
        self.spoil("Pictures/a.jpg")
        before = self.index()
        checked_at = b.settings()["checkedAt"]

        class Expired(FolderDest):
            def read(self, rel, offset=0, chunk=M.CHUNK):
                if rel.endswith(".jpg"):
                    raise SignIn()                                      # the stored password is no longer accepted
                return super().read(rel, offset, chunk)

        self.skew += 31 * DAY
        with mock.patch.object(Bmod, "make_dest", lambda rec, pw=None: Expired(rec["path"], rec.get("label", ""))):
            out = b.check_now()
        self.assertEqual((out["checked"], out["damaged"], out["lost"], out["skipped"], out["gone"], out["complete"]),
                         (0, 0, 0, 1, True, False))
        self.assertEqual(self.index(), before, "nothing marked, nothing put aside")
        self.assertEqual(b.settings()["checkedAt"], checked_at, "and it is not dated")

    def test_what_a_run_calls_safe_is_counted_after_its_own_check(self):
        b, _files = self.backed_up(["a.jpg", "c.jpg"])
        self.spoil("Pictures/a.jpg")
        self.skew += 31 * DAY
        b.run()
        st = b.settings()
        self.assertEqual((st["damaged"], st["safe"]), (1, 1), "the copy its check put aside is not counted as safe")

    def test_the_check_after_a_run_goes_by_the_time_the_copying_ended(self):
        self.make_file("Pictures/a.jpg", MB, 1)
        b = self.backup()
        wait, times = b.mover.wait, []

        def long_copy(*args, **kw):
            out = wait(*args, **kw)
            self.skew += 600                                            # the copying took ten minutes
            return out

        start = int(time.time() + self.skew)
        with mock.patch.object(b.mover, "wait", long_copy), \
                mock.patch.object(b, "_after_run", lambda rec, s, now, **kw: times.append(now)):
            self.assertEqual(b.run(force=True)["copied"], 1)
        self.assertGreaterEqual(times[0], start + 600, "so it never reads back what the run has just copied")

    def test_a_move_that_asks_for_the_drive_stops_the_check_within_a_file(self):
        b, _files = self.backed_up(["a.jpg"])
        self.make_file("Movies/long.mov", 3 * M.CHUNK, 5)
        self.skew += M.AUTO_EVERY
        self.assertEqual(b.run(force=True)["copied"], 1)
        self.skew += 31 * DAY
        before = b.settings()["checkedAt"]
        reads, asked = [], {"v": False}

        class Counting(FolderDest):
            def read(self, rel, offset=0, chunk=M.CHUNK):
                for blk in super().read(rel, offset, chunk):
                    reads.append(rel)
                    asked["v"] = True                                   # a move asks for the drive after one chunk
                    yield blk

        with mock.patch.object(Bmod, "make_dest", lambda rec, pw=None: Counting(rec["path"], rec.get("label", ""))), \
                mock.patch.object(WorkLock, "asked", lambda self: asked["v"]):
            out = b.check_now()
        self.assertEqual(len(reads), 1, "it steps aside within the file")
        self.assertEqual((out["checked"], out["skipped"], out["complete"]), (0, 0, False))
        self.assertEqual(b.settings()["checkedAt"], before, "a check cut short is not dated")
        self.assertFalse(any("checked" in e for e in self.index()["files"]))

    def test_an_automatic_check_that_is_stopped_is_not_dated(self):
        b, _files = self.backed_up(["a.jpg"])
        self.skew += 31 * DAY
        before = b.settings()["checkedAt"]
        now = int(time.time() + self.skew)
        b._after_run(self.rec, b.settings(), now, last_ok=now, check=True, may_run=lambda: False)
        self.assertEqual(b.settings()["checkedAt"], before)
        self.assertFalse(any("checked" in e for e in self.index()["files"]))
        b._after_run(self.rec, b.settings(), now, last_ok=now, check=True)
        self.assertEqual(b.settings()["checkedAt"], now)

    def test_everyone_on_the_drive_is_this_mac_and_at_most_49_others(self):
        b, _files = self.backed_up(["a.jpg"])
        for i in range(M.FAMILY_MAX + 5):
            (self.drive / M.ROOT / ("A%03d" % i)).mkdir()
        self.skew += M.AUTO_EVERY
        b.run()
        names = [f["folder"] for f in Bmod.read_json(b.dir / "family.json", {})["folders"]]
        self.assertEqual((len(names), names[0], names[1:3]), (M.FAMILY_MAX, "Test Mac", ["A000", "A001"]))
        self.assertEqual(len(b.status()["family"]), M.FAMILY_MAX)

    def test_a_name_that_cannot_be_written_stops_nothing(self):
        b, _files = self.backed_up(["a.jpg"])
        path = self.drive / M.ROOT / "Test Mac" / M.INDEX
        index = json.loads(path.read_text())
        index["files"].append(dict(index["files"][0], remote="Pictures/\ud800.jpg", source="/nowhere/\ud800.jpg",
                                   moved="2020-01-01T00:00:00Z"))
        path.write_text(json.dumps(index))                             # as JSON's own escape: \ud800
        (self.drive / M.ROOT / M.README).unlink()
        self.status_file().unlink()
        self.make_file("Pictures/b.jpg", MB, 9)
        self.skew += 2 * DAY
        out = b.run()
        self.assertEqual((out["copied"], out["failed"]), (1, 0))
        self.assertTrue(self.status_file().is_file() and (self.drive / M.ROOT / M.README).is_file())
        self.assertEqual(len(json.loads(path.read_text())["files"]), 3, "the index still reads, odd entry and all")
        self.assertTrue((b.dir / "family.json").is_file())
        b.start_check()
        found = b.wait_check(30)
        self.assertIsNone(found.get("error"), found)

    def test_a_check_that_could_read_nothing_says_so(self):
        b, _files = self.backed_up(["a.jpg", "b.jpg"])
        self.skew += 31 * DAY

        class Refusing(FolderDest):
            def read(self, rel, offset=0, chunk=M.CHUNK):
                if rel.endswith(".jpg"):
                    raise Refused()
                return super().read(rel, offset, chunk)

        with mock.patch.object(Bmod, "make_dest", lambda rec, pw=None: Refusing(rec["path"], rec.get("label", ""))):
            out = b.check_now()
        self.assertEqual((out["checked"], out["skipped"], out["complete"]), (0, 2, True))
        self.assertEqual(out["text"], "Could not check the copies on Test drive just now. ARK Cleanup tries again later.")

    def test_online_only_copies_are_taken_on_the_sync_apps_word(self):
        cloud = Path(self.tmp.name) / "OneDrive-Test"
        cloud.mkdir()
        crec = self.check(cloud, "cloud")
        for i, n in enumerate(["a1.jpg", "a2.jpg", "z1.jpg"]):
            self.make_file("Pictures/" + n, MB, i)
        b = self.backup()
        b._save(driveId=crec["id"])
        self.assertEqual(b.run()["copied"], 3)
        devdir = cloud / M.ROOT / "Test Mac" / "Pictures"
        evicted = [os.lstat(devdir / n) for n in ("a1.jpg", "a2.jpg")]
        real = Bmod.is_placeholder
        answer = {"uploaded": None}
        self.skew += 31 * DAY
        with mock.patch.object(Bmod, "is_placeholder", lambda st: any(os.path.samestat(st, e) for e in evicted) or real(st)), \
                mock.patch.object(Bmod, "cloud_uploaded", lambda paths: [answer["uploaded"]] * len(paths)):
            out = b.check_now()
            self.assertEqual((out["checked"], out["skipped"]), (1, 2), "the sync app does not say: not read, not called")
            answer["uploaded"] = True
            out = b.check_now()
            self.assertEqual((out["checked"], out["skipped"]), (2, 0), "it says they are in the cloud")
        index = json.loads((cloud / M.ROOT / "Test Mac" / M.INDEX).read_text())
        self.assertTrue(all("checked" in e for e in index["files"]))

    def test_a_file_too_big_for_the_drive_is_said_and_the_backup_is_not_late(self):
        self.make_file("Pictures/a.jpg", MB, 1)
        big = self.home / "Movies" / "long.mov"
        with open(big, "wb") as fh:
            fh.truncate(M.FAT_LIMIT + 1)                                 # sparse: takes no room here
        b = self.backup()
        b._save(since=int(time.time() + self.skew))
        with mock.patch.object(FolderDest, "fs", lambda self: "msdos"):
            out = b.run()
            self.assertEqual((out["copied"], out["failed"], out["cannot"]), (1, 0, 1))
            for day in range(8):                                        # a week and a day of new photos
                self.make_file("Pictures/day%d.jpg" % day, MB, 100 + day)
                self.skew += DAY
                out = b.run()
                self.assertEqual((out["copied"], out["failed"], out["cannot"]), (1, 0, 1))
            st = b.status()
        self.assertEqual((st["health"], st["headline"], st["button"]), ("cannot", "1 file cannot be backed up", ""))
        self.assertTrue(st["sentence"].startswith("long.mov is over 4 GB. The format of Test drive (FAT32) cannot hold "
                                                  "files that big. Everything else is safe. Last backed up today at "),
                        st["sentence"])
        own = next(r for r in st["family"] if r["own"])
        self.assertIn(" · safe as of today at ", own["line"])
        big.unlink()
        self.skew += M.AUTO_EVERY
        b.run()
        self.assertEqual((b.status()["health"], b.settings()["cannot"]), ("safe", 0))

    def test_a_folder_named_by_the_index_is_never_renamed(self):
        b, _files = self.backed_up(["a.jpg", "c.jpg"])
        known = self.home / "Movies" / "known.bin"                     # any file whose bytes and date are known
        known.write_bytes(b"x" * 1000)
        path = self.drive / M.ROOT / "Test Mac" / M.INDEX
        index = json.loads(path.read_text())
        index["files"].append({"remote": "Pictures", "source": str(known), "size": 1000,
                               "mtime": Bmod.mtime_ms(os.lstat(known)), "sha256": sha(known),
                               "moved": "2020-01-01T00:00:00Z", "kept": True})
        path.write_text(json.dumps(index))
        self.skew += 2 * DAY
        b.check_now()
        dev = self.drive / M.ROOT / "Test Mac"
        self.assertEqual(sorted(p.name for p in dev.iterdir() if not p.name.startswith(".")), ["Pictures"])
        self.assertTrue((dev / "Pictures" / "a.jpg").is_file() and (dev / "Pictures" / "c.jpg").is_file())

    def test_a_drive_changed_during_a_check_keeps_its_findings_to_itself(self):
        b, (a,) = self.backed_up(["a.jpg"])
        a.unlink()
        self.spoil("Pictures/a.jpg")
        second = Path(self.tmp.name) / "second"
        second.mkdir()
        rec2 = self.check(second)
        real = Bmod.Backup._copy_state

        def switch(self_, dest, rec, full, e):
            b.configure({"driveId": rec2["id"]})                       # the person chooses another drive meanwhile
            return real(self_, dest, rec, full, e)

        self.skew += 31 * DAY
        with mock.patch.object(Bmod.Backup, "_copy_state", switch):
            out = b.check_now()
        self.assertEqual(out["lost"], 1, "what it found on the first drive is said")
        st = b.settings()
        self.assertEqual((st["driveId"], st["damaged"], st["lost"], st["checkedAt"]), (rec2["id"], 0, 0, 0))
        self.assertEqual(b.status()["health"], "first")

    def test_an_automatic_check_in_the_app_says_it_is_checking(self):
        b, _files = self.backed_up(["a.jpg"])
        self.skew += 31 * DAY
        seen = []
        real = Bmod.Backup._copy_state

        def look(self_, dest, rec, full, e):
            seen.append(b.status())
            return real(self_, dest, rec, full, e)

        with mock.patch.object(Bmod.Backup, "_copy_state", look):
            b.start_now(force=False)
            b.thread.join(30)
        self.assertEqual((seen[0]["health"], seen[0]["headline"], seen[0]["sentence"]),
                         ("working", "Checking your backup", "Checking: 0 of 1"))
        self.assertFalse(b.status()["checking"]["running"])

    # -- what the security review of 2026-12-17 found: answers that said "safe" when nothing showed it

    def test_a_check_with_no_copies_or_an_index_it_cannot_read_says_so_and_is_not_dated(self):
        b = self.backup()
        out = b.check_now()                                             # nothing backed up yet: no index on the drive
        self.assertEqual((out["copies"], out["checked"], out["text"]),
                         (0, 0, "ARK Cleanup found no copies on Test drive to check."))
        self.assertEqual(b.settings()["checkedAt"], 0, "a check of nothing is not dated")
        self.assertTrue(b.run()["ran"])                                 # nothing to copy: its own check is not dated either
        self.assertEqual(b.settings()["checkedAt"], 0)

        self.skew += M.AUTO_EVERY
        b, _files = self.backed_up(["a.jpg", "b.jpg"])
        index = self.drive / M.ROOT / "Test Mac" / M.INDEX
        cannot = "ARK Cleanup could not read the list of copies on Test drive, so nothing was checked."
        dated = b.settings()["checkedAt"]                               # the run's own check, of copies it had
        self.skew += 31 * DAY
        for bad in (b"", b"{not json", b'{"files": 3}', b"[1, 2]", b"[" * 100000):
            index.write_bytes(bad)
            out = b.check_now()
            self.assertEqual((out["copies"], out["checked"], out["text"]), (-1, 0, cannot), bad[:20])
            self.assertEqual(b.settings()["checkedAt"], dated, bad[:20])
        elsewhere = self.drive / "elsewhere.json"
        elsewhere.write_text(json.dumps({"files": []}))
        index.unlink()
        index.symlink_to(elsewhere)                                    # a link is never read through: no index read
        self.assertEqual(b.check_now()["copies"], -1)
        index.unlink()
        index.write_text(json.dumps({"files": [{"remote": "Pictures/a.jpg", "size": 1}]}))   # no hash: no copy to check
        out = b.check_now()
        self.assertEqual((out["copies"], out["text"]), (0, "ARK Cleanup found no copies on Test drive to check."))

    def test_make_room_removes_nothing_while_copies_are_damaged(self):
        b, (a, c) = self.backed_up(["a.jpg", "c.jpg"])
        b._save(room="moved")
        self.spoil("Pictures/c.jpg")
        self.skew += 31 * DAY
        self.assertEqual(b.check_now()["damaged"], 1)
        out = b.run(force=True)                                         # c is copied again; nothing is removed
        self.assertEqual((out["copied"], out["room"]), (1, 0))
        self.assertTrue(a.is_file() and c.is_file())
        with self.assertRaises(Bmod.MoveError) as e:
            b.make_room(everything=True)
        self.assertEqual(e.exception.reason, "some copies on Test drive are damaged; press OK first")
        b.start_room()
        self.assertEqual(b.wait_room(30), {"removed": 0, "bytes": 0,
                                           "error": "some copies on Test drive are damaged; press OK first"})
        self.assertTrue(a.is_file() and c.is_file())

        b.configure({"ack": True})                                      # the person has seen it: Make room goes on
        self.skew += M.AUTO_EVERY
        self.assertGreater(b.run(force=True)["room"], 0)
        self.assertFalse(a.exists() or c.exists())

    def test_a_folder_this_mac_will_not_open_cannot_be_backed_up(self):
        self.make_file("Pictures/a.jpg", MB, 1)
        locked = self.home / "Movies"
        self.make_file("Movies/clip.mov", MB, 2)
        os.chmod(locked, 0)
        try:
            if os.access(locked, os.R_OK):
                self.skipTest("this account reads every folder")
            b = self.backup()
            out = b.run()
            self.assertEqual((out["copied"], out["failed"], out["cannot"]), (1, 0, 1))
            s = b.settings()
            self.assertEqual((s["cannot"], s["cannotWhy"], s["cannotNames"]), (1, "denied", ["Movies"]))
            st = b.status()
            self.assertEqual((st["health"], st["headline"]), ("cannot", "1 file cannot be backed up"))
            self.assertTrue(st["sentence"].startswith("ARK Cleanup is not allowed to read Movies. Everything else is "
                                                      "safe. Last backed up today at "), st["sentence"])
            self.skew += M.AUTO_EVERY
            out = b.run()                                               # nothing new to copy: still said
            self.assertEqual((out["copied"], b.settings()["cannot"]), (0, 1))
        finally:
            os.chmod(locked, 0o755)
        self.skew += M.AUTO_EVERY
        self.assertEqual(b.run()["copied"], 1, "once it may be read, its files are copied")
        self.assertEqual((b.settings()["cannot"], b.status()["health"]), (0, "safe"))


class SaidWhen(unittest.TestCase):
    def test_today_yesterday_and_a_date(self):
        now = time.mktime((2026, 12, 15, 9, 30, 0, 0, 0, -1))
        at = lambda *t: time.mktime(t + (0, 0, -1))                    # noqa: E731
        self.assertEqual(Bmod.said_when(at(2026, 12, 15, 7, 42, 0), now), "today at 7:42")
        self.assertEqual(Bmod.said_when(at(2026, 12, 14, 21, 5, 0), now), "yesterday at 21:05")
        self.assertEqual(Bmod.said_when(at(2026, 12, 1, 8, 0, 0), now), "on 1 December")
        self.assertEqual(Bmod.said_when(at(2025, 12, 31, 8, 0, 0), now), "on 31 December 2025")
        self.assertEqual(Bmod.said_when(at(2026, 12, 15, 7, 42, 0), now, hour12=True), "today at 7:42 AM")
        self.assertEqual(Bmod.said_when(at(2026, 12, 15, 19, 42, 0), now, hour12=True), "today at 7:42 PM")
        self.assertEqual(Bmod.said_when(at(2026, 12, 14, 0, 5, 0), now, hour12=True), "yesterday at 12:05 AM")
        self.assertEqual(Bmod.said_when(at(2026, 12, 14, 12, 30, 0), now, hour12=True), "yesterday at 12:30 PM")
        self.assertEqual(M.as_of(Bmod.said_when(at(2026, 12, 1, 8, 0, 0), now)), "1 December", "Safe as of 1 December")
        self.assertEqual(Bmod.said_when(0, now), "")
        self.assertEqual(Bmod.iso_of(0), "")
        self.assertEqual(M.iso_seconds(Bmod.iso_of(1_800_000_000)), 1_800_000_000)
