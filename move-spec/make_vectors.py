#!/usr/bin/env python3
"""Write the "Move to a drive" test vectors into every app.

The answers come from the reference rules in mac-cleanup/ark_cleanup/movecore.py. Each app's tests read its own copy,
so a port (C#, Kotlin) that drifts from the reference fails its tests.

    python3 move-spec/make_vectors.py           write move-spec/vectors.json and the copies
    python3 move-spec/make_vectors.py --check   fail if any copy is missing or out of date (no writing)
"""
from __future__ import annotations

import hashlib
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
    # third round: an entry Check my backup marked damaged is no copy (is_damaged: text that is not empty)
    ([("a", "/p/a.jpg", "a.jpg", 10, 100), ("b", "/p/b.jpg", "b.jpg", 10, 100), ("c", "/p/c.jpg", "c.jpg", 10, 100),
      ("d", "/p/d.jpg", "d.jpg", 10, 100), ("e", "/p/e.jpg", "e.jpg", 10, 100), ("f", "/p/f.jpg", "f.jpg", 10, 100)],
     [("/p/a.jpg", 10, 100, "2026-12-01T00:00:00Z"), ("/p/b.jpg", 10, 100, ""), ("/p/c.jpg", 10, 100, None),
      ("/p/d.jpg", 10, 100, True), ("/p/e.jpg", 10, 100, 1), ("/p/f.jpg", 10, 100, "x")], NOW, "memories"),
    ([("a", "/p/a.jpg", "a.jpg", 10, 100)],
     [("/p/a.jpg", 10, 100, "2026-12-01T00:00:00Z"), ("/p/a.jpg", 10, 100)], NOW, "memories"),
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


# ---- third round (2026-12-15): is everything safe, everyone on the drive, Check my backup, room on the drive

NOW_S = NOW // 1000
DAY_SEC = 86_400
ISO = [
    "1970-01-01T00:00:00Z", "1970-01-01T00:00:01Z", "2026-12-15T07:42:00Z", "2024-02-29T23:59:59Z",
    "2000-02-29T12:00:00Z", "2100-02-28T00:00:00Z", "2027-01-15T06:40:00Z", "9999-12-31T23:59:59Z",
    "2023-02-29T00:00:00Z", "2100-02-29T00:00:00Z", "2026-13-01T00:00:00Z", "2026-00-10T00:00:00Z",
    "2026-12-32T00:00:00Z", "2026-12-00T00:00:00Z", "2026-04-31T00:00:00Z", "2026-12-15T24:00:00Z",
    "2026-12-15T07:60:00Z", "2026-12-15T07:42:60Z", "2026-12-15T07:42:00", "2026-12-15T07:42:00.000Z",
    "2026-12-15T07:42:00+00:00", "2026-12-15 07:42:00Z", "2026-12-15t07:42:00z", " 2026-12-15T07:42:00Z",
    "2026-12-15T07:42:00Z ", "2026-12-15T07:42:00Z\n", "1969-12-31T23:59:59Z", "0000-01-01T00:00:00Z", "", "yesterday",
    "2026-1-5T1:2:3Z", "٢٠٢٦-١٢-١٥T٠٧:٤٢:٠٠Z",
    "+2026-12-15T07:42:00Z", "2026-12-15T07:42:00ZZ", None,
]


def iso(seconds: int) -> str:
    """The form every time on the drive is written in, for the vectors' own inputs."""
    import time as _time
    return _time.strftime("%Y-%m-%dT%H:%M:%SZ", _time.gmtime(seconds))


SPAN = 90 * DAY
TOTALS = [   # entries, now (ms)
    ([{"size": 10, "mtime": NOW - DAY}, {"size": 20, "mtime": NOW - 91 * DAY}, {"size": 5, "mtime": NOW - SPAN},
      {"size": 7, "mtime": NOW - SPAN + 1}, {"size": 3, "mtime": NOW}, {"size": 100, "mtime": NOW + 1}], NOW),
    ([{"size": -1, "mtime": NOW}, {"size": 3.5, "mtime": NOW}, {"size": "12", "mtime": NOW}, {"size": True, "mtime": NOW},
      {"mtime": NOW}, {"size": None, "mtime": NOW}, {"size": 2 ** 53, "mtime": NOW}, {"size": 2 ** 53 + 1, "mtime": NOW}], NOW),
    ([{"size": 4, "mtime": 1.5}, {"size": 4, "mtime": "x"}, {"size": 4}, {"size": 4, "mtime": True}, {"size": 0, "mtime": NOW}], NOW),
    ([], NOW),
    ([{"size": 1_000_000_000, "mtime": NOW - 10 * DAY, "remote": "a.mp4", "kept": True},
      {"size": 2_000_000_000, "mtime": NOW - 400 * DAY, "remote": "b.mp4"}], NOW),
    ([{"size": 10, "mtime": NOW, "damaged": "2026-12-01T00:00:00Z"}, {"size": 20, "mtime": NOW, "damaged": ""},
      {"size": 30, "mtime": NOW, "damaged": None}, {"size": 40, "mtime": NOW, "damaged": True},
      {"size": 50, "mtime": NOW - 100 * DAY, "damaged": "yes"}], NOW),
]


def st(**kw) -> dict:
    out = {"app": "ARK Cleanup", "v": 1}
    out.update(kw)
    return out


FAMILY = [   # folders (folder, status), own, now (s)
    ([("Pixel 8", st(device="Pixel 8", system="Android", files=4212, bytes=38 * GB, recent=3 * GB, lastOk=iso(NOW_S - 3600))),
      ("Home PC", st(device="HOME-PC", system="Windows", files=880, bytes=9 * GB, recent=0, lastOk=iso(NOW_S - 23 * DAY_SEC))),
      ("Old Mac", None),
      ("Ravi's phone", st(device="Ravi's phone", system="Android", files=1, bytes=2048, recent=2048, lastOk=iso(NOW_S - 7 * DAY_SEC + 1)))],
     "Pixel 8", NOW_S),
    ([("a", st(device="", files=1)), ("b", st(device="   ", files=2)), ("c", st(device="tab\there")),
      ("d", st(device=42)), ("e", st(device="del\x7f")), ("f", st(device=" Padded ")), ("g", st(device="日本語 の電話")),
      ("h", st(system="android")), ("i", st(system="macOS")), ("j", st(system="Linux")), ("k", st(system=7))],
     "none of them", NOW_S),
    ([("n1", st(files=-1, bytes=3.5, recent="12")), ("n2", st(files=True, bytes=False, recent=None)),
      ("n3", st(files=2 ** 53, bytes=2 ** 53 + 1, recent=0)), ("n4", st(files=0, bytes=0)), ("n5", st())],
     "n3", NOW_S),
    ([("t1", st(lastOk=iso(NOW_S - 7 * DAY_SEC))), ("t2", st(lastOk=iso(NOW_S - 7 * DAY_SEC + 1))),
      ("t3", st(lastOk=iso(NOW_S + 3600))), ("t4", st(lastOk=iso(NOW_S + DAY_SEC))), ("t5", st(lastOk=iso(NOW_S + DAY_SEC + 1))),
      ("t6", st(lastOk="yesterday")), ("t7", st(lastOk=NOW_S)), ("t8", st(lastOk="")), ("t9", st(lastOk=iso(NOW_S))),
      ("t10", st(lastOk=iso(NOW_S - 400 * DAY_SEC)))],
     "t9", NOW_S),
    ([("Zed", None), ("alice", None), ("Bob", None), ("bob", None), ("ALICE", None), ("été", None),
      ("ｐhone", None), ("\U0001F600 phone", None), ("me", None), ("_x", None), ("10", None), ("9", None)],
     "me", NOW_S),
    ([("s1", "not an object"), ("s2", []), ("s3", 5), ("s4", {"device": "No app key"})], "", NOW_S),
    ([], "Pixel 8", NOW_S),
]

HDAYS = [(NOW_S, 0, 0), (NOW_S, NOW_S - DAY_SEC + 1, 0), (NOW_S, NOW_S - DAY_SEC, 0), (NOW_S, NOW_S - 10 * DAY_SEC, NOW_S - 3 * DAY_SEC),
         (NOW_S, 0, NOW_S - 8 * DAY_SEC), (NOW_S, NOW_S + 5, 0), (NOW_S, NOW_S, NOW_S), (NOW_S, None, None),
         (NOW_S, NOW_S - 3 * DAY_SEC, NOW_S - 10 * DAY_SEC), (0, 0, 0), (NOW_S, None, NOW_S - 7 * DAY_SEC)]

ON = {"on": True, "drive": True, "now": NOW_S}
HEALTH = [
    {}, {"on": True}, {"on": True, "drive": False, "now": NOW_S}, {"on": False, "drive": True, "now": NOW_S, "lastOk": NOW_S - 60},
    dict(ON), dict(ON, lastOk=NOW_S - 100), dict(ON, lastOk=NOW_S - 100, waiting=3), dict(ON, lastOk=NOW_S - 100, wait="wait_charger"),
    dict(ON, lastOk=NOW_S - 7 * DAY_SEC), dict(ON, lastOk=NOW_S - 7 * DAY_SEC + 1), dict(ON, lastOk=NOW_S - 30 * DAY_SEC, running=True),
    dict(ON, lastOk=NOW_S - 30 * DAY_SEC, wait="sign_in"), dict(ON, lastOk=NOW_S - 100, wait="full"),
    dict(ON, lastOk=NOW_S - 100, wait="full", running=True), dict(ON, lastOk=NOW_S - 100, damaged=1),
    dict(ON, lastOk=NOW_S - 100, lost=2, wait="sign_in"), {"on": False, "drive": True, "damaged": 4},
    dict(ON, since=NOW_S - 8 * DAY_SEC), dict(ON, since=NOW_S - DAY_SEC), dict(ON, since=NOW_S - 8 * DAY_SEC, running=True),
    dict(ON, lastOk=NOW_S - 9 * DAY_SEC, since=NOW_S - 2 * DAY_SEC), dict(ON, lastOk=NOW_S - 100, waiting=0, wait="", damaged=0, lost=0),
    dict(ON, lastOk=NOW_S - 100, running=True), dict(ON, lastOk=NOW_S - 8 * DAY_SEC, wait="wait_drive", waiting=12),
    {"on": True, "drive": True, "now": None, "lastOk": None, "since": None, "waiting": None, "wait": None, "running": None,
     "damaged": None, "lost": None},
    dict(ON, lastOk=NOW_S - 100, wait="busy"), dict(ON, lastOk=NOW_S + 500),
    dict(ON, lastOk=NOW_S - 100, cannot=2), dict(ON, lastOk=NOW_S - 100, cannot=2, waiting=3),
    dict(ON, lastOk=NOW_S - 100, cannot=1, wait="wait_charger"), dict(ON, cannot=1),
    dict(ON, lastOk=NOW_S - 8 * DAY_SEC, cannot=1), dict(ON, lastOk=NOW_S - 100, cannot=1, damaged=1),
    dict(ON, lastOk=NOW_S - 100, cannot=1, running=True), dict(ON, lastOk=NOW_S - 100, cannot=1, wait="full"),
    dict(ON, lastOk=NOW_S - 100, cannot=0), dict(ON, lastOk=NOW_S - 100, cannot=None),
]

WHEN = "today at 7:42"
WORDS = [   # code, facts
    ("off", {}), ("off", {"device": "phone", "drive": "Family Drive"}),
    ("first", {}), ("first", {"auto": "Waiting for the charger."}),
    ("working", {}), ("working", {"job": "backup", "progress": "Backing up: 3 of 4212"}), ("working", {"job": "room"}),
    ("working", {"job": "room", "progress": "Making room: 2 of 9"}), ("working", {"job": "check", "drive": "Family Drive"}),
    ("working", {"job": "check", "progress": "Checking: 12 of 50"}), ("working", {"job": "something else"}),
    ("safe", {"safe": 4212, "drive": "Family Drive", "when": WHEN}), ("safe", {"safe": 1, "drive": "Family Drive"}),
    ("safe", {"safe": 0, "when": "yesterday at 21:10"}), ("safe", {}), ("safe", {"safe": 7, "drive": "{n} {drive}"}),
    ("waiting", {"waiting": 312, "auto": "Waiting for the charger.", "when": WHEN}), ("waiting", {"waiting": 1}),
    ("waiting", {"waiting": 5}), ("waiting", {"waiting": 0, "auto": "Waiting for Wi-Fi.", "when": WHEN}),
    ("waiting", {"auto": "Waiting for the move to finish."}), ("waiting", {}),
    ("late", {"days": 9, "auto": "Waiting for Family Drive.", "wait": "wait_drive", "device": "phone"}),
    ("late", {"days": 7, "auto": "Waiting for the charger.", "wait": "wait_charger", "device": "Mac"}),
    ("late", {"days": 30, "device": "PC"}), ("late", {"days": 1}), ("late", {}),
    ("act", {"wait": "sign_in", "drive": "OneDrive"}), ("act", {"wait": "full", "drive": "Family Drive"}), ("act", {}),
    ("damaged", {"damaged": 1, "drive": "Family Drive", "device": "phone"}), ("damaged", {"damaged": 3, "drive": "Family Drive"}),
    ("damaged", {"lost": 1, "names": ["IMG_1.jpg"], "drive": "Family Drive", "device": "phone"}),
    ("damaged", {"lost": 2, "names": ["IMG_1.jpg", "VID_2.mp4"], "device": "PC"}),
    ("damaged", {"lost": 5, "names": ["a.jpg", "b.jpg", "c.jpg", "d.jpg"], "device": "Mac", "damaged": 2}),
    ("damaged", {"lost": 4, "names": ["a.jpg", "b.jpg", "c.jpg"], "device": "phone"}),
    ("damaged", {"lost": 3, "names": [], "device": "phone"}), ("damaged", {"lost": 1}),
    ("damaged", {"lost": 2, "names": ["<b>x</b>.jpg", "{n}.png"], "device": "phone"}), ("damaged", {}),
    ("nonsense", {"drive": "Family Drive"}), ("", {}),
    ("waiting", {"waiting": 0, "auto": "Waiting for the charger.", "when": "on 1 December"}),
    ("waiting", {"waiting": 0, "when": "on 31 December 2025"}), ("waiting", {"waiting": 0, "when": "yesterday at 7:42 PM"}),
    ("cannot", {"cannot": 1, "why": "fat32", "cannotNames": ["Wedding.mov"], "drive": "USB stick", "when": WHEN}),
    ("cannot", {"cannot": 2, "why": "fat32", "cannotNames": ["a.mov", "b.mov"], "drive": "USB stick"}),
    ("cannot", {"cannot": 5, "why": "fat32", "cannotNames": ["a.mov", "b.mov", "c.mov", "d.mov"], "waiting": 2}),
    ("cannot", {"cannot": 3, "why": "denied", "cannotNames": ["a.pdf", "b.pdf", "c.pdf"], "when": WHEN}),
    ("cannot", {"cannot": 4, "why": "denied", "cannotNames": ["a.pdf", "b.pdf"], "wait": "wait_charger"}),
    ("cannot", {"cannot": 1, "why": "", "cannotNames": ["x.jpg"]}), ("cannot", {"cannot": 2, "cannotNames": []}),
    ("cannot", {"cannot": 1, "why": "denied"}), ("cannot", {"cannot": 1, "cannotNames": ["a.jpg", "b.jpg"]}),
    ("cannot", {"cannot": 2, "why": "nonsense", "cannotNames": ["<b>.jpg", "{n}.jpg"]}), ("cannot", {}),
]

LINES = [   # row, device word, size, when
    ({"folder": "Pixel 8", "device": "Pixel 8", "files": 4212, "lastOk": NOW_S - 3600, "days": 0, "late": False, "own": True},
     "phone", "38 GB", WHEN),
    ({"folder": "Home PC", "device": "HOME-PC", "files": 880, "lastOk": NOW_S - 23 * DAY_SEC, "days": 23, "late": True, "own": False},
     "phone", "9 GB", "on 22 Nov"),
    ({"folder": "Old Mac", "device": "Old Mac", "files": -1, "lastOk": 0, "days": -1, "late": False, "own": False}, "PC", "", ""),
    ({"folder": "One", "device": "One", "files": 1, "lastOk": NOW_S, "days": 0, "late": False, "own": False}, "Mac", "2 KB", ""),
    ({"folder": "Zero", "device": "Zero", "files": 0, "lastOk": NOW_S, "days": 0, "late": False, "own": True}, "Mac", "", "yesterday at 21:10"),
    ({"folder": "F", "device": "", "files": 3, "lastOk": NOW_S - 8 * DAY_SEC, "days": 1, "late": True, "own": False}, "PC", "1 MB", "x"),
    ({"folder": "No count", "device": "No count", "lastOk": NOW_S, "days": 0, "late": False}, "phone", "5 GB", WHEN),
    ({}, "phone", "", ""),
    ({"folder": "Tab", "device": "Tab", "files": 12, "lastOk": NOW_S - 3 * DAY_SEC, "days": 3, "late": False, "own": False},
     "Mac", "40 MB", "on 12 December"),
    ({"folder": "Old", "device": "Old", "files": 2, "lastOk": NOW_S - 3 * DAY_SEC, "days": 3, "late": False, "own": False},
     "PC", "", "on 31 December 2025"),
    ({"folder": "Odd", "device": "Odd", "files": 2, "lastOk": NOW_S, "days": 0, "late": False, "own": False},
     "PC", "", "once upon a time"),
]

CHECK = [   # entries (id, size, checked ms), now (ms), max files, max bytes
    ([("a", 10, NOW - 40 * DAY), ("b", 10, NOW - 31 * DAY), ("c", 10, NOW - 30 * DAY), ("d", 10, NOW - 30 * DAY + 1),
      ("e", 10, NOW), ("f", 10, 0), ("g", 10, NOW + 5_000)], NOW, 50, 512 * MiB),
    ([("b", 1, 100), ("a", 1, 100), ("c", 1, 50), ("d", 1, 200)], NOW, 3, 512 * MiB),
    ([("a", 300, 1), ("b", 300, 2), ("c", 300, 3), ("d", 300, 4)], NOW, 50, 600),
    ([("a", 300, 1), ("b", 300, 2), ("c", 300, 3)], NOW, 50, 601),
    ([("huge", 5 * GiB, 1), ("small", 1, 2)], NOW, 50, 512 * MiB),
    ([("a", 1, 1)], NOW, 0, 512 * MiB),
    ([("a", 1, 1)], NOW, 50, 0),
    ([("a", 0, 1), ("b", 0, 2), ("c", 0, 3)], NOW, 2, 1),
    ([], NOW, 50, 512 * MiB),
    ([(f"f{i:03d}", MiB, i) for i in range(60)], NOW, 50, 512 * MiB),
    ([(f"g{i:03d}", 64 * MiB, 1000 - i) for i in range(12)], NOW, 200, 512 * MiB),
]

CHECK_TEXT = [   # checked, bad, drive, skipped, copies (-1: the index could not be read)
    (0, 0, "Family Drive", 0, 12), (1, 0, "Family Drive", 0, 12), (5, 0, "Family Drive", 0, 12),
    (5, 1, "Family Drive", 0, 12), (5, 3, "Family Drive", 0, 12), (1, 1, "", 0, 1), (0, 2, "x", 0, 4),
    (200, 0, "OneDrive", 0, 900), (-1, 0, "", 0, 3), (0, 0, "Family Drive", 1, 12), (0, 0, "", 7, 7),
    (1, 0, "Family Drive", 1, 12), (3, 1, "Family Drive", 2, 12), (2, 0, "OneDrive", -1, 12),
    (-1, 0, "Family Drive", 3, 12),
    # added 2026-12-17: a missing or empty index, and one that cannot be read, are never "every copy was checked"
    (0, 0, "Family Drive", 0, 0), (0, 0, "", 0, 0), (0, 0, "Family Drive", 0, -1), (0, 0, "", 0, -1),
    (0, 0, "Family Drive", 2, -1), (0, 0, "Family Drive", 2, 0), (1, 0, "Family Drive", 0, 0)]

DAMAGED = [("clip.mp4", 1), ("clip.mp4", 2), ("README", 1), (".hidden", 1), ("a.b.c.jpg", 3), ("x.", 1), ("clip.mp4", 0),
           ("clip (damaged).mp4", 1), ("IMG 1.JPG", 10)]

RUNWAY = [   # free, recent, drive
    (-1, 100, "Family Drive"), (100, 0, "Family Drive"), (100, -5, "Family Drive"), (0, 100, "Family Drive"),
    (1, 90, "Family Drive"), (2, 90, "Family Drive"), (13, 90, "Family Drive"), (14, 90, "Family Drive"),
    (59, 90, "Family Drive"), (60, 90, "Family Drive"), (729, 90, "Family Drive"), (730, 90, "Family Drive"),
    (3649, 90, "Family Drive"), (3650, 90, "Family Drive"), (40000, 90, "Family Drive"), (36500, 90, ""),
    (2000 * GB, 30 * GB, "Router drive"), (5 * GB, 20 * GB, "USB stick"), (89, 8010, "x"), (500 * GB, 1, "Big")]

DAMAGED_FLAG = [{"damaged": "2026-12-01T00:00:00Z"}, {"damaged": "x"}, {"damaged": " "}, {"damaged": ""},
                {"damaged": None}, {"damaged": True}, {"damaged": False}, {"damaged": 1}, {"damaged": 0}, {"damaged": []},
                {"damaged": {}}, {}, {"checked": "2026-12-01T00:00:00Z"}]
AS_OF = ["today at 7:42", "yesterday at 21:10", "on 1 December", "on 31 December 2025", "", "once", "on",
         "on ", "On 1 December", "today at 7:42 PM", "on on 1 December", " on 1 December"]
CANNOT_WHY = ["it is over 4 GB and the drive's format (FAT32) cannot hold it", "ARK Cleanup is not allowed to read it",
              "the drive would not accept it", "the drive is full", "the file changed while it was being moved",
              "the copy on the drive did not match", "the drive stopped answering", "it is no longer here", "",
              "ARK Cleanup is not allowed to read it.", "IT IS OVER 4 GB AND THE DRIVE'S FORMAT (FAT32) CANNOT HOLD IT",
              None]
REMOTES = ["Pictures/a.jpg", "a.jpg", "Pictures/2026/Holiday/IMG 1.JPG", "", "/etc/hosts", "../../keep.txt",
           "Pictures/../../x", "Pictures//a.jpg", "Pictures/./a.jpg", "Pictures/a.jpg/", "Pictures\\a.jpg",
           "a\x00.jpg", "...", "..a", "a..", ".hidden/x", "日本/写真.jpg", None, " ", "Pictures/ /a.jpg"]
H = "ab" * 32
CANDIDATES = [   # index entries (as the index holds them)
    [{"remote": "Pictures/a.jpg", "size": 10, "sha256": H, "moved": "2026-11-01T00:00:00Z"},
     {"remote": "Pictures/b.jpg", "size": 10, "sha256": H.upper(), "moved": "2026-11-01T00:00:00Z",
      "checked": "2026-12-01T00:00:00Z"},
     {"remote": "Pictures/c.jpg", "size": 10, "sha256": H, "checked": "2026-12-01T00:00:00Z", "moved": "2026-12-02T00:00:00Z"},
     {"remote": "Pictures/d.jpg", "size": 10, "sha256": H},
     {"remote": "Pictures/e.jpg", "size": 10, "sha256": H, "moved": "not a time", "checked": 5}],
    [{"remote": "../x", "size": 1, "sha256": H}, {"remote": "Pictures\\a.jpg", "size": 1, "sha256": H},
     {"remote": "", "size": 1, "sha256": H}, {"size": 1, "sha256": H}, "not an entry", None, 7,
     {"remote": "ok.jpg", "size": 1, "sha256": H}],
    [{"remote": "s1", "size": -1, "sha256": H}, {"remote": "s2", "size": 1.5, "sha256": H},
     {"remote": "s3", "size": "1", "sha256": H}, {"remote": "s4", "size": True, "sha256": H},
     {"remote": "s5", "size": 2 ** 53, "sha256": H}, {"remote": "s6", "size": 2 ** 53 + 1, "sha256": H},
     {"remote": "s7", "size": 0, "sha256": H}, {"remote": "s8", "sha256": H}, {"remote": "s9", "size": None, "sha256": H}],
    [{"remote": "h1", "size": 1, "sha256": "short"}, {"remote": "h2", "size": 1, "sha256": "g" * 64},
     {"remote": "h3", "size": 1, "sha256": "a" * 65}, {"remote": "h4", "size": 1, "sha256": None},
     {"remote": "h5", "size": 1, "sha256": "0" * 63 + "\n"}, {"remote": "h6", "size": 1, "sha256": " " + "a" * 63},
     {"remote": "h7", "size": 1, "sha256": "٠" * 64}, {"remote": "h8", "size": 1, "sha256": "A" * 64}],
    [{"remote": "d1", "size": 1, "sha256": H, "damaged": "2026-12-01T00:00:00Z"},
     {"remote": "d2", "size": 1, "sha256": H, "damaged": ""}, {"remote": "d3", "size": 1, "sha256": H, "damaged": None},
     {"remote": "d4", "size": 1, "sha256": H, "damaged": True}],
    [{"remote": "twice.jpg", "size": 1, "sha256": "short"}, {"remote": "twice.jpg", "size": 1, "sha256": H},
     {"remote": "again.jpg", "size": 1, "sha256": H, "moved": "2026-12-01T00:00:00Z"},
     {"remote": "again.jpg", "size": 2, "sha256": H, "moved": "2026-12-02T00:00:00Z"},
     {"remote": "Again.jpg", "size": 3, "sha256": H}],
    [],
]
README_DUE = [None, "x", "", hashlib.sha256(M.readme_text().encode("ascii")).hexdigest(),
              hashlib.sha256(M.readme_text().encode("ascii")).hexdigest().upper(),
              "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"]

NUDGE = [   # now, last, health
    (NOW_S, None, "safe"), (NOW_S, None, "late"), (NOW_S, 0, "late"), (NOW_S, NOW_S - 7 * DAY_SEC, "act"),
    (NOW_S, NOW_S - 7 * DAY_SEC + 1, "act"), (NOW_S, NOW_S + 100, "damaged"), (NOW_S, None, "waiting"), (NOW_S, None, "off"),
    (NOW_S, None, "first"), (NOW_S, None, "working"), (NOW_S, NOW_S - 30 * DAY_SEC, "safe"), (NOW_S, NOW_S - 1, "late"),
    (NOW_S, None, "damaged"), (NOW_S, None, ""),
]


def third_round() -> dict:
    import hashlib
    text = M.readme_text()
    return {
        "constants3": {"status": M.STATUS, "readme": M.README, "readmeFirst": M.README_FIRST, "staleDays": M.STALE_DAYS,
                       "checkRestDays": M.CHECK_REST_DAYS, "checkFiles": M.CHECK_FILES, "checkBytes": M.CHECK_BYTES,
                       "checkNowFiles": M.CHECK_NOW_FILES, "checkNowBytes": M.CHECK_NOW_BYTES, "checkEvery": M.CHECK_EVERY,
                       "recentDays": M.RECENT_DAYS, "nudgeDays": M.NUDGE_DAYS, "maxCount": M.MAX_COUNT,
                       "statusMaxBytes": M.STATUS_MAX_BYTES, "familyMax": M.FAMILY_MAX, "systems": list(M.SYSTEMS),
                       "readmeOld": list(M.README_OLD), "fat32Reason": M.FAT32_REASON, "deniedReason": M.DENIED_REASON},
        "iso_seconds": [{"in": t, "out": M.iso_seconds(t)} for t in ISO],
        "index_totals": [{"entries": es, "now": now, "out": M.index_totals(es, now)} for es, now in TOTALS],
        "family_rows": [(lambda fs: {"folders": fs, "own": own, "now": now, "out": M.family_rows(fs, own, now)})(
            [{"folder": f, "status": s} for f, s in folders]) for folders, own, now in FAMILY],
        "health_days": [{"now": n, "lastOk": a, "since": b, "out": M.health_days(n, a, b)} for n, a, b in HDAYS],
        "backup_health": [{"in": s, "out": M.backup_health(s)} for s in HEALTH],
        "health_words": [{"code": c, "facts": f, "out": M.health_words(c, f)} for c, f in WORDS],
        "family_line": [{"row": r, "deviceWord": w, "size": z, "when": t, "out": M.family_line(r, w, z, t)}
                        for r, w, z, t in LINES],
        "check_pick": [(lambda es: {"entries": es, "now": now, "maxFiles": mf, "maxBytes": mb,
                                    "out": M.check_pick(es, now, mf, mb)})(
            [{"id": i, "size": z, "checked": c} for i, z, c in entries]) for entries, now, mf, mb in CHECK],
        "check_text": [{"checked": c, "bad": b, "drive": d, "skipped": k, "copies": n,
                        "out": M.check_text(c, b, d, k, n)} for c, b, d, k, n in CHECK_TEXT],
        "damaged_name": [{"name": n, "n": k, "out": M.damaged_name(n, k)} for n, k in DAMAGED],
        "runway": [{"free": f, "recent": r, "drive": d, "out": M.runway(f, r, d)} for f, r, d in RUNWAY],
        "nudge_due": [{"now": n, "last": a, "health": h, "out": M.nudge_due(n, a, h)} for n, a, h in NUDGE],
        "is_damaged": [{"entry": e, "out": M.is_damaged(e)} for e in DAMAGED_FLAG],
        "as_of": [{"in": w, "out": M.as_of(w)} for w in AS_OF],
        "cannot_why": [{"in": r, "out": M.cannot_why(r)} for r in CANNOT_WHY],
        "sound_remote": [{"in": r, "out": M.sound_remote(r)} for r in REMOTES],
        "check_candidates": [{"entries": es, "out": M.check_candidates(es)} for es in CANDIDATES],
        "readme_due": [{"sha256": h, "out": M.readme_due(h)} for h in README_DUE],
        "readme": {"name": M.README, "text": text, "sha256": hashlib.sha256(text.encode("utf-8")).hexdigest(),
                   "bytes": len(text.encode("utf-8"))},
    }


QUICK_TEXT = ["", "a", "hello world", "ARK Cleanup", "The quick brown fox jumps over the lazy dog"]
QUICK_PATTERN = [1, 19, 20, 21, 159, 160, 161, 320, 4096, 65537, 300000]
DROPBOX = [[], ["00" * 32], ["e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"],
           ["ab" * 32, "cd" * 32, "ef" * 32]]


def build() -> dict:
    return {
        "about": "Generated by move-spec/make_vectors.py from mac-cleanup/ark_cleanup/movecore.py. Do not edit.",
        "version": 3,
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
            [dict({"source": e[0], "size": e[1], "mtime": e[2]}, **({"damaged": e[3]} if len(e) > 3 else {}))
             for e in index]) for files, index, now, kinds in BACKUP],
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
        **third_round(),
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
