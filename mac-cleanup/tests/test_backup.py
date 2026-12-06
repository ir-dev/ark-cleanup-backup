"""The second round of move-spec/SPEC.md: Back up by itself, Make room by itself, Bring everything back, cloud
folders and servers beyond home. Everything runs against folders in a temp directory; the FTP part needs the test
drive (move-spec/test-drive) and skips itself without it."""
from __future__ import annotations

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
                              NotHome)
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
