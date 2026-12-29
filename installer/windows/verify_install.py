"""Install the actual release into a temporary directory without changing Windows registration."""

import filecmp
import subprocess
import sys
import tempfile
from pathlib import Path


def check(installer, bundle, version):
    with tempfile.TemporaryDirectory(prefix="Artas установка ") as name:
        target = Path(name) / "Artas test"
        profile = target / "data" / "desktop-ui.json"
        profile.parent.mkdir(parents=True)
        profile.write_bytes(b'{"welcome":false}')
        sample = target / "models" / "user-file.txt"
        sample.parent.mkdir(parents=True)
        sample.write_text("unchanged", encoding="ascii")
        subprocess.run(
            [
                installer,
                "/VERYSILENT",
                "/SUPPRESSMSGBOXES",
                "/NORESTART",
                "/ARTASTEST=1",
                "/NOICONS",
                "/TASKS=",
                "/NOCLOSEAPPLICATIONS",
                f"/DIR={target}",
            ],
            check=True,
            timeout=180,
        )
        if sample.read_text(encoding="ascii") != "unchanged":
            raise RuntimeError("User data changed during installation")
        if f"Version={version}" not in (target / "Artas.install.ini").read_text(encoding="ascii"):
            raise RuntimeError("Installed version marker missing")
        files = [p for p in bundle.rglob("*") if p.is_file()]
        for src in files:
            path = src.relative_to(bundle)
            if not (target / path).is_file() or not filecmp.cmp(src, target / path, shallow=False):
                raise RuntimeError(f"Missing or changed file in installer: {path}")
        subprocess.run([target / "Artas.exe", "--self-test"], cwd=target, check=True, timeout=90)
        if profile.read_bytes() != b'{"welcome":false}' or list(target.glob(".artas-test-*")):
            raise RuntimeError("The installed build modified the user profile or left a test folder")
        print(f"Verified {len(files)} installed files and ran installed self-test.")


if __name__ == "__main__":
    check(Path(sys.argv[1]).resolve(), Path(sys.argv[2]).resolve(), sys.argv[3])
