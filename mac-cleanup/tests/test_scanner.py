"""Scanner behaviour on a synthetic home folder. Run: python3 -m unittest discover -s tests -v"""
from __future__ import annotations

import json
import os
import sys
import tempfile
import time
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from ark_cleanup import rules as R  # noqa: E402
from ark_cleanup.scanner import Config, Scanner, measure, score  # noqa: E402

MB = 1024 * 1024
OLD = time.time() - 400 * 86400


def write(path: Path, size: int, mtime: float = None, content: bytes = None) -> Path:
    path.parent.mkdir(parents=True, exist_ok=True)
    data = content if content is not None else (os.urandom(min(size, 64 * 1024)) * (size // min(size, 64 * 1024) + 1))[:size]
    path.write_bytes(data)
    if mtime is not None:
        os.utime(path, (mtime, mtime))
    return path


def run_scan(home: Path, **kw) -> Scanner:
    opts = dict(home=home, roots=[home], large_mb=1, dup_min_mb=1, stale_min_mb=1, workers=4,
                keep_file=home / ".ark-cleanup" / "keep.json", skip_rules=True, skip_cache_walk=True, skip_editors=True)
    opts.update(kw)
    cfg = Config(**opts)
    sc = Scanner(cfg)
    sc.start()
    sc.join(60)
    assert sc.status == "done", sc.error
    return sc


class SyntheticHome(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.home = Path(self.tmp.name) / "home"
        self.home.mkdir()

    def tearDown(self):
        self.tmp.cleanup()

    def by_path(self, sc: Scanner):
        return {it.path: it for it in sc.sorted_items()}

    def test_dev_artifacts_need_markers(self):
        proj = self.home / "src" / "app"
        write(proj / "package.json", 10)
        write(proj / "node_modules" / "x" / "index.js", 2 * MB)
        write(proj / "obj" / "Debug" / "a.dll", 2 * MB)          # no csproj: not an artifact
        dn = self.home / "src" / "dotnet"
        write(dn / "App.csproj", 10)
        write(dn / "bin" / "Debug" / "a.dll", 2 * MB)
        write(dn / "obj" / "a.o", 2 * MB)
        write(self.home / "src" / "pyapp" / "anything" / "pyvenv.cfg", 10)
        write(self.home / "src" / "pyapp" / "anything" / "lib" / "big.so", 3 * MB)
        sc = run_scan(self.home)
        items = self.by_path(sc)
        self.assertIn(str(proj / "node_modules"), items)
        self.assertEqual(items[str(proj / "node_modules")].category, "dev-artifact")
        self.assertNotIn(str(proj / "obj"), items)
        self.assertIn(str(dn / "bin"), items)
        self.assertIn(str(dn / "obj"), items)
        venv = items[str(self.home / "src" / "pyapp" / "anything")]
        self.assertEqual(venv.reason, "Python virtual environment")
        self.assertGreaterEqual(venv.size, 3 * MB)

    def test_downloads_installers_archives_stale_and_large(self):
        dl = self.home / "Downloads"
        write(dl / "Tool.dmg", 2 * MB, OLD)
        write(dl / "today.dmg", 2 * MB, time.time())      # too fresh
        write(dl / "stuff.zip", 2 * MB, OLD)
        write(dl / "notes.pdf", 2 * MB, OLD)              # stale
        write(dl / "movie.mp4", 3 * MB, time.time())      # large media
        write(self.home / "Documents" / "report.pdf", 3 * MB, time.time())  # large file
        sc = run_scan(self.home)
        items = self.by_path(sc)
        self.assertEqual(items[str(dl / "Tool.dmg")].category, "installer")
        self.assertNotIn(str(dl / "today.dmg"), {p for p, i in items.items() if i.category == "installer"})
        self.assertEqual(items[str(dl / "stuff.zip")].category, "archive")
        self.assertEqual(items[str(dl / "notes.pdf")].category, "stale-download")
        self.assertEqual(items[str(dl / "movie.mp4")].category, "large-media")
        self.assertEqual(items[str(self.home / "Documents" / "report.pdf")].category, "large-file")

    def test_duplicates_keep_oldest(self):
        data = os.urandom(2 * MB)
        a = write(self.home / "a" / "photo.jpg", 0, OLD, content=data)
        b = write(self.home / "b" / "photo copy.jpg", 0, time.time(), content=data)
        write(self.home / "c" / "other.jpg", 0, time.time(), content=os.urandom(2 * MB))   # same size, different bytes
        sc = run_scan(self.home, large_mb=100)
        items = self.by_path(sc)
        self.assertNotIn(str(a), items)                     # the oldest copy stays
        self.assertEqual(items[str(b)].category, "duplicate")
        self.assertIn(str(a), items[str(b)].reason)
        self.assertNotIn(str(self.home / "c" / "other.jpg"), items)

    def test_named_duplicate_in_same_folder(self):
        dl = self.home / "Downloads"
        data = os.urandom(2 * MB)
        write(dl / "Claude.dmg", 0, time.time(), content=data)
        write(dl / "Claude (1).dmg", 0, time.time(), content=data)
        sc = run_scan(self.home)
        items = self.by_path(sc)
        self.assertEqual(items[str(dl / "Claude (1).dmg")].category, "duplicate")

    def test_screenshots_and_skips(self):
        write(self.home / "Desktop" / "Screenshot 2025-01-01 at 10.00.00.png", 100, OLD)
        write(self.home / "Desktop" / "Screenshot fresh.png", 100, time.time())
        write(self.home / "proj" / ".git" / "objects" / "pack" / "big.pack", 5 * MB)
        write(self.home / ".cache" / "x" / "big.bin", 5 * MB)                     # top-level dot dir: left to rules
        sc = run_scan(self.home)
        items = self.by_path(sc)
        self.assertEqual(items[str(self.home / "Desktop" / "Screenshot 2025-01-01 at 10.00.00.png")].category, "screenshots")
        self.assertNotIn(str(self.home / "Desktop" / "Screenshot fresh.png"), items)
        self.assertFalse(any(".git" in p for p in items))
        self.assertFalse(any(".cache" in p for p in items))

    def test_nested_items_listed_once_and_deterministic(self):
        proj = self.home / "p"
        write(proj / "package.json", 10)
        write(proj / "node_modules" / "dep" / "dist" / "big.js", 2 * MB)   # dist inside node_modules
        write(proj / "node_modules" / "dep" / "package.json", 10)
        write(self.home / "Downloads" / "x.dmg", 2 * MB, OLD)
        first = [(i.path, i.size, i.score) for i in run_scan(self.home).sorted_items()]
        second = [(i.path, i.size, i.score) for i in run_scan(self.home).sorted_items()]
        self.assertEqual(first, second)
        paths = [p for p, _, _ in first]
        self.assertIn(str(proj / "node_modules"), paths)
        self.assertFalse(any(p.startswith(str(proj / "node_modules") + os.sep) for p in paths))
        tiers = [R.category_tier(i.category) for i in run_scan(self.home).sorted_items()]
        self.assertEqual(tiers, sorted(tiers))

    def test_keep_list_persists(self):
        write(self.home / "Downloads" / "x.dmg", 2 * MB, OLD)
        sc = run_scan(self.home)
        it = sc.sorted_items()[0]
        sc.set_keep(it.id, True)
        data = json.loads((self.home / ".ark-cleanup" / "keep.json").read_text())
        self.assertIn(it.path, data["paths"])
        sc2 = run_scan(self.home)
        self.assertTrue(sc2.sorted_items()[0].keep)
        self.assertEqual(sc2.snapshot()["totals"]["all"]["count"], 0)

    def test_measure_counts_hardlinks_once_and_skips_symlinks(self):
        d = self.home / "m"
        f = write(d / "a.bin", MB)
        os.link(f, d / "b.bin")
        if hasattr(os, "symlink"):
            try:
                os.symlink(f, d / "link.bin")
            except (OSError, NotImplementedError):
                pass
        size, files, _ = measure(str(d))
        self.assertEqual(files, 1)
        self.assertLessEqual(size, MB + 64 * 1024)

    def test_score_prefers_bigger_safer_older(self):
        from ark_cleanup.scanner import Item
        now = time.time()
        big_safe = Item("a", "/a", "dir", "app-cache", 1, size=10 * MB, mtime=now, used=now)
        big_review = Item("b", "/b", "file", "large-file", 3, size=10 * MB, mtime=now, used=now)
        old_review = Item("c", "/c", "file", "large-file", 3, size=10 * MB, mtime=OLD, used=OLD)
        self.assertGreater(score(big_safe, now), score(big_review, now))
        self.assertGreater(score(old_review, now), score(big_review, now))


class RuleCatalogue(unittest.TestCase):
    def test_every_rule_category_exists(self):
        for rule in R.RULES:
            self.assertIn(rule.category, R.CATEGORIES, rule.pattern)
            for _, cat in rule.overrides:
                self.assertIn(cat, R.CATEGORIES, rule.pattern)
        for name, cat in R.CACHE_DIR_NAMES.items():
            self.assertIn(cat, R.CATEGORIES, name)
        for cat in R.CATEGORIES.values():
            self.assertIn(cat["tier"], (1, 2, 3))

    def test_extension_dir_parsing(self):
        self.assertEqual(R.parse_extension_dir("ms-python.python-2026.10.0-darwin-arm64"), ("ms-python.python", (2026, 10, 0), "-darwin-arm64"))
        self.assertEqual(R.parse_extension_dir("ms-azuretools.vscode-azurecontainerapps-1.0.254"), ("ms-azuretools.vscode-azurecontainerapps", (1, 0, 254), ""))
        self.assertEqual(R.parse_extension_dir("foo.bar-2d-1.0.0")[0], "foo.bar-2d")
        self.assertIsNone(R.parse_extension_dir("extensions.json"))

    def test_artifact_requires_marker(self):
        self.assertIsNone(R.artifact_for("bin", set()))
        self.assertIsNotNone(R.artifact_for("bin", {"dotnet"}))
        self.assertIsNotNone(R.artifact_for("node_modules", set()))
        self.assertEqual(R.project_kinds({"App.csproj", "package.json", "main.tf"}), {"dotnet", "node", "terraform"})



class DataDirTest(unittest.TestCase):
    """The keep list moved from ~/.reclaim to ~/.ark-cleanup with the rename to ARK Cleanup (0.3.0)."""

    def test_old_folder_is_moved_once_and_never_over_a_new_one(self):
        from ark_cleanup.util import data_dir
        with tempfile.TemporaryDirectory() as tmp:
            home = Path(tmp)
            (home / ".reclaim").mkdir()
            (home / ".reclaim" / "keep.json").write_text('["/x"]')
            self.assertEqual(data_dir(home), home / ".ark-cleanup")
            self.assertEqual((home / ".ark-cleanup" / "keep.json").read_text(), '["/x"]')
            self.assertFalse((home / ".reclaim").exists())
            (home / ".reclaim").mkdir()                      # an old folder showing up again is left alone
            (home / ".reclaim" / "keep.json").write_text("[]")
            data_dir(home)
            self.assertEqual((home / ".ark-cleanup" / "keep.json").read_text(), '["/x"]')
            self.assertTrue((home / ".reclaim" / "keep.json").exists())

    def test_a_symlinked_old_folder_is_not_moved(self):
        from ark_cleanup.util import data_dir
        with tempfile.TemporaryDirectory() as tmp:
            home = Path(tmp)
            (home / "elsewhere").mkdir()
            (home / ".reclaim").symlink_to(home / "elsewhere")
            data_dir(home)
            self.assertFalse((home / ".ark-cleanup").exists())
            self.assertTrue((home / ".reclaim").is_symlink())


if __name__ == "__main__":
    unittest.main()
