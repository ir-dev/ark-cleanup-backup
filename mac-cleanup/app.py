#!/usr/bin/env python3
# /// script
# requires-python = ">=3.9"
# dependencies = ["flask>=3.0"]
# ///
"""ARK Cleanup, guided screen: a plain-language way to free up disk space, served locally with Flask.

    uv run app.py                  # no setup: uv fetches Flask for this run
    python3 app.py                 # if Flask is already installed (pip install -r requirements.txt)
    python3 app.py --report        # headless terminal report, same as classic.py

Installed as a package (pip / uv tool install) the same command is `ark-cleanup-app`; the macOS app
bundle (packaging/macos) runs this screen too.
"""
from __future__ import annotations

import os
import sys

if sys.version_info < (3, 9):
    sys.exit("ARK Cleanup needs Python 3.9 or newer (found %s)." % sys.version.split()[0])

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from ark_cleanup.cli import main_guided  # noqa: E402

if __name__ == "__main__":
    sys.exit(main_guided())
