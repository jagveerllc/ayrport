#!/usr/bin/env python3
# SPDX-License-Identifier: Apache-2.0
"""Loads a finished build with nothing around it. Requires a separate sandboxed browser job."""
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
tools = Path(__file__).resolve().parent
runner = runpy.run_path(str(tools / "run.py"))
if args.output.is_symlink() or any(args.output.iterdir()) or not (args.source / "index.html").is_file():
    parser.error("Expected a finished build and an empty output directory.")
try:
    for _ in runner["files_of"](args.source.resolve(), 128 * runner["MIB"]):
        pass
except runner["Refused"] as error:
    parser.error(str(error))
with tempfile.TemporaryDirectory() as temp:
    result = subprocess.run(["node", str(tools / "smoke.mjs"), str(args.source.resolve()),
                             str(args.output.resolve())], cwd=temp, timeout=75,
                            stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                            env=dict(PATH=os.environ["PATH"], HOME=temp, TMPDIR=temp, LANG="C.UTF-8",
                                     BROWSER_EXECUTABLE=os.environ["BROWSER_EXECUTABLE"]))
    if result.returncode:
        parser.error("Browser check failed. Check browser sandbox support and the build.")
