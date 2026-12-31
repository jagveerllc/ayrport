#!/usr/bin/env python3
# SPDX-License-Identifier: Apache-2.0
"""One offline job. Run only inside the isolated worker (see README.md)."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import runpy
import shutil
import stat
import subprocess
import sys
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parents[2]
TOOLS = ROOT / "tools/build"
packer = runpy.run_path(str(ROOT / "tools/artifacts/artifact.py"))
upload = packer["upload"]
Refused = packer["Refused"]
MANIFEST = packer["MANIFEST"]
TEMPLATE = "4.7.2.stable/web_nothreads_release.zip"
TEMPLATE_SHA256 = "d3ee2f08cef0cf3cf6678a6355a92a8db48ccdd35cbd2e8bfd5f0e8a0b4032a0"
PORTABLE = re.compile(r"[A-Za-z0-9_-][A-Za-z0-9_. -]*")
BLOCK = re.compile(r"(?:.*\.config\..*|package\.json|(?:js|ts)config.*\.json|export_credentials\.cfg|"
                   r".*\.(?:gdextension|gdnlib|so|dll|dylib|node|py|cmd|sh)|__pycache__)", re.I)


def stage(source, dest, recipe, static):
    """Walk a bounded, read-only, single-project mount, and say whether it has a declaration of its own.

    Never import project configuration.
    """
    folders = [source]
    names = set()
    count = total = 0
    while folders:
        for file in sorted(folders.pop().iterdir()):
            path = file.relative_to(source)
            key = path.as_posix()
            upload["check_name"](key)
            if (len(names) >= 2000 or len(key) > 240 or key.lower() in names
                    or not PORTABLE.fullmatch(file.name) or file.name.endswith((" ", "."))
                    or BLOCK.fullmatch(file.name)):
                raise Refused("Only portable project files are supported. Remove configs and build scripts.")
            names.add(key.lower())
            meta = file.lstat()
            if key.lower() == MANIFEST and (key != MANIFEST or not stat.S_ISREG(meta.st_mode)):
                raise Refused("Use the exact filename ayrport-game.json at the project root.")
            preview = path.parts[0].lower() == "previews"
            target = dest / path
            if stat.S_ISDIR(meta.st_mode):
                folders.append(file)
                if not preview:
                    target.mkdir()
                continue
            if not stat.S_ISREG(meta.st_mode) or meta.st_nlink != 1:
                raise Refused("Linked or special files are not supported.")
            total += meta.st_size
            count += 1
            if count > 1000 or meta.st_size > 64 * 1024**2 or total > 256 * 1024**2:
                raise Refused("Project exceeds managed source limits.")
            if key == "export_presets.cfg" and recipe == "godot-v1":
                continue  # Always use the recipe's trusted preset.
            # Keep static sites out of Vite's module graph and Godot's resource pack.
            with (static.open(key, "w") if preview or key == MANIFEST else target.open("xb")) as output:
                upload["copy_exact"](file, meta, output)
    if MANIFEST not in names:
        static.writestr(MANIFEST, packer["DEFAULT_MANIFEST"])
    upload["check_manifest"](static, "", set(static.namelist()), compiled=False)
    return MANIFEST in names


def run(args, env, scratch, timeout=90):
    # Never surface arbitrary project content or credentials from subprocess logs.
    result = subprocess.run(args, cwd=scratch, env=env, timeout=timeout, stdin=subprocess.DEVNULL,
                            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, check=False)
    if result.returncode:
        raise Refused("Build failed. Check the recipe version, entry point and local dependencies.")


def godot(project, release, scratch, env):
    if not (project / "project.godot").is_file():
        raise Refused("Include project.godot at the root.")
    version = subprocess.check_output(["godot", "--version"], cwd=scratch, env=env, timeout=10)
    if version.strip() != b"4.7.2.stable.official.ed1daf0bf":
        raise Refused("Install the pinned Godot version.")
    templates = ROOT / "export_templates"
    if not templates.is_dir():
        templates = Path(os.environ.get("XDG_DATA_HOME", Path.home() / ".local/share")) / "godot/export_templates"
    template = templates / TEMPLATE
    if hashlib.sha256(template.read_bytes()).hexdigest() != TEMPLATE_SHA256:
        raise Refused("The Web template does not match the recipe.")
    data = scratch / "data"
    dest = data / "godot/export_templates" / TEMPLATE
    dest.parent.mkdir(parents=True)
    shutil.copyfile(template, dest)
    env.update(XDG_DATA_HOME=str(data), XDG_CONFIG_HOME=str(scratch / "config"),
               XDG_CACHE_HOME=str(scratch / "cache"))
    args = ["godot", "--headless", "--path", str(project)]
    run([*args, "--editor", "--quit"], env, scratch)
    shutil.copyfile(TOOLS / "web-export.cfg", project / "export_presets.cfg")
    run([*args, "--export-release", "Web", str(release / "index.html")], env, scratch, 150)
    if not all((release / name).is_file() for name in ("index.js", "index.pck", "index.wasm")):
        raise Refused("Godot did not produce a complete web build.")


def build(recipe, source, output):
    if source.is_symlink() or output.is_symlink() or not source.is_dir() or not output.is_dir():
        raise Refused("Supply source and output directories.")
    source, output = source.resolve(), output.resolve()
    if output.is_relative_to(source) or any(output.iterdir()):
        raise Refused("Use an empty output directory outside the project.")
    with tempfile.TemporaryDirectory() as folder:
        scratch = Path(folder)
        if scratch.is_relative_to(source):
            raise Refused("Scratch must be outside the input mount.")
        env = dict(PATH=os.environ["PATH"], HOME=folder, TMPDIR=folder, LANG="C.UTF-8", TZ="UTC")
        project = scratch / "project"
        release = scratch / "site"
        project.mkdir()
        release.mkdir()
        # Snapshot the checked public files before running any project code. Never
        # merge previews with a directory (or link) supplied by the compiler.
        with tempfile.TemporaryFile() as snapshot, zipfile.ZipFile(snapshot, "w") as static:
            declared = stage(source, project, recipe, static)
            if recipe == "web-v1":
                run(["node", str(TOOLS / "web.mjs"), str(project), str(release)], env, scratch)
            elif recipe == "godot-v1":
                godot(project, release, scratch, env)
            else:
                raise Refused("Unknown build recipe.")
            made = [] if release.is_symlink() or not release.is_dir() else list(release.iterdir())
            reserved = [item for item in made if item.name.lower() in (MANIFEST, "previews")]
            if not made or any(item.name != MANIFEST or item.is_symlink() or not item.is_file() for item in reserved):
                raise Refused("Compiler output conflicts with the release declaration or previews.")
            # Ayrport's Godot add-on writes a declaration. It counts when the project has none of its own.
            if declared:
                for item in reserved:
                    item.unlink()
            if declared or not reserved:
                static.extractall(release)
        # Publish only the checked archive bytes. Do not recursively copy arbitrary runner output.
        with tempfile.TemporaryFile() as archive:
            result = packer["build"](release, archive)
            with zipfile.ZipFile(archive) as package:
                members = package.infolist()
                # Gateway transport stores each member verbatim. Count local + central headers too.
                stored = 22 + sum(76 + 2 * len(m.filename.encode()) + m.file_size for m in members)
                if len(members) > 1000 or stored > 128 * 1024**2 or any(
                        m.file_size > 64 * 1024**2 for m in members):
                    raise Refused("The release exceeds the managed job size limit.")
                package.extractall(output)
        return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("recipe", choices=["web-v1", "godot-v1"])
    parser.add_argument("source", type=Path)
    parser.add_argument("output", type=Path)
    try:
        print(json.dumps(build(**vars(parser.parse_args()))))
    except Refused as error:
        sys.exit(str(error))
    except (OSError, ValueError, subprocess.SubprocessError):
        sys.exit("Build failed. Check runner resources and source files.")
