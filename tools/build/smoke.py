#!/usr/bin/env python3
# SPDX-License-Identifier: Apache-2.0
"""Load verified files with no live capabilities. Requires a separate sandboxed browser job."""
import argparse
import os
from pathlib import Path
import runpy
import subprocess
import tempfile

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("source", type=Path)
parser.add_argument("output", type=Path)
args = parser.parse_args()
root = Path(__file__).resolve().parents[2]
packer = runpy.run_path(str(root / "tools/artifacts/artifact.py"))
if (args.output.is_symlink() or any(args.output.iterdir())
        or not (args.source / packer["MANIFEST"]).is_file()):
    parser.error("Expected a release and empty output directory.")
with tempfile.TemporaryFile() as archive:
    packer["build"](args.source, archive)
with tempfile.TemporaryDirectory() as temp:
    result = subprocess.run(["node", str(root / "tools/build/smoke.mjs"), str(args.source.resolve()),
                             str(args.output.resolve())], cwd=temp, timeout=75,
                            stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                            env=dict(PATH=os.environ["PATH"], HOME=temp, TMPDIR=temp, LANG="C.UTF-8",
                                     BROWSER_EXECUTABLE=os.environ["BROWSER_EXECUTABLE"]))
    if result.returncode:
        parser.error("Browser check failed. Check browser sandbox support and the release.")
