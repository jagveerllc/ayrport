# SPDX-License-Identifier: Apache-2.0
import io
import json
import runpy
import subprocess
import sys
import tempfile
import unittest
import wave
import zipfile
from pathlib import Path
from unittest.mock import patch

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

    def test_empty_entry_points_refused(self):
        manifest = json.loads(artifact["DEFAULT_MANIFEST"])
        manifest["previews"] = [dict(slug="intro", title="Intro", durationSeconds=10, mode="clip")]
        (self.root / artifact["MANIFEST"]).write_text(json.dumps(manifest))
        preview = self.root / "previews" / "intro" / "index.html"
        preview.parent.mkdir(parents=True)
        main = self.root / "index.html"
        for empty in (main, preview):
            main.write_text("Main")
            preview.write_text("Preview")
            empty.write_bytes(b"")
            with self.subTest(empty=empty), self.assertRaisesRegex(Refused, "nonempty"):
                self.build(self.root)
        preview.write_text("Preview")
        (preview.parent / "optional.txt").touch()
        with self.build(self.root) as package:
            self.assertEqual(package.read("previews/intro/optional.txt"), b"")

    def test_caption_and_poster_inputs(self):
        for line in ["hello --> world", "00:03.000 --> 00:02.000", "00:61.000 --> 01:30.000"]:
            self.assertFalse(artifact["has_cue"]("WEBVTT\n\n" + line + "\nHello"))
        self.assertTrue(artifact["has_cue"]("WEBVTT Demo\n\n1\n00:03.125 --> 00:04.000\nA chime"))
        clip = self.root / "clip.webm"
        clip.write_bytes(b"video")
        file = self.root / "test.vtt"
        file.write_text("WEBVTT\n\nnot a cue")
        with self.assertRaises(Refused):
            artifact["build"](clip, io.BytesIO(), captions=file)
        with self.assertRaises(Refused):
            artifact["build"](clip, io.BytesIO(), poster=file)
        with self.assertRaises(Refused):
            artifact["build"](self.root / "clip.webm", io.BytesIO(), poster=clip)
        file.write_text("WEBVTT\n\n00:00.000 --> 00:03.000\nA chime")
        with self.assertRaises(Refused):
            artifact["build"](file, io.BytesIO(), captions=file)

    def test_commands_and_reproducibility(self):
        def cli(*args):
            return subprocess.run([sys.executable, "-I", CLI, *args], cwd=self.root,
                                  capture_output=True).returncode

        self.assertEqual(cli("init", "hello"), 0)
        declaration = self.root / "hello" / artifact["MANIFEST"]
        self.assertEqual(json.loads(declaration.read_bytes())["schemaVersion"], 3)
        self.assertEqual(cli("pack", "hello", "--out", "one.zip"), 0)
        self.assertEqual(cli("check", "one.zip"), 0)
        self.assertEqual(cli("pack", "hello", "--out", "two.zip"), 0)
        self.assertEqual((self.root / "one.zip").read_bytes(), (self.root / "two.zip").read_bytes())
        self.assertNotEqual(cli("pack", "hello", "--out", "two.zip"), 0)
        self.assertNotEqual(cli("pack", "hello", "--out", "hello/out.zip"), 0)

    def test_action_and_categories_describe_a_source_without_a_declaration(self):
        poem = self.root / "tide.txt"
        poem.write_text("The tide comes in.", encoding="utf-8")
        package = io.BytesIO()
        artifact["build"](poem, package, action="read", categories=["poem", "sea"])
        with zipfile.ZipFile(package) as archive:
            self.assertEqual(json.loads(archive.read(artifact["MANIFEST"])), {
                "schemaVersion": 3, "runtime": "web", "entrypoint": "index.html",
                "action": "read", "categories": ["poem", "sea"]})
        with self.assertRaises(Refused):
            artifact["build"](poem, io.BytesIO(), action="hum")
        # A project says it in its own declaration.
        site = self.root / "site"
        site.mkdir()
        (site / "index.html").write_text("Tide", encoding="utf-8")
        (site / artifact["MANIFEST"]).write_bytes(artifact["DEFAULT_MANIFEST"])
        with self.assertRaises(Refused):
            artifact["build"](site, io.BytesIO(), action="read")

    def test_media_preserves_original_and_escapes_label(self):
        source = self.root / "sound.wav"
        with wave.open(str(source), "wb") as wav:
            wav.setparams((1, 1, 8000, 0, "NONE", "NONE"))
            wav.writeframes(bytes([128]) * 800)
        with self.build(source, 'Sea "<air>"') as package:
            self.assertEqual(package.read(artifact["MANIFEST"]), artifact["DEFAULT_MANIFEST"])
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

    def test_shared_release_vectors(self):
        fixtures = artifact["ROOT"] / "spec/artifacts/vectors.json"
        for i, fixture in enumerate(json.loads(fixtures.read_bytes())):
            with self.subTest(fixture["name"]):
                root = self.root / str(i)
                root.mkdir()
                (root / "index.html").write_text("full")
                release = fixture["release"]
                manifest = json.dumps(release).encode()
                (root / artifact["MANIFEST"]).write_bytes(manifest)
                for sample in release.get("previews", []):
                    folder = root / "previews" / sample["slug"]
                    folder.mkdir(parents=True, exist_ok=True)
                    (folder / "index.html").write_text("preview")
                if fixture["valid"]:
                    for path in (path for sample in release.get("previews", []) for path in sample.get("shared", [])):
                        (root / path).parent.mkdir(exist_ok=True)
                        (root / path).write_text("shared")
                    with self.build(root) as package:
                        self.assertEqual(package.read(artifact["MANIFEST"]), manifest)
                else:
                    with self.assertRaises(Refused):
                        self.build(root)

    def test_undeclared_missing_and_ambiguous_files(self):
        (self.root / "index.html").write_text("full")
        for path in ["previews/extra/index.html", "PREVIEWS/cover/index.html", "a/ayrport-game.json",
                     "assets/ok.", "assets/#link", "previews/cover/api/request"]:
            with self.subTest(path=path):
                output = self.root / path
                output.parent.mkdir(parents=True, exist_ok=True)
                output.write_text("extra")
                with self.assertRaises(Refused):
                    self.build(self.root)
                output.unlink()
        for raw in [b'{"schemaVersion":2,"runtime":"web","entrypoint":"index.html"}',
                    artifact["DEFAULT_MANIFEST"].replace(b'{', b'{"schemaVersion":3,'),
                    artifact["DEFAULT_MANIFEST"].replace(b'}', b',"previews":[{"mode":"view",'
                                                         b'"slug":"cover","title":"Sun","durationSeconds":1}]}')]:
            with self.subTest(raw=raw):
                manifest = self.root / artifact["MANIFEST"]
                manifest.write_bytes(raw)
                with self.assertRaises(Refused):
                    self.build(self.root)
                self.assertEqual(manifest.read_bytes(), raw)

    def test_reserved_and_ambiguous_directories(self):
        uploader = artifact["upload"]
        self.assertTrue(uploader["reserved_path"]("release-inventory.json/file.js"))
        with self.assertRaises(Refused):
            uploader["check_artifact"]({"schemaVersion": 3, "runtime": "web", "entrypoint": "index.html"},
                                       {"index.html", "music", "music/score.wav"})

    def test_release_schema_header_on_v3_only(self):
        uploader = artifact["upload"]
        with patch("urllib.request.build_opener") as opener:
            response = opener.return_value.open.return_value.__enter__.return_value
            response.status = 200
            response.read.return_value = b"{}"
            for schema, expected in [(None, None), (3, "3")]:
                uploader["request"]("https://example.invalid", b"zip", size=3, schema=schema)
                request = opener.return_value.open.call_args.args[0]
                self.assertEqual(request.get_header("Ayrport-release-schema"), expected)

    def test_oversized_single_source(self):
        file = self.root / "long.webm"
        with file.open("wb") as fp:
            fp.truncate(artifact["MAX_SOURCE"] + 1)
        with self.assertRaises(Refused):
            self.build(file)


if __name__ == "__main__":
    unittest.main()
