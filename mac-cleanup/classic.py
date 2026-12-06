#!/usr/bin/env python3
"""ARK Cleanup: find what can go and free the space, from a local screen or the terminal.

    python3 classic.py              # scan, open the classic screen (standard library only)
    python3 classic.py --report     # headless: print the ranked recommendation
    python3 classic.py --json out.json

Installed as a package (pip / uv tool install) the same command is `ark-cleanup`. For the guided,
plain-language screen run app.py (needs Flask): `uv run app.py` or `python3 app.py`.
"""
from __future__ import annotations

import os
import sys

if sys.version_info < (3, 9):
    sys.exit("ARK Cleanup needs Python 3.9 or newer (found %s)." % sys.version.split()[0])

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from ark_cleanup.cli import main_classic  # noqa: E402

if __name__ == "__main__":
    sys.exit(main_classic())
