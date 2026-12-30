"""Regression checks for the offline cutover report."""
import hashlib
from pathlib import Path
import runpy
import tempfile
import unittest


check = runpy.run_path(str(Path(__file__).with_name("verify-storage.py")))["verified_size"]


class InventoryTests(unittest.TestCase):
    def test_check_rejects_replacement_escape_and_truncation(self):
        with tempfile.TemporaryDirectory() as tmp:
            key = "releases/" + "0" * 32
            root = Path(tmp)
            release = root / key
            release.mkdir(parents=True)
            index = release / "index.html"
            index.write_bytes(b"some bytes")
            record = [key, "index.html", "10", hashlib.sha256(b"some bytes").hexdigest()]
            self.assertEqual(check(root, record), 10)
            for altered in [
                ["../release", *record[1:]],
                [key, "../index.html", *record[2:]],
                [key, "/index.html", *record[2:]],
                [key, "index.html", "9", record[-1]],
                record[:-1],
            ]:
                with self.assertRaises(ValueError):
                    check(root, altered)
            index.write_bytes(b"more bytes")
            with self.assertRaises(ValueError):
                check(root, record)
            index.unlink()
            (root / "source").write_bytes(b"some bytes")
            index.symlink_to(root / "source")
            with self.assertRaises(ValueError):
                check(root, record)


if __name__ == "__main__":
    unittest.main()
