# SPDX-License-Identifier: Apache-2.0
"""Trusted fixtures only. No package installs or external services."""
import hashlib
import os
from pathlib import Path
import runpy
import shutil
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
runner = runpy.run_path(str(ROOT / "tools/build/run.py"))
fixture = ROOT / "examples/web-starters/tidal-light"


class Runner(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.path = Path(temp.name)
        self.source = self.path / "project"
        self.out = self.path / "output"
        self.out.mkdir()
        shutil.copytree(fixture, self.source)

    def test_rejects_unsafe_inputs(self):
        for name in ("vite.config.js", "package.json", ".env", "secrets.json", "addon.gdextension"):
            with self.subTest(name=name):
                item = self.source / name
                item.write_text("not allowed")
                with self.assertRaises(runner["Refused"]):
                    runner["build"]("web-v1", self.source, self.out)
                item.unlink()
        (self.source / "linked").symlink_to(self.source / "main.ts")
        with self.assertRaises(runner["Refused"]):
            runner["build"]("web-v1", self.source, self.out)
        self.assertFalse(list(self.out.iterdir()))

    def test_no_external_modules(self):
        for dependency in ("https://example.invalid/a.js", "bare", "../absent.ts"):
            with self.subTest(dependency=dependency):
                (self.source / "main.ts").write_text(f'import "{dependency}";')
                with self.assertRaises(runner["Refused"]):
                    runner["build"]("web-v1", self.source, self.out)
                self.assertFalse(list(self.out.iterdir()))

    def test_deterministic_lazy_build(self):
        def build(out):
            self.assertEqual(runner["build"]("web-v1", self.source, out)["schemaVersion"], 3)
            return {file.relative_to(out): hashlib.sha256(file.read_bytes()).digest()
                    for file in out.rglob("*") if file.is_file()}
        first = build(self.out)
        other = self.path / "repeat"
        other.mkdir()
        self.assertEqual(first, build(other))
        self.assertEqual(len(list(self.out.glob("assets/*.js"))), 2)
        self.assertFalse(list(self.out.rglob("*.ts")))
        if os.environ.get("BROWSER_EXECUTABLE"):
            subprocess.run(["node", str(ROOT / "tools/build/test-web.mjs"), str(self.out)],
                           timeout=60, check=True)


if __name__ == "__main__":
    unittest.main()
