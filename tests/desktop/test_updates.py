"""Offline release round trips. No publisher credentials, GitHub or installer launch."""

import base64
import hashlib
import io
import json
import tempfile
import unittest
from dataclasses import asdict
from pathlib import Path
from unittest.mock import patch

from artas import updates
from artas.release_info import VERSION, Release, public_key, version_number
from cryptography.exceptions import InvalidSignature
from cryptography.hazmat.primitives.asymmetric.ed25519 import Ed25519PrivateKey


class UpdateTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.folder = Path(temp.name) / "тест обновлений"
        self.key = Ed25519PrivateKey.generate()
        self.public = self.key.public_key()
        self.content = b"fixture" * 123456
        self.version = f"{version_number(VERSION)[0] + 1}.0.0"
        self.release = Release(self.version, len(self.content), hashlib.sha256(self.content).hexdigest())
        self.raw = self.sign(self.release)
        self.progress = []
        self.requests = []

    def sign(self, release):
        data = asdict(release)
        data["signature"] = base64.b64encode(self.key.sign(release.payload())).decode("ascii")
        return json.dumps(data).encode()

    def request(self, url):
        self.requests.append(url)
        if url.endswith("/release.json"):
            return io.BytesIO(self.raw)
        self.assertEqual(url, f"{updates.BASE}/download/v{self.version}/{self.release.filename}")
        return io.BytesIO(self.content)

    def transfer(self):
        return updates.download(self.folder, self.public, self.progress.append, self.request)

    def test_roundtrip(self):
        self.assertEqual(self.transfer(), self.release)
        self.assertEqual(updates.cached(self.folder, self.public), self.release)
        self.assertTrue(self.progress[-1].endswith("100%"))
        self.assertEqual(len(self.requests), 2)
        with (
            patch.object(updates, "public_key", return_value=self.public),
            patch("subprocess.Popen") as run,
        ):
            updates.install(self.folder, self.folder, True)
            args = run.call_args.args[0]
            self.assertIn("/ARTASRESTART=1", args)
            self.assertIn(f"/DIR={self.folder}", args)
            self.assertIn("/VERYSILENT", args)
            (self.folder / self.release.filename).write_bytes(b"tamper")
            with self.assertRaises(ValueError):
                updates.install(self.folder, self.folder, True)
            run.assert_called_once()

    def test_unknown_signing_key_and_version_tampering(self):
        with self.assertRaises(InvalidSignature):
            Release.parse(self.raw, public_key())
        self.raw = self.raw.replace(self.version.encode(), b"99.0.0")
        with self.assertRaises(InvalidSignature):
            self.transfer()
        self.assertEqual(len(self.requests), 1)
        self.assertFalse(self.folder.exists())

    def test_reject_incomplete_corrupt_and_oversized_downloads(self):
        content = self.content
        for self.content in (content[:-1], b"z" + content[1:], content + b"z"):
            with self.assertRaises(ValueError):
                self.transfer()
            self.assertFalse(list(self.folder.iterdir()))

    def test_reject_bad_versions(self):
        for version in ("../escape", "-1.0.0", "0.1.1 ", "01.2.3", [2, 0, 0], "1.0.0\n"):
            with self.assertRaises(ValueError):
                version_number(version)

    def test_no_downgrade(self):
        for version in ("0.0.0", VERSION):
            self.raw = self.sign(Release(version, 1, "0" * 64))
            self.assertIsNone(self.transfer())
        self.assertFalse(self.folder.exists())

    def test_no_cross_site_redirect(self):
        for url in ("http://github.com/x", "https://github.com.example.com/x", "file:///x"):
            with self.assertRaises(ValueError):
                updates.GithubRedirect().redirect_request(None, None, 302, "", {}, url)
