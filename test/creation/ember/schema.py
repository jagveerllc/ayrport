"""Validate SDK examples with the Draft 2020-12 validator pinned in sdk/stories."""

import json
from pathlib import Path
from unittest import TestCase, main

from jsonschema import Draft202012Validator

SDK = Path(__file__).resolve().parents[3] / "sdk" / "ember"


class EmberSchema(TestCase):
    @classmethod
    def setUpClass(cls):
        schema = json.loads((SDK / "project.schema.json").read_text(encoding="utf-8"))
        Draft202012Validator.check_schema(schema)
        cls.validator = Draft202012Validator(schema)

    def setUp(self):
        self.project = json.loads((SDK / "starter.json").read_text(encoding="utf-8"))

    def test_complete_project_and_each_independent_challenge(self):
        self.validator.validate(self.project)
        for level in self.project["levels"]:
            demo = {**self.project, "levels": [level]}
            demo["challenge"] = {**self.project["challenge"], "level": level["id"]}
            self.validator.validate(demo)

    def test_only_hazards_can_move(self):
        marker = self.project["levels"][0]["markers"][0]
        marker["swing"] = 1
        self.assertFalse(self.validator.is_valid(self.project))

    def test_unapproved_assets(self):
        self.project["assets"]["url"] = "external"
        self.assertFalse(self.validator.is_valid(self.project))


if __name__ == "__main__":
    main()
