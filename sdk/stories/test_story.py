"""Local creator tools. Run with python3 -B -m unittest discover -s sdk/stories."""

import io
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
import urllib.error
import urllib.request
import zipfile

import story


class StoryTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.project = Path(folder.name) / "first-light"
        story.starter(self.project)
        self.source = self.project / "story.json"
        self.data = json.loads(self.source.read_text("utf-8"))

    def test_init_protects_existing_work(self):
        with self.assertRaises(FileExistsError):
            story.starter(self.project)
        story.validate(self.data)

    def test_malformed_story_has_field_diagnostics(self):
        for field, bad in (("id", "invalid/slug"), ("language", ""), ("formatVersion", 2),
                           ("title", "   "), ("scenes", []), ("excerpts", [None])):
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, field):
                story.validate({**self.data, field: bad})
        self.source.write_text('{"id":"a","id":"b"}', "utf-8")
        with self.assertRaisesRegex(ValueError, "duplicate property"):
            story.load(self.project)

    def test_script_errors_are_actionable(self):
        first = self.data["scenes"][0]
        reveal = {"label": "Open", "reveal": "Snow", "atSeconds": 8}
        for field, bad in (("id", "letter"), ("next", "platform"), ("next", "missing"),
                           ("text", [""]), ("interaction", reveal), ("durationSeconds", -2)):
            scenes = [{**first, field: bad}, *self.data["scenes"][1:]]
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, "scenes"):
                story.validate({**self.data, "scenes": scenes})

    def test_excerpt_contract(self):
        sample = self.data["excerpts"][0]
        cases = [[sample, sample], [{**sample, "scenes": ["letter", "platform"]}],
                 [{**sample, "routeId": "missing"}], [{**sample, "scenes": ["missing"]}],
                 [{**sample, "durationSeconds": 0}], [{**sample, "outcome": "won"}],
                 [{**sample, "slug": f"sample-{n}"} for n in range(21)]]
        for values in cases:
            with self.subTest(samples=len(values)), self.assertRaisesRegex(ValueError, "excerpts"):
                story.validate({**self.data, "excerpts": values})

    def test_author_asset_allowlist(self):
        for asset in ["../secret.txt", "audio/../../secret.txt", "https://example.org/voice.js",
                      "art/.secret", "audio/readme.txt\n", "/art/app.js"]:
            self.source.write_text(json.dumps({**self.data, "assets": [asset]}), "utf-8")
            with self.subTest(asset=asset), self.assertRaises(ValueError):
                story.load(self.project)
        self.source.write_text(json.dumps({**self.data, "assets": ["art/bay.webp"]}), "utf-8")
        with self.assertRaisesRegex(ValueError, "missing"):
            story.load(self.project)
        (self.project / "art").mkdir()
        (self.project / "art/bay.webp").symlink_to(self.source)
        with self.assertRaisesRegex(ValueError, "invalid asset path"):
            story.load(self.project)

    def test_zip_reproducibility_and_credits(self):
        (self.project / "notes.txt").write_text("Editorial notes", "utf-8")
        _, files = story.load(self.project)
        blob = story.package(files)
        self.assertEqual(blob, story.package(dict(reversed(list(files.items())))))
        with zipfile.ZipFile(io.BytesIO(blob)) as z:
            self.assertIsNone(z.testzip())
            self.assertEqual(z.read("ayrport.v2.js"), (story.SDK.parent / "javascript/ayrport.v2.js").read_bytes())
            self.assertIn("LICENSE", z.namelist())
            self.assertIn("NOTICE", z.namelist())
            self.assertNotIn("notes.txt", z.namelist())
            self.assertNotIn("bridge/preview.html", z.namelist())
            manifest = json.loads(z.read("ayrport-game.json"))
            self.assertEqual(manifest["schemaVersion"], 2)
            self.assertNotIn("gamelets", manifest)
            self.assertEqual(manifest["story"]["routes"], ["platform", "letter"])
            self.assertNotIn("scenes", manifest["story"]["excerpts"][0])

    def test_agrees_with_the_story_editor(self):
        """The Studio's editor makes the same package and refuses the same stories (story-package.spec.ts)."""
        shared = json.loads((story.SDK.parents[1] / "test/fixtures/story-package.json").read_text("utf-8"))
        data = shared["story"]
        self.source.write_text(json.dumps(data), "utf-8")
        for asset in ("art/door.svg", "audio/hall.mp3"):
            (self.project / asset).parent.mkdir()
            (self.project / asset).write_bytes(b"content")
        _, files = story.load(self.project)
        self.assertEqual(sorted(files), shared["files"])
        self.assertEqual(json.loads(files["ayrport-game.json"]), shared["manifest"])
        self.assertEqual(files["index.html"].decode(), "\n".join(shared["page"]))
        for case in shared["cases"]:
            with self.subTest(case["name"]):
                scenes = [{**scene, **case.get("scenes", {}).get(scene["id"], {})} for scene in data["scenes"]]
                changed = {**data, "scenes": [{k: v for k, v in scene.items() if v is not None} for scene in scenes],
                           "excerpts": [{**data["excerpts"][0], **case.get("excerpt", {})}]}
                if case["valid"]:
                    story.validate(changed)
                else:
                    self.assertRaises(ValueError, story.validate, changed)

    def test_html_escapes_authored_strings(self):
        self.data["title"] = "A < B & C"
        self.data["scenes"][0]["text"] = ["</script><p>Not live markup</p>"]
        self.source.write_text(json.dumps(self.data), "utf-8")
        data, files = story.load(self.project)
        for standalone in [False, True]:
            doc = story.page(data, files, standalone=standalone).decode()
            self.assertIn("<title>A &lt; B &amp; C</title>", doc)
            self.assertNotIn("<p>Not live markup</p>", doc)
            self.assertIn(r"\u003c/script>", doc)

    def test_preview_is_loopback_and_serves_only_inventory(self):
        (self.project / "unlisted.txt").write_text("unlisted", "utf-8")
        self.data["scenes"][0]["audio"] = "audio/voice.mp3"
        self.source.write_text(json.dumps(self.data), "utf-8")
        (self.project / "audio").mkdir()
        (self.project / "audio/voice.mp3").write_bytes(b"0123456789")
        cmd = [sys.executable, "-B", str(story.SDK / "story.py"), "preview", str(self.project)]
        with subprocess.Popen(cmd, stdout=subprocess.PIPE, text=True) as process:
            try:
                url = process.stdout.readline().strip()
                self.assertTrue(url.startswith("http://127.0.0.1:"))
                for path in ("", "story.json", "bridge/preview.html?excerpt=the-bench"):
                    with urllib.request.urlopen(url + path, timeout=3) as response:
                        self.assertEqual(response.status, 200)
                        self.assertIn("object-src 'none'", response.headers["Content-Security-Policy"])
                with self.assertRaises(urllib.error.HTTPError) as error:
                    urllib.request.urlopen(url + "unlisted.txt", timeout=3)
                self.assertEqual(error.exception.code, 404)
                for span in ("2-4", "2-", "-3"):
                    req = urllib.request.Request(url + "audio/voice.mp3", headers={"Range": "bytes=" + span})
                    with urllib.request.urlopen(req, timeout=3) as response:
                        self.assertEqual(response.status, 206)
                        self.assertEqual(response.headers["Accept-Ranges"], "bytes")
                        self.assertEqual(response.read(), {"2-4": b"234", "2-": b"23456789", "-3": b"789"}[span])
                req = urllib.request.Request(url + "audio/voice.mp3", headers={"Range": "bytes=12-"})
                with self.assertRaises(urllib.error.HTTPError) as error:
                    urllib.request.urlopen(req, timeout=3)
                self.assertEqual(error.exception.code, 416)
                self.assertEqual(error.exception.headers.get("Content-Range"), "bytes */10")
            finally:
                process.terminate()

    def test_six_templates_have_visible_scenes_and_reproducible_releases(self):
        self.assertEqual(len(story.FORMATS), 6)
        for name in story.FORMATS:
            with self.subTest(name=name):
                path = self.project.parent / name
                story.starter(path, name)
                data, files = story.load(path)
                self.assertEqual(data["format"], name)
                self.assertEqual(data["id"], name)
                self.assertEqual(len(data["excerpts"]), 1)
                self.assertEqual(story.package(files), story.package(story.load(path)[1]))
                self.assertTrue(all(s["image"] in files for s in data["scenes"]))
                self.assertIn(b"data:image/svg+xml;base64,", story.page(data, files, standalone=True))
                with self.assertRaises(FileExistsError):
                    story.starter(path, name)

    def test_graph_validates_branches_without_enumerating_paths(self):
        source, _ = story.load(story.SDK / "templates/interactive-fiction")
        for i, patch, error in [
                (0, {"next": "echo"}, "scenes"),
                (1, {"next": "ring"}, "cycle"),
                (1, {"next": "unknown"}, "unknown scene"),
                (1, {"variants": [{"whenChoiceId": "listen", "text": ["No path."]}]}, "unreachable choice"),
                (3, {"variants": [{"whenChoiceId": "speak", "text": ["Too", "many"]}]}, "text"),
                (0, {"choices": [dict(id="a", label="A", next="echo"),
                                 dict(id="b", label="B", next="echo")]}, "unreachable scene"),
                (0, {"choices": [dict(id="a", label="A", next="echo"),
                                 dict(id="a", label="B", next="music")]}, "duplicate choice ID")]:
            scenes = source["scenes"].copy()
            scenes[i] = {**scenes[i], **patch}
            with self.subTest(i=i, patch=patch), self.assertRaisesRegex(ValueError, error):
                story.validate({**source, "scenes": scenes})
        sample = {**source["excerpts"][0], "scenes": ["ring", "echo"]}
        with self.assertRaisesRegex(ValueError, "contiguous path without choices"):
            story.validate({**source, "excerpts": [sample]})

    def test_author_revisions_timing_and_inventory(self):
        scene = self.data["scenes"][0]
        point = dict(id="badge", label="Badge", text="A number.", x=10, y=30)
        for field, bad in [
                ("hotspots", [point, point]), ("hotspots", [{**point, "x": 200}]),
                ("hotspots", [dict(id="a", label="Badge", text="Text", x=1)]),
                ("image", "art/../key.svg"), ("paragraphIds", ["x", "y"]),
                ("paragraphCueSeconds", [1]), ("paragraphCueSeconds", [0, 9])]:
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, field):
                story.validate({**self.data, "scenes": [{**scene, field: bad}, self.data["scenes"][1]]})
        story.validate({**self.data, "migrations": {"station": "platform"}})
        for invalid in ({"letter": "platform"}, {"retired": "missing"}):
            with self.assertRaisesRegex(ValueError, "migrations"):
                story.validate({**self.data, "migrations": invalid})

    def test_advisories_are_verified_and_forwarded(self):
        base = self.data["excerpts"][0]
        for patch in ({"durationSeconds": 10}, {"suitability": "unsuitable"}, {"suitability": "mature"},
                      {"contentNotes": "  "}, {"contentNotes": "two\nlines"}):
            with self.subTest(patch=patch), self.assertRaisesRegex(ValueError, "excerpts"):
                story.validate({**self.data, "excerpts": [{**base, **patch}]})
        sample = {**base, "suitability": "mature", "contentNotes": "Discussion of grief."}
        data = {**self.data, "excerpts": [sample]}
        story.validate(data)
        item = json.loads(story.manifest(data))["story"]["excerpts"][0]
        self.assertEqual(item, {k: v for k, v in sample.items() if k != "scenes"})

    def test_pilot_single_file(self):
        data, files = story.load(story.SDK.parents[1] / "examples/web-story")
        self.assertEqual(data["excerpts"][0]["scenes"], ["signal", "window"])
        doc = story.page(data, files, standalone=True).decode()
        self.assertNotIn("<script src=", doc)
        self.assertNotIn('<link rel="stylesheet"', doc)
        self.assertIn("data:font/woff2;base64,", doc)
        self.assertIn("data:image/webp;base64,", doc)
        self.assertEqual(doc.count("data:audio/mpeg;base64,"), 4)
        self.assertIn("audio/CREDITS.txt", doc)
        self.assertIn("art/CREDITS.md", doc)


if __name__ == "__main__":
    unittest.main()
