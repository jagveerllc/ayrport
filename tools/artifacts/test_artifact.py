# SPDX-License-Identifier: Apache-2.0
import io
import runpy
import subprocess
import sys
import tempfile
import unittest
import wave
import zipfile
from pathlib import Path

CLI = Path(__file__).with_name("artifact.py")
artifact = runpy.run_path(str(CLI))
Refused = artifact["Refused"]


class Artifacts(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)

    def build(self, source, label=None):
        package = io.BytesIO()
        artifact["build"](source, package, label)
        return zipfile.ZipFile(package)

    def test_commands_and_reproducibility(self):
        def cli(*args):
            return subprocess.run([sys.executable, "-I", CLI, *args], cwd=self.root,
                                  capture_output=True).returncode

        self.assertEqual(cli("init", "hello"), 0)
        self.assertEqual(cli("pack", "hello", "--out", "one.zip"), 0)
        self.assertEqual(cli("check", "one.zip"), 0)
        self.assertEqual(cli("pack", "hello", "--out", "two.zip"), 0)
        self.assertEqual((self.root / "one.zip").read_bytes(), (self.root / "two.zip").read_bytes())
        self.assertNotEqual(cli("pack", "hello", "--out", "two.zip"), 0)
        self.assertNotEqual(cli("pack", "hello", "--out", "hello/out.zip"), 0)

    def test_media_preserves_original_and_escapes_label(self):
        source = self.root / "sound.wav"
        with wave.open(str(source), "wb") as wav:
            wav.setparams((1, 1, 8000, 0, "NONE", "NONE"))
            wav.writeframes(bytes([128]) * 800)
        with self.build(source, 'Sea "<air>"') as package:
            self.assertEqual(package.read("media.wav"), source.read_bytes())
            page = package.read("index.html")
            self.assertIn(b'<audio controls', page)
            self.assertIn(b'Sea &quot;&lt;air&gt;&quot;', page)

    def test_only_selected_input_is_sent(self):
        (self.root / ".env").write_text("test")
        for ext, expected in (("js", b'src="main.js"'), ("mjs", b'type="module"'),
                              ("mp4", b"<video controls"), ("webp", b"<img"),
                              ("txt", b"&lt;em&gt;"), ("html", b"<em>")):
            with self.subTest(ext=ext):
                source = self.root / ("sample." + ext)
                source.write_bytes(b"<em>")
                with self.build(source) as package:
                    self.assertIn(expected, package.read("index.html"))
                    self.assertNotIn(".env", package.namelist())

    def test_unsafe_directories(self):
        (self.root / "index.html").write_text("ok")
        for name in ("INDEX.HTML", "credentials.json", ".env", "__session", "bad\\path"):
            with self.subTest(name=name):
                path = self.root / name
                path.write_text("test")
                with self.assertRaises(Refused):
                    self.build(self.root)
                path.unlink()
        (self.root / "linked.txt").symlink_to(self.root / "index.html")
        with self.assertRaises(Refused):
            self.build(self.root)

    def test_oversized_single_source(self):
        file = self.root / "long.webm"
        with file.open("wb") as fp:
            fp.truncate(artifact["MAX_SOURCE"] + 1)
        with self.assertRaises(Refused):
            self.build(file)


if __name__ == "__main__":
    unittest.main()
