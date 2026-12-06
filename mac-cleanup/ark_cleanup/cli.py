"""Argument parsing and headless runs shared by classic.py (stdlib server) and app.py (Flask)."""
from __future__ import annotations

import argparse
import json
import sys
import time
from pathlib import Path

from . import __version__
from . import rules as R
from .scanner import Config, Scanner
from .util import human


def add_scan_args(p: argparse.ArgumentParser) -> None:
    p.add_argument("--root", action="append", default=[], metavar="DIR", help="folder to search for artifacts and large files (repeatable; default: your home)")
    p.add_argument("--large-mb", type=int, default=250, help="a file this big is listed for review (default 250)")
    p.add_argument("--stale-days", type=int, default=180, help="a download untouched this long is stale (default 180)")
    p.add_argument("--dup-min-mb", type=int, default=5, help="smallest file considered for duplicate detection (default 5)")
    p.add_argument("--workers", type=int, default=0, help="measurement threads (default: 4 per CPU, max 32)")


def add_server_args(p: argparse.ArgumentParser) -> None:
    p.add_argument("--port", type=int, default=0, help="port for the local screen (default: any free port)")
    p.add_argument("--no-browser", action="store_true", help="do not open the browser automatically")


def add_headless_args(p: argparse.ArgumentParser) -> None:
    p.add_argument("--report", action="store_true", help="headless: scan and print the recommendation, then exit")
    p.add_argument("--json", metavar="FILE", help="headless: scan and write the full result as JSON to FILE ('-' for stdout)")
    p.add_argument("--top", type=int, default=15, help="rows per tier to print with --report (default 15)")


def build_scanner(args) -> Scanner:
    cfg = Config(roots=[Path(r).expanduser() for r in args.root], large_mb=args.large_mb, stale_days=args.stale_days,
                 dup_min_mb=args.dup_min_mb, workers=args.workers)
    return Scanner(cfg)


def run_headless(scanner: Scanner, quiet: bool = False) -> dict:
    scanner.start()
    last = ""
    while scanner.status == "running":
        time.sleep(0.5)
        if not quiet:
            msg = "  %-16s %9s files  %s" % (scanner.phase, "{:,}".format(scanner.files_seen), (scanner.current or "")[-70:])
            if msg != last:
                sys.stderr.write("\r" + msg.ljust(110)[:110])
                sys.stderr.flush()
                last = msg
    if not quiet:
        sys.stderr.write("\r" + " " * 110 + "\r")
    scanner.join()
    if scanner.status == "error":
        sys.exit("scan failed: " + scanner.error)
    return scanner.snapshot()


def print_report(snap: dict, top: int) -> None:
    disk = snap["disk"]
    print("ARK Cleanup %s report  %s  (%s)" % (__version__, time.strftime("%Y-%m-%d %H:%M"), snap["platform"]))
    if disk["total"]:
        print("Disk: %s total, %s used, %s free (%d%% full)" % (human(disk["total"]), human(disk["used"]), human(disk["free"]), 100 * disk["used"] // disk["total"]))
    print("Scan: %s files in %s s, %d items" % ("{:,}".format(snap["scan"]["files"]), snap["scan"]["elapsed"], len(snap["items"])))
    print()
    for t in (1, 2, 3):
        b = snap["totals"]["by_tier"].get(t) or snap["totals"]["by_tier"][str(t)]
        print("  Tier %d  %-32s %10s  in %d items" % (t, R.TIER_LABELS[t], human(b["size"]), b["count"]))
    print("  %-40s %10s" % ("Total reclaimable", human(snap["totals"]["all"]["size"])))
    print()
    home = snap["home"].rstrip("/\\") + ("\\" if "\\" in snap["home"] else "/")
    for t in (1, 2, 3):
        rows = [x for x in snap["items"] if not x["keep"] and x["tier"] == t][:top]
        print("Tier %d - %s: top %d of %d by size" % (t, R.TIER_LABELS[t], len(rows), sum(1 for x in snap["items"] if not x["keep"] and x["tier"] == t)))
        print("  %-3s %9s %6s  %-24s %s" % ("#", "size", "age", "category", "path"))
        for i, it in enumerate(rows, 1):
            print("  %-3d %9s %6s  %-24s %s" % (i, human(it["size"]), "%dd" % it["age_days"], it["label"][:24], it["path"].replace(home, "~" + home[-1], 1)))
            print("  %-3s %9s %6s  %-24s   - %s" % ("", "", "", "", it["reason"].replace(home, "~" + home[-1])[:150]))
        print()
    kept = [x for x in snap["items"] if x["keep"]]
    if kept:
        print("%d item(s) marked keep are hidden (%s)." % (len(kept), human(sum(x["size"] for x in kept))))
    if snap["hints"]:
        print("Also consider:")
        for h in snap["hints"]:
            print("  - %s%s" % (h["title"], ("\n      " + h["cmd"]) if h["cmd"] else ""))


def headless_main(args, scanner: Scanner) -> int:
    snap = run_headless(scanner, quiet=(args.json == "-"))
    if args.report:
        print_report(snap, args.top)
    if args.json:
        snap.pop("categories", None)
        text = json.dumps(snap, indent=2)
        if args.json == "-":
            print(text)
        else:
            Path(args.json).write_text(text, encoding="utf-8")
            print("wrote %s" % args.json, file=sys.stderr)
    return 0


# ----------------------------------------------------------------- entry points
# `ark-cleanup` / classic.py (classic screen) and `ark-cleanup-app` / app.py / python -m ark_cleanup (guided screen).
CLASSIC_DOC = "ARK Cleanup: find what can go and free the space, from a local screen or the terminal."
GUIDED_DOC = "ARK Cleanup, guided screen: a plain-language way to free up disk space, served locally."
NO_FLASK = ("Flask is not installed. Run `uv run app.py`, or `pip install -r requirements.txt` first, "
            "or use `python3 classic.py` for the dependency-free screen.")


def make_parser(prog: str, description: str) -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(prog=prog, description=description)
    add_server_args(p)
    add_headless_args(p)
    add_scan_args(p)
    p.add_argument("--version", action="version", version="ark-cleanup " + __version__)
    return p


def main_classic(argv=None) -> int:
    """Classic screen (standard library only), or a headless report."""
    args = make_parser("ark-cleanup", CLASSIC_DOC).parse_args(argv)
    scanner = build_scanner(args)
    if args.report or args.json:
        return headless_main(args, scanner)
    from .server import serve
    serve(scanner, port=args.port, open_browser=not args.no_browser)
    return 0


def main_guided(argv=None) -> int:
    """Guided screen (Flask), or a headless report."""
    args = make_parser("ark-cleanup-app", GUIDED_DOC).parse_args(argv)
    scanner = build_scanner(args)
    if args.report or args.json:
        return headless_main(args, scanner)
    try:
        from .web import serve
    except ImportError:
        sys.exit(NO_FLASK)
    serve(scanner, port=args.port, open_browser=not args.no_browser)
    return 0
