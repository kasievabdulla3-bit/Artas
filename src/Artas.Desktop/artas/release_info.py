"""Format shared by the Windows release publisher and the installed client."""

import base64
import hashlib
import json
import re
from dataclasses import dataclass
from pathlib import Path

from cryptography.hazmat.primitives.asymmetric.ed25519 import Ed25519PublicKey

CHANNEL = "kasievabdulla3-bit/Artas"
ASSETS = Path(__file__).parent / "assets"
VERSION = (ASSETS / "version.txt").read_text(encoding="ascii").strip()
PUBLIC_KEY = ASSETS / "release.pub"
MAX_SETUP_BYTES = 512 * 1024 * 1024


def version_number(text):
    if not isinstance(text, str) or not re.fullmatch(
        r"(?:0|[1-9][0-9]{0,4})(?:\.(?:0|[1-9][0-9]{0,4})){2}", text
    ):
        raise ValueError("Invalid version")
    return tuple(map(int, text.split(".")))


def public_key():
    return Ed25519PublicKey.from_public_bytes(
        base64.b64decode(PUBLIC_KEY.read_bytes().strip(), validate=True)
    )


@dataclass(frozen=True)
class Release:
    version: str
    size: int
    sha256: str

    def __post_init__(self):
        version_number(self.version)
        if type(self.size) is not int or not 0 < self.size <= MAX_SETUP_BYTES:
            raise ValueError("Invalid installer size")
        if not isinstance(self.sha256, str) or not re.fullmatch("[0-9a-f]{64}", self.sha256):
            raise ValueError("Invalid digest")

    @property
    def filename(self):
        return f"ArtasSetup-{self.version}-win-x64.exe"

    def payload(self):
        return f"Artas-win-x64\n{self.version}\n{self.size}\n{self.sha256}\n".encode("ascii")

    def verify_file(self, path):
        with path.open("rb") as stream:
            if (
                path.stat().st_size != self.size
                or hashlib.file_digest(stream, "sha256").hexdigest() != self.sha256
            ):
                raise ValueError("Installer verification failed")

    @classmethod
    def parse(cls, raw, key):
        if len(raw) > 4096:
            raise ValueError("Manifest too large")
        data = json.loads(raw)
        if not isinstance(data, dict) or set(data) != {"version", "size", "sha256", "signature"}:
            raise ValueError("Invalid manifest")
        signature = base64.b64decode(data.pop("signature"), validate=True)
        release = cls(**data)
        key.verify(signature, release.payload())
        return release
