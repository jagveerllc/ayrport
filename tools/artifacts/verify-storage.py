"""Check a frozen local restore against an independent PostgreSQL inventory."""
import argparse
import csv
import hashlib
from pathlib import Path
import re
import sys


def verified_size(root, record):
    if len(record) != 4:
        raise ValueError("expected storage key, path, size and SHA-256")
    key, name, length, expected = record
    if not re.fullmatch(r"releases/[0-9a-f]{32}", key) or not re.fullmatch(r"[0-9a-f]{64}", expected):
        raise ValueError("invalid key or digest")
    path = root
    for part in (key + "/" + name).split("/"):
        if not re.fullmatch(r"[a-zA-Z0-9._ -]+", part) or part in {".", ".."}:
            raise ValueError("non-portable path")
        path = path / part
        if path.is_symlink():
            raise ValueError("unexpected symbolic link")
    if not path.is_file() or path.stat().st_size != int(length):
        raise ValueError("missing file or wrong size")
    digest = hashlib.sha256()
    with path.open("rb") as source:
        for block in iter(lambda: source.read(1024 * 1024), b""):
            digest.update(block)
    if digest.hexdigest() != expected:
        raise ValueError("digest mismatch")
    return int(length)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path, help="Read-only restore of Storage:Root")
    parser.add_argument("--allow-empty", action="store_true", help="For a fresh installation only")
    args = parser.parse_args()
    if not args.root.is_dir():
        parser.error("a storage root is required")
    size = files = 0
    try:
        for record in csv.reader(sys.stdin, strict=True):
            size += verified_size(args.root, record)
            files += 1
    except (OSError, ValueError, csv.Error) as error:
        sys.exit(f"Inventory row {files + 1} failed ({type(error).__name__}). Keep the restore offline.")
    if not files and not args.allow_empty:
        sys.exit("No release rows. Check the database and the source of the inventory.")
    print(f"Verified {files} release files, {size} bytes.")


if __name__ == "__main__":
    main()
