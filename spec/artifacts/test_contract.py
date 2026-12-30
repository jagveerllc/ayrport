"""Schema conformance. Use the pinned dependencies from spec/artifacts/requirements.txt."""
import json
from pathlib import Path
import unittest
from pathlib import PurePosixPath

from jsonschema import Draft202012Validator

ROOT = Path(__file__).parent


def load(name):
    return json.loads((ROOT / name).read_text(encoding="utf-8"))


def distinct_paths(files):
    paths = {PurePosixPath(entry["path"].lower()) for entry in files}
    return len(paths) == len(files) and all(not paths.intersection(path.parents) for path in paths)


class Contracts(unittest.TestCase):
    def test_release_vectors(self):
        validator = Draft202012Validator(load("release.schema.json"))
        validator.check_schema(validator.schema)
        for case in load("vectors.json"):
            with self.subTest(name=case["name"]):
                document = case["release"]
                samples = document.get("previews", [])
                slots = {sample["slug"] for sample in samples}
                routed = all("routeId" not in p or p["routeId"] in document.get("routes", [])
                             for p in samples)
                self.assertEqual(case["valid"], validator.is_valid(document)
                                 and routed and len(slots) == len(samples))

    def test_source_tree(self):
        validator = Draft202012Validator(load("project.schema.json"))
        validator.check_schema(validator.schema)
        base = {"kit": "artifact-v1", "recipe": "static-v1"}
        file = {"path": "src/main.js", "text": "document.title='Dusk'"}
        self.assertTrue(validator.is_valid({**base, "files": [file]}))
        for path in ("SRC/Main.JS", "Src", "src/main.js/file"):
            self.assertFalse(distinct_paths([file, {"path": path, "text": ""}]))
        self.assertTrue(distinct_paths([file, {"path": "src/module.js", "text": ""}]))
        for edit in ({"path": "../other.js"}, {"sha256": "a"*64}, {"path": "/src/a"},
                     {"path": "src./main.js"}, {"path": "src /a"}, {"path": "src/a."}):
            self.assertFalse(validator.is_valid({**base, "files": [{**file, **edit}]}))


if __name__ == "__main__":
    unittest.main()
