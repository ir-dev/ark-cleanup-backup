"""Entry script frozen into ARK Cleanup.app (see ark_cleanup.spec). Everything else lives in ark_cleanup.desktop."""
import sys

from ark_cleanup.desktop import main

if __name__ == "__main__":
    sys.exit(main())
