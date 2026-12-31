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
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
runner = runpy.run_path(str(ROOT / "tools/build/run.py"))
paths = runpy.run_path(str(ROOT / "tools/build/paths.py"))
fixture = ROOT / "tools/build/fixtures/web"


class Runner(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.path = Path(temp.name)
        self.source = self.path / "project"
        self.out = self.path / "output"
        self.out.mkdir()
        shutil.copytree(fixture, self.source)

    def refuses(self, recipe="web-v1", why=""):
        with self.assertRaisesRegex(runner["Refused"], why):
            runner["build"](recipe, self.source, self.out)
        self.assertFalse(list(self.out.iterdir()))

    def test_only_what_the_compiler_makes_comes_out(self):
        """Ayrport adds ayr.json and what it names from the project itself."""
        (self.source / "about").mkdir()
        for name in ("ayr.json", "notes.txt", "about/cover.webp"):
            (self.source / name).write_text("{}")
        runner["build"]("web-v1", self.source, self.out)
        self.assertEqual({file.suffix for file in self.out.rglob("*") if file.is_file()}, {".html", ".js"})

    @unittest.skipUnless(os.environ.get("TEST_GODOT"), "requires the pinned Godot export tools")
    def test_godot(self):
        self.source = self.path / "godot"
        shutil.copytree(ROOT / "tools/build/fixtures/godot", self.source)
        (self.source / "about").mkdir()
        (self.source / "about/cover.png").write_bytes(b"not for the game")
        runner["build"]("godot-v1", self.source, self.out)
        self.assertTrue({"index.html", "index.js", "index.pck", "index.wasm"} <= {file.name for file in self.out.iterdir()})
        self.assertNotIn(b"about/cover", (self.out / "index.pck").read_bytes())

    def test_checks_what_a_compiler_left(self):
        """The code of a project can run in Godot's editor, so it could have written anything."""
        def leaves(make):
            def export(project, release, scratch, env):
                (release / "index.html").write_text("game")
                make(project, release)
            with patch.dict(runner["build"].__globals__, godot=export):
                self.refuses("godot-v1")

        leaves(lambda project, release: (release / "index.pck").symlink_to(project / "main.ts"))
        leaves(lambda project, release: (release / "assets").symlink_to(project))
        leaves(lambda project, release: os.link(project / "main.ts", release / "index.pck"))
        leaves(lambda project, release: os.mkfifo(release / "index.pck"))
        leaves(lambda project, release: (release / ".hidden").write_text("x"))
        leaves(lambda project, release: (release / "Index.html").write_text("x"))
        leaves(lambda project, release: (release / "index.html").write_text(""))
        leaves(lambda project, release: (release / "index.html").unlink())

    def test_a_contents_list_of_the_compilers_does_not_count(self):
        def export(project, release, scratch, env):
            for name in ("index.html", "index.pck", "ayr.json"):
                (release / name).write_text("made")

        with patch.dict(runner["build"].__globals__, godot=export):
            runner["build"]("godot-v1", self.source, self.out)
        self.assertEqual({file.name for file in self.out.iterdir()}, {"index.html", "index.pck"})

    def test_rejects_unsafe_inputs(self):
        for name in ("vite.config.js", "package.json", ".env", "secrets.json", "addon.gdextension"):
            with self.subTest(name=name):
                item = self.source / name
                item.write_text("not allowed")
                self.refuses()
                item.unlink()
        (self.source / "linked").symlink_to(self.source / "main.ts")
        self.refuses(why="Linked")

    def test_names(self):
        for name in ("a//b", "/a", "../a", "a/.", "a./b", "a /b", " a", "a\\b", "a:b", ".env", "x/.git/a", "NUL.txt", "a/con", "a\nb",
                     "a\u202eb", "node_modules/a.js", "main.js.map", "id_rsa", "server.pem", "my-secrets.json", "x" * 241, ""):
            with self.subTest(name=name), self.assertRaises(paths["Refused"]):
                paths["check_name"](name)
        for name in ("index.html", "levels/secret garden.webp", "é/ü (2).png", "a.b.c", "keys/monkey.json", "contour.txt"):
            paths["check_name"](name)

    def test_no_external_modules(self):
        for dependency in ("https://example.invalid/a.js", "bare", "../absent.ts"):
            with self.subTest(dependency=dependency):
                (self.source / "main.ts").write_text(f'import "{dependency}";')
                self.refuses()

    def test_deterministic_lazy_build(self):
        def build(out):
            runner["build"]("web-v1", self.source, out)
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
