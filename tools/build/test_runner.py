# SPDX-License-Identifier: Apache-2.0
"""Trusted fixtures only. No package installs or external services."""
import hashlib
import json
import os
from pathlib import Path
import runpy
import shutil
import subprocess
import tempfile
import unittest
from unittest.mock import patch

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

    def add_preview(self):
        manifest = self.source / "ayrport-game.json"
        data = json.loads(manifest.read_bytes())
        data["previews"] = [{"slug": "intro", "mode": "view", "title": "Sunrise", "durationSeconds": 8}]
        manifest.write_text(json.dumps(data))
        preview = self.source / "previews/intro"
        (preview / "images").mkdir(parents=True)
        (preview / "index.html").write_text('<img src="./images/dawn.gif" alt="Sunrise">')
        (preview / "images/dawn.gif").write_bytes(bytes.fromhex(
            "47494638396101000100800000ff66000000002c00000000010001000002024401003b"))
        return preview

    def check_preview(self, recipe):
        preview = self.add_preview()
        if recipe == "godot-v1":
            (preview / "export_presets.cfg").write_text("preview data")
        (self.source / "notes.txt").write_text("private")
        runner["build"](recipe, self.source, self.out)
        for name in ("ayrport-game.json", "previews/intro/index.html", "previews/intro/images/dawn.gif"):
            self.assertEqual((self.out / name).read_bytes(), (self.source / name).read_bytes())
        self.assertFalse(list(self.out.rglob("notes.txt")))

    def test_web_static_preview(self):
        self.check_preview("web-v1")
        self.assertFalse(list(self.out.rglob("*.ts")))

    @unittest.skipUnless(os.environ.get("TEST_GODOT"), "requires the pinned Godot export tools")
    def test_godot_static_preview(self):
        self.source = self.path / "godot"
        shutil.copytree(ROOT / "examples/godot-starters/blank-2d", self.source)
        # The trusted preset replaces the project-root file only. A static preview is independent.
        self.check_preview("godot-v1")
        self.assertEqual((self.out / "previews/intro/export_presets.cfg").read_text(), "preview data")
        self.assertNotIn(b"res://previews/", (self.out / "index.pck").read_bytes())

    def test_refuses_invalid_previews_before_compilation(self):
        preview = self.add_preview()
        with patch.dict(runner["build"].__globals__, run=self.fail):
            for name in ("other/index.html", "intro/api/unsafe", "intro/Index.html"):
                with self.subTest(name=name):
                    extra = preview.parent / name
                    extra.parent.mkdir(exist_ok=True)
                    extra.write_text("do not publish")
                    with self.assertRaises(runner["Refused"]):
                        runner["build"]("web-v1", self.source, self.out)
                    extra.unlink()
            entry = preview / "index.html"
            entry.write_bytes(b"")
            with self.assertRaisesRegex(runner["Refused"], "nonempty"):
                runner["build"]("web-v1", self.source, self.out)
            entry.unlink()
            with self.assertRaises(runner["Refused"]):
                runner["build"]("web-v1", self.source, self.out)
            entry.symlink_to(self.source / "index.html")
            with self.assertRaises(runner["Refused"]):
                runner["build"]("web-v1", self.source, self.out)
        self.assertFalse(list(self.out.iterdir()))

    def test_rejects_compiler_preview_collision(self):
        self.add_preview()

        def collide(project, release, scratch, env):
            self.assertFalse((project / "previews").exists())
            (release / "previews").symlink_to(project)

        with patch.dict(runner["build"].__globals__, godot=collide):
            with self.assertRaisesRegex(runner["Refused"], "conflicts"):
                runner["build"]("godot-v1", self.source, self.out)
        self.assertFalse(list(self.out.iterdir()))

    def test_the_add_ons_declaration_counts_when_the_project_has_none(self):
        """What sdk/godot/addons/ayrport/export_plugin.gd leaves in every export of a game that uses it."""
        written = dict(schemaVersion=3, runtime="web", entrypoint="index.html", action="play", categories=["game"])

        def export(project, release, scratch, env):
            (release / "index.html").write_text("game")
            (release / "index.pck").write_text("data")
            (release / "ayrport-game.json").write_text(json.dumps(written))

        manifest = self.source / "ayrport-game.json"
        self.add_preview()
        own = json.loads(manifest.read_bytes())
        # The compiler makes what the preview shares.
        own["previews"][0]["shared"] = ["index.pck"]
        manifest.write_text(json.dumps(own))
        with patch.dict(runner["build"].__globals__, godot=export):
            runner["build"]("godot-v1", self.source, self.out)
            self.assertEqual(json.loads((self.out / "ayrport-game.json").read_bytes()), own)
            manifest.write_text(json.dumps(own).replace("index.pck", "other.pck"))
            other = self.path / "other"
            other.mkdir()
            with self.assertRaisesRegex(runner["Refused"], "share"):
                runner["build"]("godot-v1", self.source, other)
            shutil.rmtree(self.source / "previews")
            manifest.unlink()
            runner["build"]("godot-v1", self.source, other)
            self.assertEqual(json.loads((other / "ayrport-game.json").read_bytes()), written)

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
