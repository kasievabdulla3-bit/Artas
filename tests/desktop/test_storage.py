import json
import os
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from artas import storage


class PortableTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name) / "Мой Artas"
        self.root.mkdir()
        self.legacy = self.root.parent / "Roaming" / "artas"
        self.legacy.mkdir(parents=True)
        self.data = self.root / "data"

    def test_import_only_once(self):
        old = self.legacy
        (old / "desktop-chats").mkdir()
        (old / "desktop-chats" / "chat.json").write_bytes(b"{}")
        (old / "artas_config.json").write_text(
            json.dumps(
                {
                    "llama_bin_dir": str(old / "llama-bin"),
                    "trusted_root_path": str(old.parent / "artas-other"),
                }
            ),
            encoding="utf-8",
        )
        self.assertEqual(storage.prepare(self.root, old), self.data)
        config = json.loads((self.data / "artas_config.json").read_text(encoding="utf-8"))
        self.assertEqual(config["llama_bin_dir"], str(self.data / "llama-bin"))
        self.assertEqual(config["trusted_root_path"], str(old.parent / "artas-other"))
        self.assertEqual((self.data / "desktop-chats/chat.json").read_bytes(), b"{}")
        self.assertTrue((old / "artas_config.json").is_file())
        (self.data / "artas_config.json").write_bytes(b"new")
        storage.prepare(self.root, old)
        self.assertEqual((self.data / "artas_config.json").read_bytes(), b"new")

    def test_no_partial_profile_on_interrupted_migration(self):
        (self.legacy / "desktop-ui.json").write_bytes(b"{}")
        with patch("shutil.copytree", side_effect=OSError("disk full")), self.assertRaises(OSError):
            storage.prepare(self.root, self.legacy)
        self.assertFalse(self.data.exists())
        self.assertTrue((self.legacy / "desktop-ui.json").exists())
        self.assertEqual(list(self.root.iterdir()), [])

    def test_no_fallback_to_appdata(self):
        self.data.write_bytes(b"not a directory")
        with self.assertRaises(OSError):
            storage.prepare(self.root, self.legacy)
        self.assertEqual(list(self.legacy.iterdir()), [])

    def test_profile_and_cache_ignore_current_directory(self):
        with patch.dict(os.environ, {"ARTAS_DATA_DIRECTORY": str(self.legacy)}):
            storage.configure(storage.prepare(self.root))
            self.assertTrue((self.root / "models").is_dir())
            self.assertEqual(Path(os.environ["ARTAS_DATA_DIRECTORY"]), self.data)
            for name in ("QML_DISK_CACHE_PATH", "QT_SHADER_CACHE_DIR", "DOTNET_BUNDLE_EXTRACT_BASE_DIR"):
                self.assertTrue(Path(os.environ[name]).is_relative_to(self.data))

    def test_installed_root_uses_executable(self):
        with patch("sys.frozen", True, create=True), patch("sys.executable", str(self.root / "Artas.exe")):
            self.assertEqual(storage.application_root(), self.root)
