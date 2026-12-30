"""Validate the game kits with the Draft 2020-12 validator pinned in sdk/stories."""

import json
from pathlib import Path
from unittest import TestCase, main

from jsonschema import Draft202012Validator

SDK = Path(__file__).resolve().parents[3] / "sdk"


def load(kit, file):
    return json.loads((SDK / kit / file).read_text(encoding="utf-8"))


class KitSchemas(TestCase):
    def test_complete_projects_and_independent_challenges(self):
        for kit in ("lantern", "ember"):
            with self.subTest(kit=kit):
                schema = load(kit, "project.schema.json")
                Draft202012Validator.check_schema(schema)
                validator = Draft202012Validator(schema)
                project = load(kit, "starter.json")
                validator.validate(project)
                for level in project["levels"]:
                    demo = {**project, "levels": [level]}
                    demo["challenge"] = {**project["challenge"], "level": level["id"]}
                    validator.validate(demo)

                project["assets"]["url"] = "external"
                self.assertFalse(validator.is_valid(project))

    def test_only_ember_hazards_can_move(self):
        project = load("ember", "starter.json")
        project["levels"][0]["markers"][0]["swing"] = 1
        validator = Draft202012Validator(load("ember", "project.schema.json"))
        self.assertFalse(validator.is_valid(project))


if __name__ == "__main__":
    main()
