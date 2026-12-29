"""PyInstaller entry point. Keep package-relative imports intact."""

import sys

from artas.__main__ import main

if __name__ == "__main__":
    if sys.argv[1:] == ["--self-test"]:
        from artas.self_test import check

        sys.exit(check())
    sys.exit(main())
