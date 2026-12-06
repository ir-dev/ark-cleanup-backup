#!/usr/bin/env python3
"""Write the "Move to a drive" test vectors into every app.

The answers come from the reference rules in mac-cleanup/ark_cleanup/movecore.py. Each app's tests read its own copy,
so a port (C#, Kotlin) that drifts from the reference fails its tests.

    python3 move-spec/make_vectors.py           write move-spec/vectors.json and the copies
    python3 move-spec/make_vectors.py --check   fail if any copy is missing or out of date (no writing)
"""
from __future__ import annotations

import json
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(REPO / "mac-cleanup"))

from ark_cleanup import movecore as M  # noqa: E402

COPIES = [
    REPO / "move-spec" / "vectors.json",
    REPO / "mac-cleanup" / "tests" / "move_vectors.json",
    REPO / "win-cleanup" / "tests" / "ArkCleanup.Core.Tests" / "move-vectors.json",
    REPO / "android-cleanup" / "android-app" / "app" / "src" / "test" / "resources" / "move-vectors.json",
]

GB = 1_000_000_000
MiB = 1024 * 1024

HOME = [
    "192.168.0.1", "192.168.255.255", "10.0.2.2", "10.255.255.254", "172.16.0.1", "172.31.255.255",
    "172.15.255.255", "172.32.0.1", "169.254.10.20", "127.0.0.1", "8.8.8.8", "1.1.1.1", "100.64.0.1",
    "0.0.0.0", "255.255.255.255", "224.0.0.251", "192.169.0.1", " 192.168.1.5 ",
    # Only plain dotted quads: no short forms, leading zeros or hex, which some parsers read differently.
    "192.168.01.1", "127.1", "0x7f.0.0.1", "192.168.1", "192.168.1.300", "192.168.1.1.1",
    "::1", "fe80::1", "fe80::1%en0", "[fe80::abcd]", "fd12:3456:789a::1", "fc00::1", "2001:4860:4860::8888",
    "::ffff:192.168.1.10", "::ffff:8.8.8.8", "ff02::fb",
    "nas.local", "router", "", "localhost",
]

NAMES = [
    "photo.jpg", "a:b*c?.txt", "trailing. ", "dots...", "...", ".", "..", "", "CON", "con.txt", "Com1.tar.gz",
    "COM10.txt", "console.log", "lpt9", "nul.", ".hidden", "tab\there", "new\nline", 'quote"d<>|',
    "back\\slash/fwd", "Ünïcödé — ok.mp4", "emoji \U0001F600.png",
    "a" * 250 + ".mp4", "b" * 250, "c" * 190 + "." + "x" * 30, "g" * 198 + "  " + "h" * 5,
    "\U0001F600" * 205 + ".jpg", "\U0001F600" * 201, " leading space.txt",
]

REMOTE = [
    ("Pixel 8", "DCIM/Camera/VID_1.mp4"),
    ("Alex's MacBook Pro", "Movies/holiday.mov"),
    ("", "Downloads/x.zip"),
    ("   ", "a"),
    ("PC:1", "Videos//clip.mp4"),
    ("Phone", "../../etc/passwd"),
    ("Phone", "Other\\D\\Videos\\a.mp4"),
    ("Phone", ""),
    ("Phone", "Music/AUX.mp3"),
    ("Phone.", "x"),
    ("Galaxy S24", "/storage/emulated/0/Movies/a.mp4"),
]

COLLIDE = [("clip.mp4", 2), ("archive.tar.gz", 3), ("README", 2), (".hidden", 2), ("a b.c d.mov", 10)]

RESUME = [
    (0, 100, M.CHUNK), (8 * MiB, 9_000_000, M.CHUNK), (12 * MiB, 10_000_000, M.CHUNK), (5_000_000, -1, M.CHUNK),
    (4 * MiB, 4 * MiB, M.CHUNK), (-5, 100, M.CHUNK), (10, 10, 0), (100 * MiB, 100 * MiB + 7, M.CHUNK),
    (3 * MiB, 3 * MiB, M.CHUNK),
]

COUNT = [0, 1, M.CHUNK, M.CHUNK + 1, GB, -3]

FIT = [
    (1_000_000, [("a", 300_000), ("b", 200_000)], None),
    (18 * GB, [("v1", 10 * GB), ("v2", 8 * GB), ("v3", 5 * GB), ("v4", 2 * GB)], "NTFS"),
    (100 * GB, [("big", 5 * GB), ("small", 1 * GB), ("exact", M.FAT_LIMIT)], "FAT32"),
    (-1, [("x", 10), ("y", 20)], None),
    (1000, [("b", 300), ("a", 300), ("c", 500)], ""),
    (0, [], None),
    (10 * GB, [("big", 5 * GB)], "exFAT"),
    (10 * GB, [("big", 5 * GB), ("s", 1)], "msdos"),
    (500, [("one", 1000)], "vfat"),
]

TIGHT = [
    (400 * MiB, 64 * GB), (600 * MiB, 64 * GB), (2 * GB, 64 * GB), (600 * MiB, 0),
    (524_288_000, 10 * GB), (524_287_999, 10 * GB), (5 * GB, 256 * GB), (6 * GB, 256 * GB),
]

ESTIMATE = [
    (38 * GB, 30, 11e6, 25e6, 0.4, True, 0.0),
    (1 * GB, 1, 0, 25e6, 0.4, True, 0.0),
    (1 * GB, 1, 50e6, 0, 0.0, False, 0.0),
    (1 * GB, 1, 50e6, 0, 0.0, True, 0.0),
    (6 * GB, 3, 20e6, 40e6, 1.0, True, 0.9),
    (123_456_789, 7, 3.3e6, 9.1e6, 0.25, True, 0.25),
    (0, 0, 10e6, 10e6, 0.3, True, 0.05),
    (750 * MiB, 120, 2.5e6, 6e6, 0.8, True, 0.33),
]

ETA = [(0, 30), (50, 59), (55, 60), (600, 660), (2400, 3300), (3000, 3599), (3300, 3600), (3900, 5400),
       (7200, 7200), (4737, 5485), (59, 61), (86399, 90000)]

DIAG = [
    {},
    {"rssi": -75},
    {"rssi": -60, "band": "2.4"},
    {"rssi": -55, "linkMbps": 866, "throughputBps": 5e6},
    {"rssi": -55, "linkMbps": 866, "throughputBps": 20e6},
    {"stalledSeconds": 25, "rssi": -80, "linkMbps": 866, "throughputBps": 1},
    {"battery": 15, "charging": False},
    {"battery": 15, "charging": True},
    {"hot": True},
    {"band": "2.4", "rssi": -72},
    {"stalledSeconds": 0, "rssi": -50, "linkMbps": 72, "band": "2.4", "throughputBps": 1e6, "battery": 19,
     "charging": False, "hot": True},
    {"stalledSeconds": 19.9, "linkMbps": 0, "throughputBps": 1},
    {"rssi": -70, "linkMbps": 100, "throughputBps": 1_874_999},
    {"linkMbps": 100, "throughputBps": 1_875_000},
]

PAUSE = [(10, False), (11, False), (5, True), (None, False), (0, None)]

# ---- second round (2026-12-03): servers beyond home, Back up by itself, Make room, Bring everything back, clouds

FP = "ab" * 32
TRUST = [   # home, tls, cert_ok, fingerprint, pinned, plain_ok
    (True, True, False, None, None, False), (True, False, False, None, None, False),
    (True, True, False, FP, "cd" * 32, False),
    (False, False, False, None, None, False), (False, False, False, None, None, True),
    (False, True, True, FP, None, False), (False, True, True, FP, "cd" * 32, False),
    (False, True, False, FP, None, False), (False, True, False, FP, FP, False),
    (False, True, False, FP.upper(), " " + FP + " ", False), (False, True, False, FP, "cd" * 32, False),
    (False, True, False, None, FP, False), (False, True, False, FP, None, True), (False, True, False, FP, "", False),
]

MEMORY = ["IMG_1.JPG", "clip.mp4", "a.heic", "notes.txt", ".hidden.jpg", "archive.tar.gz", "noext", "", "raw.DNG",
          "movie.MoV", "song.mp3", "photo.jpeg.bak", ".jpg", "x.webp", "scan.pdf", "weird.Cr3", "a.b.c.png"]

MAY_RUN = [
    {}, {"charging": True, "battery": 5}, {"charging": False, "battery": 90},
    {"charging": False, "battery": 90, "onBattery": True}, {"charging": False, "battery": 39, "onBattery": True},
    {"charging": False, "battery": 40, "onBattery": True}, {"charging": False, "onBattery": True},
    {"charging": False, "battery": 90, "onBattery": True, "saver": True}, {"charging": True, "saver": True},
    {"hot": True, "charging": True}, {"charging": True, "online": False}, {"charging": True, "online": False, "local": True},
    {"charging": True, "metered": True}, {"charging": True, "metered": True, "onMetered": True},
    {"charging": True, "metered": True, "local": True}, {"battery": 80}, {"charging": None, "battery": None, "online": True},
    {"charging": False, "battery": 10, "hot": True, "online": False},
    {"charging": False, "battery": 90, "onBattery": True, "metered": True},
]

RETRY = [-1, 0, 1, 2, 3, 4, 5, 6, 7, 30, 1000]
DUE = [(1000, None, 0), (5000, 1400, 0), (5000, 1401, 0), (5000, 4000, 1), (5000, 4100, 1), (5000, 4101, 1),
       (10000, 6400, 2), (10000, 6401, 2), (100, 5000, 0), (100000, 78400, 9), (100000, 78401, 9)]

NOW = 1_800_000_000_000
BACKUP = [   # files (id, source, name, size, mtime), index (source, size, mtime), now, kinds
    ([("a", "/p/a.jpg", "a.jpg", 10, NOW - 10_000_000), ("b", "/p/b.mp4", "b.mp4", 20, NOW - 5_000_000),
      ("c", "/p/notes.txt", "notes.txt", 5, NOW - 9_000_000), ("d", "/p/.thumb.jpg", ".thumb.jpg", 1, NOW - 9_000_000),
      ("e", "/p/new.jpg", "new.jpg", 7, NOW - 60_000), ("f", "/p/edge.jpg", "edge.jpg", 7, NOW - 120_000),
      ("g", "/p/future.jpg", "future.jpg", 7, NOW + 5_000), ("h", "/p/just.jpg", "just.jpg", 7, NOW)],
     [("/p/a.jpg", 10, NOW - 10_000_000)], NOW, "memories"),
    ([("a", "/p/a.jpg", "a.jpg", 10, 100), ("b", "/p/b.mp4", "b.mp4", 20, 100), ("c", "/p/c.txt", "c.txt", 5, 300)],
     [("/p/a.jpg", 11, 100), ("/p/b.mp4", 20, 101)], NOW, "all"),
    ([("a", "/p/a.jpg", "a.jpg", 10, 100)], [("/p/a.jpg", 10, 100), ("/q/a.jpg", 10, 100)], NOW, "memories"),
    ([("z", "/p/z.jpg", "z.jpg", 1, 500), ("y", "/p/y.jpg", "y.jpg", 1, 500), ("x", "/p/x.jpg", "x.jpg", 1, 900)],
     [], NOW, "memories"),
    ([], [("/p/a.jpg", 10, 100)], NOW, "memories"),
]

GiB = 1024 ** 3
DAY = 86_400_000
ROOMS = [0, -1, 8 * GiB, 20 * GiB, 64 * GiB, 128 * GiB, 512 * GiB]
FREE_UP = [   # entries (id, size, safe), rule, now, free, total
    ([("a", GiB, NOW - 31 * DAY), ("b", GiB, NOW - 30 * DAY), ("c", GiB, NOW - 30 * DAY + 1), ("d", GiB, NOW)], "age", NOW, 50 * GiB, 128 * GiB),
    ([("a", GiB, NOW - 31 * DAY)], "never", NOW, 0, 128 * GiB),
    ([("a", GiB, NOW - 31 * DAY)], "nonsense", NOW, 0, 128 * GiB),
    ([("a", 3 * GiB, NOW - 5 * DAY), ("b", 3 * GiB, NOW - 4 * DAY), ("c", 3 * GiB, NOW - 3 * DAY), ("d", 30 * GiB, NOW - DAY + 1),
      ("e", 9 * GiB, NOW - 2 * DAY)], "tight", NOW, 10 * GiB, 128 * GiB),
    ([("a", 3 * GiB, NOW - 5 * DAY)], "tight", NOW, 13 * GiB, 128 * GiB),
    ([("a", 3 * GiB, NOW - 5 * DAY), ("b", 3 * GiB, NOW - 5 * DAY)], "tight", NOW, GiB, 16 * GiB),
    ([("b", GiB, NOW - 40 * DAY), ("a", GiB, NOW - 40 * DAY)], "age", NOW, 0, 0),
    ([("a", GiB, NOW - 2 * DAY), ("b", GiB, NOW - 3 * DAY)], "tight", NOW, GiB, 0),
    ([], "tight", NOW, 0, 64 * GiB),
    ([("c", GiB, NOW), ("a", GiB, NOW - 31 * DAY), ("b", 2 * GiB, NOW), ("d", GiB, NOW + 5_000)], "moved", NOW, 50 * GiB, 128 * GiB),
    ([("a", GiB, NOW - 2 * DAY)], "moved", NOW, 0, 0),
    ([], "moved", NOW, 0, 64 * GiB),
]

RESTORE_REL = ["DCIM/Camera/x.mp4", "Other/D/Videos/a.mp4", "../../etc/passwd", "", "a//b/./c", "Other", "Movies\\clip.mov",
               "Others/x", "/lead/slash", "..", "Other/../x",
               "Library/LaunchAgents/evil.plist", "library/x",
               "AppData/Roaming/Microsoft/Windows/Start Menu/Programs/Startup/a.lnk", "Android/data/x",
               "Pictures/.hidden/a.jpg", ".ssh/authorized_keys", "Pictures/a.jpg/.x", "Documents/Library/ok.txt",
               "ARK Cleanup restored/Other/x", "Pictures/..hidden", "Application Data/x"]
RESTORE = [
    [("DCIM/a.jpg", "/s/DCIM/a.jpg", 100, "2026-12-01T00:00:00Z"), ("DCIM/a (2).jpg", "/s/DCIM/a.jpg", 200, "2026-12-02T00:00:00Z"),
     ("DCIM/b.jpg", "/s/DCIM/b.jpg", 50, "2026-12-01T00:00:00Z")],
    [("x (2).mov", "/s/x.mov", 100, "2026-12-02T00:00:00Z"), ("x.mov", "/s/x.mov", 100, "2026-12-01T00:00:00Z")],
    [("x.mov", "/s/x.mov", 100, "2026-12-01T00:00:00Z"), ("x (2).mov", "/s/x.mov", 100, "2026-12-01T00:00:00Z")],
    [("only.bin", "", 1, ""), ("other.bin", "", 2, "")],
    [],
]


FOLDER_NAMES = ["Backups", "My photos 2026", "", " lead", "trail ", "a/b", "a\\b", ".hidden", ".", "..", "dots.",
                "ARK Cleanup", "ark cleanup", "x" * 120, "x" * 121, "tab\there", "del\x7f", "Fotos é ünï", "日本語",
                "a.b", "-dash", "con"]
FTP_FOLDER = [("/", ""), ("", ""), ("/", "Backups"), ("/sda1", ""), ("/sda1/", ".."), ("/sda1", ".."), ("/", ".."),
              ("", ".."), ("//a//b/", ""), ("/a/./b/../c", ""), ("/a/../../..", ""), ("\\a\\b", ""),
              ("/a", "b/c"), ("/a", ".x"), ("/a", "ARK Cleanup"), ("/a", "ark CLEANUP"), ("/a b/c", "d e"), ("/a", "."),
              ("a/b", "c"), ("/a", "dots."), ("/a", " lead"), ("/a", "tab\there"), ("/a", "a\\b"), ("/", "日本語")]

CLEAN_TARGET = [" Work / Client X/ ", "", "/", "//", "  ", "Pictures", "a//b", "a/ b /c", "x\\y", "\tTab\t/x",
                "\u00a0nbsp\u00a0", "日本語 / 写真", "/lead", "trail/"]
TARGET_PROBLEM = ["", "Work", "Work/Client X", "ARK Cleanup", "ark cleanup/x", "x/ARK CLEANUP", "ARK Cleanup restored",
                  ".hidden", "a/.b", "dots.", "a:b", "a*b", "a?b", "a\"b", "a<b", "a>b", "a|b", "a\\b", "x" * 120,
                  "x" * 121, "tab\there", "Fotos é ünï", "日本語/写真", "con", "Con/x", "a/con.txt", "-dash", "a.b",
                  "x" * 200 + "/y"]


def pattern(n: int) -> bytes:
    """n bytes every port can make: byte i is (i * 7 + 3) mod 256."""
    return bytes((i * 7 + 3) % 256 for i in range(n))


QUICK_TEXT = ["", "a", "hello world", "ARK Cleanup", "The quick brown fox jumps over the lazy dog"]
QUICK_PATTERN = [1, 19, 20, 21, 159, 160, 161, 320, 4096, 65537, 300000]
DROPBOX = [[], ["00" * 32], ["e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"],
           ["ab" * 32, "cd" * 32, "ef" * 32]]


def build() -> dict:
    return {
        "about": "Generated by move-spec/make_vectors.py from mac-cleanup/ark_cleanup/movecore.py. Do not edit.",
        "version": 2,
        "constants": {"chunk": M.CHUNK, "fatLimit": M.FAT_LIMIT, "tightBytes": M.TIGHT_BYTES, "root": M.ROOT,
                      "marker": M.MARKER, "index": M.INDEX, "partSuffix": M.PART_SUFFIX},
        "is_home_address": [{"in": a, "out": M.is_home_address(a)} for a in HOME],
        "safe_name": [{"in": n, "out": M.safe_name(n)} for n in NAMES],
        "remote_path": [{"device": d, "relative": r, "out": M.remote_path(d, r)} for d, r in REMOTE],
        "collision_name": [{"name": n, "n": k, "out": M.collision_name(n, k)} for n, k in COLLIDE],
        "part_name": [{"in": n, "out": M.part_name(n)} for n in ("clip.mp4", "README", ".hidden")],
        "resume_from": [{"journal": j, "part": p, "chunk": c, "out": M.resume_from(j, p, c)} for j, p, c in RESUME],
        "chunk_count": [{"size": s, "out": M.chunk_count(s)} for s in COUNT],
        "fit_check": [{"free": f, "items": [{"id": i, "size": s} for i, s in items], "fs": fs,
                       "out": M.fit_check(f, [{"id": i, "size": s} for i, s in items], fs)} for f, items, fs in FIT],
        "device_space_tight": [{"free": f, "total": t, "out": M.device_space_tight(f, t)} for f, t in TIGHT],
        "estimate": [{"bytes": b, "files": n, "write": w, "read": r, "perFile": p, "verify": v, "cv": cv,
                      "out": M.estimate(b, n, w, r, p, v, cv)} for b, n, w, r, p, v, cv in ESTIMATE],
        "eta_text": [{"low": lo, "high": hi, "out": M.eta_text(lo, hi)} for lo, hi in ETA],
        "diagnose": [{"in": d, "out": M.diagnose(d)} for d in DIAG],
        "should_pause": [{"battery": b, "charging": c, "out": M.should_pause(b, c)} for b, c in PAUSE],
        "constants2": {"autoEvery": M.AUTO_EVERY, "autoRetryFirst": M.AUTO_RETRY_FIRST, "autoRetryMax": M.AUTO_RETRY_MAX,
                       "autoBattery": M.AUTO_BATTERY, "settleMs": M.SETTLE_MS, "roomDays": M.ROOM_DAYS,
                       "roomFloor": M.ROOM_FLOOR, "roomGoal": M.ROOM_GOAL, "restored": M.RESTORED},
        "server_trust": [{"home": h, "tls": t, "certOk": c, "fingerprint": f, "pinned": p, "plainOk": k,
                          "out": M.server_trust(h, t, c, f, p, k)} for h, t, c, f, p, k in TRUST],
        "is_memory": [{"in": n, "out": M.is_memory(n)} for n in MEMORY],
        "auto_may_run": [{"in": d, "out": M.auto_may_run(d)} for d in MAY_RUN],
        "auto_retry_seconds": [{"failures": n, "out": M.auto_retry_seconds(n)} for n in RETRY],
        "auto_due": [{"now": n, "lastTry": t, "failures": f, "out": M.auto_due(n, t, f)} for n, t, f in DUE],
        "backup_pick": [(lambda fs, ix: {"files": fs, "index": ix, "now": now, "kinds": kinds,
                                         "out": M.backup_pick(fs, ix, now, kinds)})(
            [{"id": i, "source": s, "name": n, "size": z, "mtime": m} for i, s, n, z, m in files],
            [{"source": s, "size": z, "mtime": m} for s, z, m in index]) for files, index, now, kinds in BACKUP],
        "room": [{"total": t, "floor": M.room_floor(t), "goal": M.room_goal(t)} for t in ROOMS],
        "free_up_pick": [(lambda es: {"entries": es, "rule": rule, "now": now, "free": free, "total": total,
                                      "out": M.free_up_pick(es, rule, now, free, total)})(
            [{"id": i, "size": z, "safe": t} for i, z, t in entries]) for entries, rule, now, free, total in FREE_UP],
        "restore_relative": [{"in": b, "out": M.restore_relative(b)} for b in RESTORE_REL],
        "restore_pick": [(lambda es: {"entries": es, "out": M.restore_pick(es)})(
            [{"remote": r, "source": s, "mtime": m, "moved": d} for r, s, m, d in entries]) for entries in RESTORE],
        "folder_name_ok": [{"in": n, "out": M.folder_name_ok(n)} for n in FOLDER_NAMES],
        "ftp_folder": [{"cwd": c, "name": n, "out": M.ftp_folder(c, n)} for c, n in FTP_FOLDER],
        "clean_target": [{"in": t, "out": M.clean_target(t)} for t in CLEAN_TARGET],
        "target_problem": [{"in": t, "out": M.target_problem(t)} for t in TARGET_PROBLEM],
        "dropbox_content_hash": [{"chunks": c, "out": M.dropbox_content_hash(c)} for c in DROPBOX],
        "quick_xor_hash": (
            [{"text": t, "out": M.quick_xor_hash(t.encode("utf-8"))} for t in QUICK_TEXT]
            + [{"pattern": n, "out": M.quick_xor_hash(pattern(n))} for n in QUICK_PATTERN]),
    }


def main(argv) -> int:
    text = json.dumps(build(), ensure_ascii=False, indent=1) + "\n"
    check = "--check" in argv
    bad = []
    for path in COPIES:
        if check:
            if not path.is_file() or path.read_text(encoding="utf-8") != text:
                bad.append(path)
        else:
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(text, encoding="utf-8")
    if bad:
        for p in bad:
            print("out of date:", p.relative_to(REPO))
        print("run: python3 move-spec/make_vectors.py")
        return 1
    print(("checked " if check else "wrote ") + str(len(COPIES)) + " copies")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
