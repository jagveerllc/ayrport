import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from PIL import Image
from PIL.PngImagePlugin import PngInfo


class Render(unittest.TestCase):
    def setUp(self):
        workspace = tempfile.TemporaryDirectory()
        self.addCleanup(workspace.cleanup)
        root = Path(workspace.name)
        source = root / "private"
        source.mkdir()
        self.scene = source / "scene.json"
        self.output = root / "public"
        self.layer = source / "rose.png"
        info = PngInfo()
        info.add_text("label", "private draft")
        Image.new("RGBA", (10, 10), "red").save(self.layer, pnginfo=info)
        self.record = dict(file="rose.png", sha256=hashlib.sha256(self.layer.read_bytes()).hexdigest(),
                           **{"from": [0, 0], "to": [30, 10]})
        self.spec = dict(size=[400, 200], frames=3, ms=200, layers=[self.record])

    def render(self, ok=False, digest=None):
        data = json.dumps(self.spec).encode()
        self.scene.write_bytes(data)
        result = subprocess.run([sys.executable, "-I", Path(__file__).with_name("render.py"),
                                 self.scene, "--approve", digest or hashlib.sha256(data).hexdigest(),
                                 "--out", self.output], capture_output=True)
        self.assertEqual(result.returncode == 0, ok, result.stderr)
        if not ok:
            self.assertFalse(self.output.exists())

    def test_render(self):
        self.render(True)
        self.assertEqual({p.name for p in self.output.iterdir()}, {"poster.png", "motion.png", "thumbnail.png"})
        with Image.open(self.output / "motion.png") as image:
            self.assertNotIn("label", image.info)
            self.assertEqual(image.n_frames, 3)
            for index, xy in enumerate([(0, 0), (15, 5), (30, 10)]):
                image.seek(index)
                self.assertEqual(image.getpixel(xy), (255, 0, 0, 255))
                self.assertEqual(image.info["duration"], 200)
        with Image.open(self.output / "thumbnail.png") as image:
            self.assertEqual(image.size, (320, 160))

    def test_rejects_changes(self):
        self.render(digest="0" * 64)
        self.layer.write_bytes(b"changed")
        self.render()

    def test_limits_and_paths(self):
        self.spec["frames"] = 31
        self.render()
        self.spec["frames"] = 1
        self.record["file"] = "../private/rose.png"
        self.render()
        self.record["file"] = "alias.png"
        self.layer.with_name("alias.png").symlink_to(self.layer)
        self.render()
        self.record["file"] = "rose.png"
        self.output = self.scene.parent / "public"
        self.render()


if __name__ == "__main__":
    unittest.main()
