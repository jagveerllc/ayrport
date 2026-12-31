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
import zipfile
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
        shutil.copyfile(ROOT / "spa/ayrport/public/icon-512.png", self.source / "about/cover.png")
        contents = {"id": "5b0f4a53-9a0c-4b0e-8f0c-2f5a0f6b6d11", "version": "1.2.0", "creators": [{"name": "Mara Example"}],
                    "description": "Plant lilies.", "cover": {"file": "about/cover.png", "alt": "A lily"}}
        (self.source / "ayr.json").write_text(json.dumps(contents))
        runner["build"]("godot-v1", self.source, self.out)
        made = {file.relative_to(self.out).as_posix() for file in self.out.rglob("*") if file.is_file()}
        self.assertTrue({"ayr.json", "about/cover.png", "index.html", "index.js", "index.pck", "index.wasm", "licenses/godot.txt"} <= made)
        self.assertNotIn(b"about/cover", (self.out / "index.pck").read_bytes())
        whole = json.loads((self.out / "ayr.json").read_text())
        self.assertEqual(("Tide pool", contents["id"], "index.html"), (whole["title"], whole["id"], whole["entry"]))
        self.assertEqual({file["path"] for file in whole["files"]}, made - {"ayr.json"})

        # Once more from what was made, as Studio does it. The project has a preset of its own with another name now.
        shutil.copyfile(self.out / "ayr.json", self.source / "ayr.json")
        (self.source / "tests").mkdir()
        (self.source / "tests/test_lily.gd").write_text("not a script")
        shutil.rmtree(self.out)
        self.out.mkdir()
        self.refuses("godot-v1", "test_lily.gd has a mistake")
        (self.source / "export_presets.cfg").write_text(
            '[preset.0]\nname="For players \\"all\\""\nplatform="Ayrport (.ayr)"\nexport_filter="all_resources"\ninclude_filter=""\n'
            'exclude_filter="tests/*"\nexport_path=""\n\n[preset.0.options]\n\npage/keyboard_on_phones=true\n')
        runner["build"]("godot-v1", self.source, self.out)
        self.assertEqual(whole["id"], json.loads((self.out / "ayr.json").read_text())["id"])
        self.assertIn(b'"keyboard":true', (self.out / "index.html").read_bytes())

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

    def test_unpacks_nothing_unsafe(self):
        """The code of a project ran where its file was made."""
        file, release = self.path / "game.ayr", self.path / "release"
        def refused(*entries):
            with zipfile.ZipFile(file, "w", zipfile.ZIP_DEFLATED) as archive:
                for name, body in entries:
                    archive.writestr(name, body)
            shutil.rmtree(release, ignore_errors=True)
            release.mkdir()
            with self.assertRaises((runner["Refused"], OSError)):
                runner["unpack"](file, release)

        refused(("../out.txt", b"x"))
        refused((".env", b"x"))
        refused(("index.html", b"x"), ("index.html", b"y"))
        refused(("index.html", b"x"), ("index.html/a", b"y"))
        refused(("zeros.bin", bytes(129 * 1024**2)))
        file.unlink()
        file.symlink_to(self.source / "main.ts")
        with self.assertRaises(runner["Refused"]):
            runner["unpack"](file, release)
        self.assertFalse((self.path / "out.txt").exists())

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
                     "a\u202eb", "node_modules/a.js", ".gdignore/a", "main.js.map", "id_rsa", "server.pem", "my-secrets.json", "x" * 241, ""):
            with self.subTest(name=name), self.assertRaises(paths["Refused"]):
                paths["check_name"](name)
        for name in ("index.html", "levels/secret garden.webp", "é/ü (2).png", "a.b.c", "keys/monkey.json", "contour.txt", "art/.gdignore"):
            paths["check_name"](name)

    def test_ordinary_projects(self):
        """As Vite's own starters are: a public folder, names from the project's folder, links and namespaces."""
        for name, text in {
            "index.html": '<!doctype html><link rel="icon" href="/icon.svg"><a href="https://example.com/">More</a>'
                          '<script type="module" src="/src/main.ts"></script>',
            "src/main.ts": '// From https://example.com/docs\nimport "./style.css";\nimport picture from "/art/a.svg";\n'
                           'document.body.append(document.createElementNS("http://www.w3.org/2000/svg", "svg"), picture);',
            "src/style.css": 'body { background: url("/icon.svg"); }',
            "art/a.svg": '<svg xmlns="http://www.w3.org/2000/svg"/>',
            "public/icon.svg": '<svg xmlns="http://www.w3.org/2000/svg"/>',
        }.items():
            (self.source / name).parent.mkdir(exist_ok=True)
            (self.source / name).write_text(text)
        runner["build"]("web-v1", self.source, self.out)
        page = (self.out / "index.html").read_text()
        self.assertIn('href="./icon.svg"', page)
        self.assertIn('href="https://example.com/"', page)
        self.assertRegex(page, r'src="\./assets/[^"]+\.js"')
        self.assertTrue((self.out / "icon.svg").is_file())

    def test_no_external_modules(self):
        for dependency, why in (("https://example.invalid/a.js", "Only relative imports are allowed, not “https:"),
                                ("bare", "Only relative imports are allowed, not “bare”"), ("../absent.ts", "main.ts names something outside the project"),
                                ("./absent.ts", "absent.ts"), ("/absent.ts", "main.ts names /absent.ts, which isn’t in the project")):
            with self.subTest(dependency=dependency):
                (self.source / "main.ts").write_text(f'import "{dependency}";')
                self.refuses(why=why)

    def test_takes_in_nothing_from_outside(self):
        """However a project names a file of the machine that builds it."""
        secret = self.path / "secret.css"
        secret.write_text(".secret-of-the-machine { color: red }" * 200) # Too large to be written into the page.
        far = "./" + "../" * 12 + str(secret)[1:]
        for name in (far, str(secret)):
            for file, text in (("index.html", f'<!doctype html><link rel="stylesheet" href="{name}"><script type="module" src="./main.ts"></script>'),
                               ("index.html", f'<!doctype html><img src="{name}"><script type="module" src="./main.ts"></script>'),
                               ("main.ts", f'import text from "{name}?raw"; document.body.append(text);'),
                               ("main.ts", f'document.body.append(String(new URL("{name}", import.meta.url)));'),
                               ("main.ts", f'document.body.append(JSON.stringify(import.meta.glob("{name}", {{ query: "?raw", eager: true }})));'),
                               ("a.css", f'@import "{name}";'), ("a.css", f'body {{ background: url("{name}"); }}')):
                with self.subTest(text=text):
                    shutil.rmtree(self.source)
                    shutil.copytree(fixture, self.source)
                    shutil.rmtree(self.out)
                    self.out.mkdir()
                    (self.source / file).write_text(text)
                    if file == "a.css":
                        (self.source / "main.ts").write_text('import "./a.css";')
                    try:
                        runner["build"]("web-v1", self.source, self.out)
                    except runner["Refused"]:
                        pass
                    self.assertFalse([made for made in self.out.rglob("*") if made.is_file() and b"secret-of-the-machine" in made.read_bytes()])

    def test_ends(self):
        with self.assertRaisesRegex(runner["Refused"], "stopped after 1 seconds"):
            runner["run"](["sleep", "20"], dict(os.environ), self.path, 1)

    def test_says_where_a_mistake_is(self):
        for text in ("const a = 1;\nlet b = ;", "const a = 1;\nconst a = 2;"):
            (self.source / "main.ts").write_text(text)
            with self.assertRaises(runner["Refused"]) as caught:
                runner["build"]("web-v1", self.source, self.out)
            self.assertRegex(str(caught.exception), r"main\.ts:[23]")
            self.assertNotIn(str(self.path), str(caught.exception))
            self.assertNotIn("node_modules", str(caught.exception))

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

    def test_plays_only_a_work_and_an_order(self):
        with self.assertRaisesRegex(runner["Refused"], "Supply a work"):
            runner["build"]("play-v1", self.source, self.out)

    @unittest.skipUnless(os.environ.get("BROWSER_EXECUTABLE"), "requires a browser that can use its own sandbox, so not root")
    def test_plays_on_two_screens(self):
        """The rest of what a report says, the format's own tests have."""
        job = self.path / "job"
        (job / "work").mkdir(parents=True)
        (job / "work/index.html").write_text("<!doctype html><title>Tide</title><p>Low tide</p><script>throw new Error('No water')</script>")
        (job / "work/ayr.json").write_text(json.dumps({"title": "Tide", "entry": "index.html", "previews": [
            {"id": "ebb", "mode": "excerpt", "title": "Ebb", "seconds": 1, "entry": "index.html?preview=ebb"}]}))
        (job / "test.json").write_text('{"route": [{"jump": 1}], "seconds": 1}')
        runner["build"]("play-v1", job, self.out)
        self.assertEqual([file.name for file in self.out.iterdir()], ["report.json"])
        runs = json.loads((self.out / "report.json").read_text())["runs"]
        self.assertEqual([("wide", None), ("phone", None), ("wide", "ebb"), ("phone", "ebb")], [(run["screen"], run["preview"]) for run in runs])
        # A preview that never ends doesn't take the time of everything else.
        self.assertIn("isn't at its end after 12 seconds", runs[2]["problems"][0]["text"])
        for run in runs[:2]:
            errors = [problem["text"] for problem in run["problems"] if problem["severity"] == "error"]
            self.assertTrue(any("No water" in text for text in errors), errors)
            self.assertTrue(any(text.startswith("source/route.json can't be read") for text in errors), errors)
            self.assertIn("Low tide", run["pictures"][0]["text"])


if __name__ == "__main__":
    unittest.main()
