"""Move to a drive: the shared vectors, the engine against a folder, FTP against the test drive, and the API."""
from __future__ import annotations

import ftplib
import hashlib
import io
import json
import os
import shutil
import socket
import ssl
import sys
import tempfile
import time
import unittest
import uuid
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from ark_cleanup import dest as Dmod  # noqa: E402
from ark_cleanup import mover as Mmod  # noqa: E402
from ark_cleanup import movecore as M  # noqa: E402
from ark_cleanup.dest import (AskCert, CertChanged, DriveFull, DriveGone, FolderDest, FtpDest, NotHome,  # noqa: E402
                              Refused)
from ark_cleanup.mover import Mover  # noqa: E402
from ark_cleanup.scanner import Item  # noqa: E402

MB = 1024 * 1024
VECTORS = Path(__file__).with_name("move_vectors.json")
RIG = ("127.0.0.1", 2121, "ark", "ark-test-1")


def sha(path) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as fh:
        for b in iter(lambda: fh.read(MB), b""):
            h.update(b)
    return h.hexdigest()


def rig_up() -> bool:
    try:
        with socket.create_connection(RIG[:2], timeout=1):
            return True
    except OSError:
        return False


class Vectors(unittest.TestCase):
    """The answers every port (C#, Kotlin) must give too. Regenerate with move-spec/make_vectors.py."""

    @classmethod
    def setUpClass(cls):
        cls.v = json.loads(VECTORS.read_text(encoding="utf-8"))

    def test_constants(self):
        c = self.v["constants"]
        self.assertEqual((c["chunk"], c["fatLimit"], c["tightBytes"]), (M.CHUNK, M.FAT_LIMIT, M.TIGHT_BYTES))
        self.assertEqual((c["root"], c["marker"], c["index"], c["partSuffix"]), (M.ROOT, M.MARKER, M.INDEX, M.PART_SUFFIX))

    def test_every_section(self):
        v = self.v
        for e in v["is_home_address"]:
            self.assertEqual(M.is_home_address(e["in"]), e["out"], e["in"])
        for e in v["safe_name"]:
            self.assertEqual(M.safe_name(e["in"]), e["out"], repr(e["in"]))
        for e in v["remote_path"]:
            self.assertEqual(M.remote_path(e["device"], e["relative"]), e["out"])
        for e in v["collision_name"]:
            self.assertEqual(M.collision_name(e["name"], e["n"]), e["out"])
        for e in v["part_name"]:
            self.assertEqual(M.part_name(e["in"]), e["out"])
        for e in v["resume_from"]:
            self.assertEqual(M.resume_from(e["journal"], e["part"], e["chunk"]), e["out"], e)
        for e in v["chunk_count"]:
            self.assertEqual(M.chunk_count(e["size"]), e["out"])
        for e in v["fit_check"]:
            self.assertEqual(M.fit_check(e["free"], e["items"], e["fs"]), e["out"], e)
        for e in v["device_space_tight"]:
            self.assertEqual(M.device_space_tight(e["free"], e["total"]), e["out"], e)
        for e in v["estimate"]:
            self.assertEqual(M.estimate(e["bytes"], e["files"], e["write"], e["read"], e["perFile"], e["verify"], e["cv"]), e["out"], e)
        for e in v["eta_text"]:
            self.assertEqual(M.eta_text(e["low"], e["high"]), e["out"], e)
        for e in v["diagnose"]:
            self.assertEqual(M.diagnose(e["in"]), e["out"], e)
        for e in v["should_pause"]:
            self.assertEqual(M.should_pause(e["battery"], e["charging"]), e["out"], e)

    def test_second_round_vectors(self):
        v = self.v
        c = v["constants2"]
        self.assertEqual((c["autoEvery"], c["autoRetryFirst"], c["autoRetryMax"], c["autoBattery"], c["settleMs"]),
                         (M.AUTO_EVERY, M.AUTO_RETRY_FIRST, M.AUTO_RETRY_MAX, M.AUTO_BATTERY, M.SETTLE_MS))
        self.assertEqual((c["roomDays"], c["roomFloor"], c["roomGoal"], c["restored"]),
                         (M.ROOM_DAYS, M.ROOM_FLOOR, M.ROOM_GOAL, M.RESTORED))
        for e in v["server_trust"]:
            self.assertEqual(M.server_trust(e["home"], e["tls"], e["certOk"], e["fingerprint"], e["pinned"], e["plainOk"]), e["out"], e)
        for e in v["is_memory"]:
            self.assertEqual(M.is_memory(e["in"]), e["out"], e["in"])
        for e in v["auto_may_run"]:
            self.assertEqual(M.auto_may_run(e["in"]), e["out"], e)
        for e in v["auto_retry_seconds"]:
            self.assertEqual(M.auto_retry_seconds(e["failures"]), e["out"], e)
        for e in v["auto_due"]:
            self.assertEqual(M.auto_due(e["now"], e["lastTry"], e["failures"]), e["out"], e)
        for e in v["backup_pick"]:
            self.assertEqual(M.backup_pick(e["files"], e["index"], e["now"], e["kinds"]), e["out"], e)
        for e in v["room"]:
            self.assertEqual((M.room_floor(e["total"]), M.room_goal(e["total"])), (e["floor"], e["goal"]), e)
        for e in v["free_up_pick"]:
            self.assertEqual(M.free_up_pick(e["entries"], e["rule"], e["now"], e["free"], e["total"]), e["out"], e)
        for e in v["restore_relative"]:
            self.assertEqual(M.restore_relative(e["in"]), e["out"], e)
        for e in v["restore_pick"]:
            self.assertEqual(M.restore_pick(e["entries"]), e["out"], e)
        for e in v["folder_name_ok"]:
            self.assertEqual(M.folder_name_ok(e["in"]), e["out"], e)
        for e in v["ftp_folder"]:
            self.assertEqual(M.ftp_folder(e["cwd"], e["name"]), e["out"], e)
        for e in v["clean_target"]:
            self.assertEqual(M.clean_target(e["in"]), e["out"], e)
        for e in v["target_problem"]:
            self.assertEqual(M.target_problem(e["in"]), e["out"], e)
        for e in v["dropbox_content_hash"]:
            self.assertEqual(M.dropbox_content_hash(e["chunks"]), e["out"], e)
        for e in v["quick_xor_hash"]:
            data = e["text"].encode("utf-8") if "text" in e else bytes((i * 7 + 3) % 256 for i in range(e["pattern"]))
            self.assertEqual(M.quick_xor_hash(data), e["out"], e)
            q = M.QuickXor()
            for i in range(0, len(data), 1000):
                q.update(data[i:i + 1000])
            self.assertEqual(q.base64(), e["out"], e)

    def test_third_round_vectors(self):
        v = self.v
        c = v["constants3"]
        self.assertEqual((c["status"], c["readme"], c["readmeFirst"], c["staleDays"], c["checkRestDays"]),
                         (M.STATUS, M.README, M.README_FIRST, M.STALE_DAYS, M.CHECK_REST_DAYS))
        self.assertEqual((c["checkFiles"], c["checkBytes"], c["checkNowFiles"], c["checkNowBytes"], c["checkEvery"]),
                         (M.CHECK_FILES, M.CHECK_BYTES, M.CHECK_NOW_FILES, M.CHECK_NOW_BYTES, M.CHECK_EVERY))
        self.assertEqual((c["recentDays"], c["nudgeDays"], c["maxCount"], c["systems"]),
                         (M.RECENT_DAYS, M.NUDGE_DAYS, M.MAX_COUNT, list(M.SYSTEMS)))
        self.assertEqual((c["statusMaxBytes"], c["familyMax"]), (M.STATUS_MAX_BYTES, M.FAMILY_MAX))
        self.assertEqual((c["readmeOld"], c["fat32Reason"], c["deniedReason"]),
                         (list(M.README_OLD), M.FAT32_REASON, M.DENIED_REASON))
        for e in v["iso_seconds"]:
            self.assertEqual(M.iso_seconds(e["in"]), e["out"], e)
        for e in v["index_totals"]:
            self.assertEqual(M.index_totals(e["entries"], e["now"]), e["out"], e)
        for e in v["family_rows"]:
            self.assertEqual(M.family_rows(e["folders"], e["own"], e["now"]), e["out"], e)
        for e in v["health_days"]:
            self.assertEqual(M.health_days(e["now"], e["lastOk"], e["since"]), e["out"], e)
        for e in v["backup_health"]:
            self.assertEqual(M.backup_health(e["in"]), e["out"], e)
        for e in v["health_words"]:
            self.assertEqual(M.health_words(e["code"], e["facts"]), e["out"], e)
        for e in v["family_line"]:
            self.assertEqual(M.family_line(e["row"], e["deviceWord"], e["size"], e["when"]), e["out"], e)
        for e in v["check_pick"]:
            self.assertEqual(M.check_pick(e["entries"], e["now"], e["maxFiles"], e["maxBytes"]), e["out"], e)
        for e in v["check_text"]:
            self.assertEqual(M.check_text(e["checked"], e["bad"], e["drive"], e["skipped"], e["copies"]), e["out"], e)
        for e in v["damaged_name"]:
            self.assertEqual(M.damaged_name(e["name"], e["n"]), e["out"], e)
        for e in v["runway"]:
            self.assertEqual(M.runway(e["free"], e["recent"], e["drive"]), e["out"], e)
        for e in v["nudge_due"]:
            self.assertEqual(M.nudge_due(e["now"], e["last"], e["health"]), e["out"], e)
        for e in v["is_damaged"]:
            self.assertEqual(M.is_damaged(e["entry"]), e["out"], e)
        for e in v["as_of"]:
            self.assertEqual(M.as_of(e["in"]), e["out"], e)
        for e in v["cannot_why"]:
            self.assertEqual(M.cannot_why(e["in"]), e["out"], e)
        for e in v["sound_remote"]:
            self.assertEqual(M.sound_remote(e["in"]), e["out"], e)
        for e in v["check_candidates"]:
            self.assertEqual(M.check_candidates(e["entries"]), e["out"], e)
        for e in v["readme_due"]:
            self.assertEqual(M.readme_due(e["sha256"]), e["out"], e)
        r = v["readme"]
        text = M.readme_text()
        self.assertEqual((r["name"], r["text"], r["bytes"]), (M.README, text, len(text.encode("utf-8"))))
        self.assertEqual(hashlib.sha256(text.encode("utf-8")).hexdigest(), r["sha256"])
        self.assertTrue(text.startswith(M.README_FIRST + "\r\n"))
        self.assertTrue(all(ord(ch) < 128 for ch in text), "plain ASCII, so any editor shows it right")
        self.assertNotIn("\n", text.replace("\r\n", ""), "CR LF line ends only")

    def test_iso_seconds_agrees_with_the_calendar(self):
        """The arithmetic in iso_seconds against the library, day by day across leap years and centuries."""
        import calendar
        for year in (1970, 1999, 2000, 2024, 2026, 2100, 2400):
            for month in range(1, 13):
                for day in (1, 15, calendar.monthrange(year, month)[1]):
                    text = "%04d-%02d-%02dT13:14:15Z" % (year, month, day)
                    self.assertEqual(M.iso_seconds(text), calendar.timegm((year, month, day, 13, 14, 15)), text)


# ---------------------------------------------------------------------------------------------- engine helpers

class Base(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        root = Path(self.tmp.name)
        self.home = root / "home"
        self.drive = root / "drive"
        (self.home / "Movies").mkdir(parents=True)
        self.drive.mkdir()
        self.moved_items = []
        self.retry = mock.patch.object(Mmod, "RETRY", (0.05,))
        self.retry.start()

    def tearDown(self):
        self.retry.stop()
        self.tmp.cleanup()

    def make_file(self, rel: str, size: int, seed: int = 1) -> Path:
        p = self.home / rel
        p.parent.mkdir(parents=True, exist_ok=True)
        rnd = hashlib.sha256(str(seed).encode()).digest()
        with open(p, "wb") as fh:
            left = size
            while left > 0:
                block = (rnd * (MB // len(rnd) + 1))[: min(MB, left)]
                fh.write(block)
                rnd = hashlib.sha256(rnd).digest()
                left -= len(block)
        return p

    def item(self, path: Path, tier: int = 3, kind: str = None) -> Item:
        return Item(id=uuid.uuid4().hex[:8], path=str(path), kind=kind or ("dir" if path.is_dir() else "file"),
                    category="big-file", tier=tier, size=0)

    def mover(self, dest_factory=None, **kw) -> Mover:
        m = Mover(self.home, on_item_moved=self.moved_items.append, battery=kw.pop("battery", lambda: (None, None)),
                  keep_awake=False, **kw)
        if dest_factory:
            m._dest_factory = dest_factory
        return m

    def run_move(self, m: Mover, items, rec=None, only=None, timeout=60, dest=None):
        rec = rec or {"kind": "folder", "path": str(self.drive), "label": "Test drive"}
        plan = m.plan(items, rec, None, "Test Mac")
        if dest is not None:
            with mock.patch.object(Mmod, "make_dest", lambda r, p=None: dest):
                m.start(plan["plan"], only)
        else:
            m.start(plan["plan"], only)
        m.wait(timeout)
        return plan, m.state()

    def remote(self, rel_in_home: str) -> Path:
        return self.drive / M.remote_path("Test Mac", rel_in_home)


class Engine(Base):
    def test_whole_move(self):
        a = self.make_file("Movies/a.mov", 9 * MB + 123, 1)
        b = self.make_file("Movies/b.mov", 5 * MB, 2)
        c = self.make_file("Movies/empty.txt", 0, 3)
        sums = {p.name: sha(p) for p in (a, b, c)}
        m = self.mover()
        plan, st = self.run_move(m, [self.item(a), self.item(b), self.item(c)])
        self.assertEqual(plan["files"], 3)
        self.assertTrue(plan["fit"]["fits"])
        self.assertIn("eta", plan)
        self.assertEqual(st["status"], "done", st)
        self.assertEqual(st["moved"], 3)
        for p in (a, b, c):
            self.assertFalse(p.exists(), p)
            r = self.remote("Movies/" + p.name)
            self.assertTrue(r.is_file(), r)
            self.assertEqual(sha(r), sums[p.name])
        index = json.loads((self.drive / M.ROOT / "Test Mac" / M.INDEX).read_text())
        self.assertEqual(sorted(e["remote"] for e in index["files"]), ["Movies/a.mov", "Movies/b.mov", "Movies/empty.txt"])
        marker = json.loads((self.drive / M.ROOT / M.MARKER).read_text())
        self.assertEqual(marker["app"], "ARK Cleanup")
        self.assertEqual(len(m.moved.all()), 3)
        self.assertEqual(len(self.moved_items), 3)
        self.assertFalse(list(self.drive.rglob("*" + M.PART_SUFFIX)))
        self.assertFalse(list(self.drive.rglob(".ark-speedtest")))

    def test_order_is_biggest_first_and_scraps_left_out(self):
        small = self.make_file("Movies/small.bin", 1 * MB, 4)
        big = self.make_file("Movies/big.bin", 6 * MB, 5)
        scrap = self.make_file("Library/Caches/x.cache", 1 * MB, 6)
        m = self.mover()
        plan = m.plan([self.item(small), self.item(big), self.item(scrap, tier=1)],
                      {"kind": "folder", "path": str(self.drive)}, None, "Test Mac")
        self.assertEqual([f["name"] for f in m.plans[plan["plan"]]["files"]], ["big.bin", "small.bin"])
        self.assertEqual(plan["leftOut"]["scraps"], 1)

    def test_folder_item_moves_its_files_and_keeps_the_parent(self):
        self.make_file("Movies/Trip/day1/a.mp4", 2 * MB, 7)
        self.make_file("Movies/Trip/day2/b.mp4", 3 * MB, 8)
        m = self.mover()
        _plan, st = self.run_move(m, [self.item(self.home / "Movies" / "Trip")])
        self.assertEqual(st["status"], "done", st)
        self.assertFalse((self.home / "Movies" / "Trip").exists())
        self.assertTrue((self.home / "Movies").is_dir())
        self.assertTrue(self.remote("Movies/Trip/day2/b.mp4").is_file())

    def test_cut_mid_file_then_resumed(self):
        a = self.make_file("Movies/long.mov", 13 * MB + 7, 9)
        want = sha(a)

        class Flaky(FolderDest):
            cuts = 0

            def open_writer(self, rel, offset, truncate=True):
                w = super().open_writer(rel, offset, truncate)
                if rel.endswith(M.PART_SUFFIX) and Flaky.cuts == 0 and "long.mov" in rel:
                    real = w.write
                    count = {"n": 0}

                    def write(data):
                        count["n"] += 1
                        if count["n"] == 3:
                            Flaky.cuts += 1
                            raise DriveGone()
                        real(data)
                    w.write = write
                return w

        m = self.mover()
        _plan, st = self.run_move(m, [self.item(a)], dest=Flaky(str(self.drive), "Flaky"))
        self.assertEqual(Flaky.cuts, 1)
        self.assertEqual(st["status"], "done", st)
        self.assertEqual(sha(self.remote("Movies/long.mov")), want)
        self.assertFalse(a.exists())

    def test_paused_app_restarted_and_carried_on(self):
        a = self.make_file("Movies/clip.mov", 17 * MB, 10)
        want = sha(a)
        m = self.mover()

        class Pausing(FolderDest):
            def open_writer(self, rel, offset, truncate=True):
                w = super().open_writer(rel, offset, truncate)
                real = w.write
                n = {"c": 0}

                def write(data):
                    real(data)
                    n["c"] += 1
                    if n["c"] == 2 and rel.endswith(M.PART_SUFFIX):
                        m.pause()
                w.write = write
                return w

        plan = m.plan([self.item(a)], {"kind": "folder", "path": str(self.drive), "label": "D"}, None, "Test Mac")
        with mock.patch.object(Mmod, "make_dest", lambda r, p=None: Pausing(str(self.drive), "D")):
            m.start(plan["plan"])
        for _ in range(200):
            if m.state()["status"] == "paused":
                break
            time.sleep(0.05)
        self.assertEqual(m.state()["status"], "paused")
        journal = json.loads(next((self.home / ".ark-cleanup" / "moves").glob("*.json")).read_text())
        self.assertEqual(journal["files"][0]["state"], "copying")
        self.assertEqual(journal["files"][0]["offset"], 2 * M.CHUNK)
        # The app quits here; a new one finds the interrupted move and carries on from the part file.
        m.shutdown(5)
        self.assertFalse(m.thread.is_alive())
        part = self.drive / "ARK Cleanup" / "Test Mac" / "Movies" / M.part_name("clip.mov")
        self.assertEqual(part.stat().st_size, 2 * M.CHUNK)
        m2 = self.mover()
        st = m2.state()
        self.assertTrue(st["interrupted"])
        self.assertEqual(st["status"], "paused")
        m2.resume()
        m2.wait(60)
        self.assertEqual(m2.state()["status"], "done", m2.state())
        self.assertEqual(sha(self.remote("Movies/clip.mov")), want)

    def test_corrupted_chunk_is_repaired(self):
        a = self.make_file("Movies/c.mov", 10 * MB, 11)
        want = sha(a)

        class Corrupting(FolderDest):
            done = False

            def open_writer(self, rel, offset, truncate=True):
                w = super().open_writer(rel, offset, truncate)
                real = w.write
                n = {"c": 0}

                def write(data):
                    n["c"] += 1
                    if n["c"] == 2 and not Corrupting.done and rel.endswith(M.PART_SUFFIX):
                        Corrupting.done = True
                        data = bytes([data[0] ^ 0xFF]) + data[1:]
                    real(data)
                w.write = write
                return w

        m = self.mover()
        _plan, st = self.run_move(m, [self.item(a)], dest=Corrupting(str(self.drive), "C"))
        self.assertTrue(Corrupting.done)
        self.assertEqual(st["status"], "done", st)
        self.assertEqual(sha(self.remote("Movies/c.mov")), want)

    def test_file_changed_during_move_is_kept(self):
        a = self.make_file("Movies/live.mov", 3 * MB, 12)

        class Touching(FolderDest):
            def rename(self, src, dst):
                super().rename(src, dst)
                with open(a, "ab") as fh:
                    fh.write(b"more")

        m = self.mover()
        _plan, st = self.run_move(m, [self.item(a)], dest=Touching(str(self.drive), "T"))
        self.assertTrue(a.exists())
        self.assertEqual(st["files"][0]["state"], "skipped")
        self.assertIn(Mmod.CHANGED, st["files"][0]["text"])
        self.assertEqual(st["moved"], 0)

    def test_name_taken_by_same_and_by_other_content(self):
        a = self.make_file("Movies/same.mov", 2 * MB, 13)
        b = self.make_file("Movies/other.mov", 2 * MB, 14)
        for p, seed in ((a, 13), (b, 99)):
            r = self.remote("Movies/" + p.name)
            r.parent.mkdir(parents=True, exist_ok=True)
            src = self.make_file("tmp/" + p.name, 2 * MB, seed)
            os.replace(src, r)
        m = self.mover()
        _plan, st = self.run_move(m, [self.item(a), self.item(b)])
        self.assertEqual(st["status"], "done", st)
        self.assertFalse(self.remote("Movies/same (2).mov").exists())
        self.assertTrue(self.remote("Movies/other (2).mov").is_file())
        self.assertEqual(len(list(self.remote("Movies/x").parent.glob("*.mov"))), 3)

    def test_link_on_the_drive_is_refused_and_the_original_stays(self):
        """A drive whose device folder is a link back into this Mac (SPEC.md "On the drive", Links) would make the
        original its own "copy", and removing it would lose the file. The move is refused before anything is written."""
        a = self.make_file("Movies/a.mov", 2 * MB, 21)
        before = sha(a)
        (self.drive / M.ROOT).mkdir()
        os.symlink(self.home, self.drive / M.ROOT / M.device_folder("Test Mac"))
        with self.assertRaises(Refused):
            self.run_move(self.mover(), [self.item(a)])
        self.assertTrue(a.is_file())
        self.assertEqual(sha(a), before)

    def test_part_file_planted_as_a_link_is_not_followed(self):
        """A part file on the drive that links to one of the person's files must not truncate or overwrite it."""
        a = self.make_file("Movies/a.mov", 2 * MB, 22)
        victim = self.make_file("Pictures/keep.jpg", 1 * MB, 23)
        before = sha(victim)
        part = self.drive / M.ROOT / M.device_folder("Test Mac") / "Movies" / M.part_name("a.mov")
        part.parent.mkdir(parents=True)
        os.symlink(victim, part)
        _plan, st = self.run_move(self.mover(), [self.item(a)])
        self.assertEqual(sha(victim), before)
        self.assertTrue(a.is_file(), "the original goes only after a real copy was checked")
        self.assertEqual([f["state"] for f in st["files"]], ["failed"], st)

    def test_the_original_itself_is_never_taken_for_its_copy(self):
        a = self.make_file("Movies/a.mov", 1 * MB, 24)
        d = FolderDest(str(self.drive))
        (self.drive / M.ROOT).mkdir()
        os.link(a, self.drive / M.ROOT / "same.mov")                 # the same file under a second name
        shutil.copyfile(a, self.drive / M.ROOT / "copy.mov")          # a real copy
        self.assertTrue(d.is_original(M.ROOT + "/same.mov", str(a)))
        self.assertFalse(d.is_original(M.ROOT + "/copy.mov", str(a)))
        self.assertFalse(d.is_original(M.ROOT + "/missing.mov", str(a)))

    def test_full_drive_stops_cleanly(self):
        a = self.make_file("Movies/a.mov", 9 * MB, 15)
        b = self.make_file("Movies/b.mov", 5 * MB, 16)

        class Full(FolderDest):
            def open_writer(self, rel, offset, truncate=True):
                w = super().open_writer(rel, offset, truncate)
                if rel.endswith(M.PART_SUFFIX):
                    real = w.write
                    n = {"c": 0}

                    def write(data):
                        n["c"] += 1
                        if n["c"] == 2:
                            raise DriveFull()
                        real(data)
                    w.write = write
                return w

        m = self.mover()
        _plan, st = self.run_move(m, [self.item(a), self.item(b)], dest=Full(str(self.drive), "F"))
        self.assertEqual(st["status"], "failed")
        self.assertTrue(a.exists() and b.exists())
        self.assertEqual({f["state"] for f in st["files"]}, {"failed", "skipped"})
        self.assertIn("the drive is full", st["reasons"])
        self.assertFalse(list(self.drive.rglob("*" + M.PART_SUFFIX)))

    def test_fat32_file_over_4gb_is_skipped(self):
        big = self.home / "Movies" / "huge.mkv"
        with open(big, "wb") as fh:
            fh.truncate(M.FAT_LIMIT + 1)     # sparse: takes no room
        small = self.make_file("Movies/small.mkv", 1 * MB, 17)
        m = self.mover()
        rec = {"kind": "folder", "path": str(self.drive), "label": "USB", "fs": "msdos"}
        with mock.patch.object(Mmod, "probe", lambda d: {"writeBps": 50e6, "readBps": 80e6, "perFileS": 0.01, "measured": ""}):
            plan, st = self.run_move(m, [self.item(big), self.item(small)], rec=rec)
        self.assertEqual(plan["fit"]["tooBig"], [Mmod.file_id(str(big))])
        states = {f["name"]: f for f in st["files"]}
        self.assertEqual(states["huge.mkv"]["state"], "skipped")
        self.assertIn("FAT32", states["huge.mkv"]["text"])
        self.assertEqual(states["small.mkv"]["state"], "done")
        self.assertTrue(big.exists())

    def test_stop_keeps_the_rest_here(self):
        a = self.make_file("Movies/a.mov", 12 * MB, 18)
        m = self.mover()

        class Slow(FolderDest):
            def open_writer(self, rel, offset, truncate=True):
                w = super().open_writer(rel, offset, truncate)
                real = w.write

                def write(data):
                    real(data)
                    if rel.endswith(M.PART_SUFFIX):
                        m.stop()
                w.write = write
                return w

        _plan, st = self.run_move(m, [self.item(a)], dest=Slow(str(self.drive), "S"))
        self.assertEqual(st["status"], "stopped")
        self.assertTrue(a.exists())
        self.assertFalse(list(self.drive.rglob("*" + M.PART_SUFFIX)))

    def test_bring_back(self):
        a = self.make_file("Movies/back.mov", 4 * MB, 19)
        want, mtime = sha(a), os.stat(a).st_mtime
        m = self.mover()
        with mock.patch.object(Mmod.FolderDest, "connect", lambda self: None):
            self.run_move(m, [self.item(a)])
        self.assertFalse(a.exists())
        rec = m.moved.all()[0]
        out = m.bring_back(rec["id"])
        self.assertEqual(out["path"], str(a))
        self.assertEqual(sha(a), want)
        self.assertAlmostEqual(os.stat(a).st_mtime, mtime, delta=0.01)
        self.assertTrue(m.moved.get(rec["id"])["broughtBack"])
        self.assertTrue(self.remote("Movies/back.mov").is_file())

    def test_low_battery_pauses(self):
        a = self.make_file("Movies/bat.mov", 6 * MB, 20)
        m = self.mover(battery=lambda: (8, False))
        plan = m.plan([self.item(a)], {"kind": "folder", "path": str(self.drive)}, None, "Test Mac")
        m.start(plan["plan"])
        for _ in range(100):
            if m.state()["status"] == "paused":
                break
            time.sleep(0.05)
        st = m.state()
        self.assertEqual(st["status"], "paused")
        self.assertEqual(st["advice"], [Mmod.PAUSED_BATTERY])
        m.battery = lambda: (60, True)
        m._wake.set()
        m.wait(30)
        self.assertEqual(m.state()["status"], "done")


class Guard(unittest.TestCase):
    def test_public_address_refused_before_any_packet(self):
        with mock.patch("socket.create_connection") as conn:
            with self.assertRaises(NotHome):
                FtpDest("8.8.8.8", 21, "u", "p").connect()
            conn.assert_not_called()

    def test_name_that_resolves_outside_is_refused(self):
        fake = [(socket.AF_INET, socket.SOCK_STREAM, 6, "", ("192.168.1.2", 21)),
                (socket.AF_INET, socket.SOCK_STREAM, 6, "", ("93.184.216.34", 21))]
        with mock.patch("socket.getaddrinfo", return_value=fake):
            with self.assertRaises(NotHome):
                Dmod.check_home("nas.example", 21)

    def test_home_name_accepted(self):
        fake = [(socket.AF_INET, socket.SOCK_STREAM, 6, "", ("192.168.1.2", 21))]
        with mock.patch("socket.getaddrinfo", return_value=fake):
            self.assertEqual(Dmod.check_home("nas.local", 21), ["192.168.1.2"])

    def test_passive_reply_address_is_ignored(self):
        f = Dmod._PlainFTP()
        f.sock = mock.Mock()
        f.sock.getpeername.return_value = ("192.168.1.1", 21)
        f.af = socket.AF_INET
        replies = iter([ftplib.error_perm("500 EPSV not understood"), "227 Entering Passive Mode (8,8,8,8,117,48)."])

        def send(cmd):
            r = next(replies)
            if isinstance(r, Exception):
                raise r
            return r
        f.sendcmd = send
        self.assertEqual(f.makepasv(), ("192.168.1.1", 30000))

    def test_beyond_home_certificate_is_judged_before_the_sign_in(self):
        """A server beyond home whose certificate cannot be checked, or is not the one the person accepted, never
        receives the user name or password: server_trust runs between the TLS handshake and the sign-in."""
        logins = []

        def auth(conn):
            if conn.context.verify_mode == ssl.CERT_REQUIRED:
                raise ssl.SSLCertVerificationError("self-signed certificate")
            return "234 AUTH TLS OK"

        with mock.patch.object(Dmod._TlsFTP, "connect", lambda self, *a, **k: "220 hello"), \
                mock.patch.object(Dmod._TlsFTP, "auth", auth), \
                mock.patch.object(Dmod._TlsFTP, "login", lambda self, user="", passwd="", *a: logins.append(user)), \
                mock.patch.object(Dmod._TlsFTP, "prot_p", lambda self: "200 PROT P"), \
                mock.patch.object(Dmod._TlsFTP, "set_pasv", lambda self, on: None), \
                mock.patch.object(Dmod._TlsFTP, "fingerprint", lambda self: "ab" * 32), \
                mock.patch.object(Dmod._TlsFTP, "close", lambda self: None):
            for pin, refusal in ((None, AskCert), ("cd" * 32, CertChanged)):
                d = FtpDest("files.example.com", 21, "alice", "s3cret", "/", beyond=True, pin=pin)
                d.is_home = lambda host, port=0: False
                with self.assertRaises(refusal):
                    d.connect()
                self.assertEqual(logins, [], "the sign-in was sent before the certificate was judged")


@unittest.skipUnless(rig_up(), "test drive not running (move-spec/test-drive/rig.sh up)")
class FtpRig(Base):
    def rec(self, tls=None):
        base = "/drive/mac-" + uuid.uuid4().hex[:8]
        return {"kind": "ftp", "host": RIG[0], "port": RIG[1], "user": RIG[2], "base": base, "label": "Rig", "tls": tls}

    def fetch(self, rec, rel) -> str:
        f = ftplib.FTP()
        f.connect(RIG[0], RIG[1], timeout=10)
        f.login(RIG[2], RIG[3])
        buf = io.BytesIO()
        f.retrbinary("RETR " + rec["base"] + "/" + rel, buf.write)
        f.quit()
        return hashlib.sha256(buf.getvalue()).hexdigest()

    def test_move_over_ftps(self):
        a = self.make_file("Movies/ftp.mov", 9 * MB + 5, 21)
        want = sha(a)
        rec = self.rec()
        m = self.mover()
        plan = m.plan([self.item(a)], rec, RIG[3], "Test Mac")
        self.assertTrue(plan["tls"])
        self.assertEqual(plan["free"], -1)
        self.assertTrue(plan["fit"]["unknown"])
        m.start(plan["plan"], None, RIG[3])
        m.wait(120)
        st = m.state()
        self.assertEqual(st["status"], "done", st)
        self.assertFalse(a.exists())
        self.assertEqual(self.fetch(rec, M.remote_path("Test Mac", "Movies/ftp.mov")), want)

    def test_cut_mid_file_over_plain_ftp_then_resumed(self):
        a = self.make_file("Movies/cut.mov", 14 * MB, 22)
        want = sha(a)
        rec = self.rec(tls=False)

        class Cutting(FtpDest):
            cuts = 0

            def open_writer(self, rel, offset, truncate=True):
                w = super().open_writer(rel, offset, truncate)
                if Cutting.cuts == 0 and rel.endswith(M.PART_SUFFIX):
                    real = w.write
                    n = {"c": 0}

                    def write(data):
                        n["c"] += 1
                        if n["c"] == 3:
                            Cutting.cuts += 1
                            w.conn.close()
                            self.close()
                            raise DriveGone()
                        real(data)
                    w.write = write
                return w

        m = self.mover()
        plan = m.plan([self.item(a)], rec, RIG[3], "Test Mac")
        dest = Cutting(RIG[0], RIG[1], RIG[2], RIG[3], plan["drive"]["base"], "Rig", False)
        with mock.patch.object(Mmod, "make_dest", lambda r, p=None: dest):
            m.start(plan["plan"], None, RIG[3])
        m.wait(120)
        st = m.state()
        self.assertEqual(Cutting.cuts, 1)
        self.assertEqual(st["status"], "done", st)
        self.assertEqual(self.fetch(rec, M.remote_path("Test Mac", "Movies/cut.mov")), want)

    def test_wrong_password(self):
        a = self.make_file("Movies/x.mov", 1 * MB, 23)
        m = self.mover()
        with self.assertRaises(Dmod.SignIn):
            m.plan([self.item(a)], self.rec(), "wrong", "Test Mac")


def ftp_rmtree(f: ftplib.FTP, path: str) -> None:
    """Remove a folder and everything in it from the test drive (vsftpd's LIST), so tests leave nothing behind."""
    lines: list = []
    try:
        f.sendcmd("SITE CHMOD 755 " + path)       # a test may have left it read-only
        f.cwd(path)
        f.retrlines("LIST -a", lines.append)       # of the folder just entered: names with spaces stay whole
    except ftplib.error_perm:
        return
    for ln in lines:
        parts = ln.split(None, 8)
        if len(parts) < 9 or parts[8] in (".", ".."):
            continue
        child = path + "/" + parts[8]
        if ln.startswith("d"):
            ftp_rmtree(f, child)
        else:
            try:
                f.delete(child)
            except ftplib.error_perm:
                pass
    f.cwd("/")
    try:
        f.rmd(path)
    except ftplib.error_perm:
        pass


@unittest.skipUnless(rig_up(), "test drive not running (move-spec/test-drive/rig.sh up)")
class FtpFolders(unittest.TestCase):
    """SPEC.md "The person chooses the folder", against the test drive's FTP (vsftpd: LIST, no MLSD)."""

    def setUp(self):
        self.top = "/drive/folders-" + uuid.uuid4().hex[:8]
        f = self.raw()
        for d in ("", "/Photos", "/b-second", "/.hidden", "/ARK Cleanup", "/Älbum", "/two  spaces"):
            f.mkd(self.top + d)
        f.storbinary("STOR " + self.top + "/a-file.txt", io.BytesIO(b"not a folder"))
        f.quit()
        self.dest = FtpDest(RIG[0], RIG[1], RIG[2], RIG[3], "/", "Rig")
        self.dest.connect()

    def tearDown(self):
        self.dest.close()
        f = self.raw()
        ftp_rmtree(f, self.top)
        f.quit()

    def raw(self):
        f = ftplib.FTP()
        f.connect(RIG[0], RIG[1], timeout=10)
        f.login(RIG[2], RIG[3])
        return f

    def test_list_hides_dot_names_and_ark_cleanup_and_says_it_is_there(self):
        names, here = self.dest.folders(self.top)
        self.assertEqual(names, sorted(["Photos", "b-second", "Älbum", "two  spaces"], key=lambda n: (n.casefold(), n)))
        self.assertTrue(here)
        self.assertEqual(self.dest.folders(self.top + "/Photos"), ([], False))
        self.assertEqual(self.dest.where(), "/")
        with self.assertRaises(Dmod.NoFolder) as e:
            self.dest.folders(self.top + "/not-here")
        self.assertEqual(str(e.exception), "That folder is not on Rig any more.")

    def test_new_folder_is_made_and_a_bad_name_is_refused(self):
        made = Dmod.make_ftp_folder(self.dest, self.top + "/Photos", "Holiday 2026")
        self.assertEqual(made, self.top + "/Photos/Holiday 2026")
        self.assertEqual(self.dest.folders(self.top + "/Photos"), (["Holiday 2026"], False))
        self.assertEqual(Dmod.make_ftp_folder(self.dest, self.top + "/Photos", "Holiday 2026"), made)   # already there
        for bad in ("", ".x", "a/b", "ARK Cleanup", "end."):
            with self.assertRaises(Dmod.MoveError, msg=bad):
                Dmod.make_ftp_folder(self.dest, self.top, bad)

    def test_use_this_folder_makes_ark_cleanup_there_or_finds_it(self):
        folder = self.top + "/b-second"
        self.assertEqual(Dmod.use_ftp_folder(self.dest, folder), folder)
        self.assertTrue(self.dest.folders(folder)[1])
        self.assertEqual(Dmod.use_ftp_folder(self.dest, folder), folder)     # second time: found, not made again
        self.assertEqual(Dmod.use_ftp_folder(self.dest, self.top), self.top)  # ARK Cleanup was there already

    def test_use_this_folder_where_nothing_may_be_written_keeps_the_person_there(self):
        locked = self.top + "/Photos"
        f = self.raw()
        try:
            f.sendcmd("SITE CHMOD 555 " + locked)
        except ftplib.error_perm:
            f.quit()
            self.skipTest("this FTP server does not allow SITE CHMOD")
        try:
            with self.assertRaises(Dmod.Refused) as e:
                Dmod.use_ftp_folder(self.dest, locked)
            self.assertEqual(str(e.exception), Dmod.NOT_HERE)
            with self.assertRaises(Dmod.Refused):
                Dmod.make_ftp_folder(self.dest, locked, "Inside")
            self.assertEqual(self.dest.folders(locked), ([], False), "nothing was made")
        finally:
            f.sendcmd("SITE CHMOD 755 " + locked)
            f.quit()


if __name__ == "__main__":
    unittest.main()
