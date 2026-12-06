"""`python -m ark_cleanup`: the guided screen (needs Flask), same arguments as app.py."""
import sys

from .cli import main_guided

if __name__ == "__main__":
    sys.exit(main_guided())
