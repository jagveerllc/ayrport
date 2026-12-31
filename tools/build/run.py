#!/usr/bin/env python3
# SPDX-License-Identifier: Apache-2.0
"""One offline job. Run only inside the isolated worker (see README.md)."""

import argparse
import configparser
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

TOOLS = Path(__file__).resolve().parent
ROOT = TOOLS.parents[1]
paths = runpy.run_path(str(TOOLS / "paths.py"))
Refused = paths["Refused"]
TEMPLATE = "4.7.2.stable/web_nothreads_release.zip"
TEMPLATE_SHA256 = "d3ee2f08cef0cf3cf6678a6355a92a8db48ccdd35cbd2e8bfd5f0e8a0b4032a0"
# The format's add-on for Godot, for a project without one: the image has it here, and a checkout among the web app's packages.
ADDONS = [ROOT / "addons/ayrport", ROOT / "spa/ayrport/node_modules/ayrport-command/dist/addons/ayrport"]
PLATFORM = "Ayrport (.ayr)"
MIB = 1024**2
# What would change how the tools run, or runs by itself.
CONFIG = re.compile(r"(?:.*\.config\..*|package\.json|(?:js|ts)config.*\.json|"
                    r".*\.(?:gdextension|gdnlib|so|dll|dylib|node|py|cmd|sh))", re.I)


def files_of(folder, limit):
    """The path, the place and the stat of every file. Refuses links, unsafe names and more than a job may have."""
    folders, names = [folder], set()
    count = total = 0
    while folders:
        for file in sorted(folders.pop().iterdir()):
            path = file.relative_to(folder).as_posix()
            paths["check_name"](path)
            if path.lower() in names or len(names) >= 2000:
                raise Refused("Two names differ only by their case, or there are too many files.")
            names.add(path.lower())
            meta = file.lstat()
            if stat.S_ISDIR(meta.st_mode):
                folders.append(file)
                continue
            if not stat.S_ISREG(meta.st_mode) or meta.st_nlink != 1:
                raise Refused("Linked or special files are not supported.")
            count += 1
            # Each file goes to the gateway in a ZIP without compression, whose headers count too.
            total += meta.st_size + 76 + 2 * len(path.encode())
            if count > 1000 or meta.st_size > 64 * MIB or total > limit:
                raise Refused("There are more than 1,000 files, one has more than 64 MiB, or all together are too large.")
            yield path, file, meta


def copy(file, meta, target):
    target.parent.mkdir(parents=True, exist_ok=True)
    with file.open("rb") as source, target.open("xb") as output:
        if not os.path.samestat(meta, os.fstat(source.fileno())):
            raise Refused("A file changed during the build.")
        shutil.copyfileobj(source, output, MIB)
        if output.tell() != meta.st_size:
            raise Refused("A file changed during the build.")


def stage(source, project):
    """Copies the project from its read-only mount, without anything that sets up the tools."""
    for path, file, meta in files_of(source, 256 * MIB):
        if any(CONFIG.fullmatch(name) for name in path.split("/")):
            raise Refused("Remove build scripts, their settings and native code.")
        copy(file, meta, project / path)


def run(args, env, scratch, timeout=90, says=None):
    """Runs a tool. When it fails, the person gets what `says` finds in its errors: it is about their own project, and a job
    has nothing else to tell."""
    with tempfile.TemporaryFile(dir=scratch) as errors:
        try:
            result = subprocess.run(args, cwd=scratch, env=env, timeout=timeout, stdin=subprocess.DEVNULL,
                                    stdout=subprocess.DEVNULL, stderr=errors, check=False)
        except subprocess.TimeoutExpired:
            raise Refused(f"The build was stopped after {timeout} seconds. Look for something in the project that never ends.") from None
        errors.seek(0)
        lines = errors.read(MIB).decode(errors="replace").splitlines()
    if result.returncode:
        found = (says or (lambda _: []))(lines)
        raise Refused("\n".join(found[:8])[:1500] or "The build failed. Look at the entry point and at the files that it needs.")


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
    # The cover and the like are no part of the game's own pack.
    if (project / "about").is_dir():
        (project / "about/.gdignore").touch()
    args = ["godot", "--headless", "--path", str(project)]
    if not (project / "addons/ayrport/plugin.cfg").is_file():
        shutil.rmtree(project / "addons/ayrport", ignore_errors=True)
        shutil.copytree(next(addon for addon in ADDONS if addon.is_dir()), project / "addons/ayrport")
    # Turns the add-on on and adds its preset, unless the project has both.
    run([*args, "--script", "res://addons/ayrport/setup.gd"], env, scratch, 30)
    presets = configparser.RawConfigParser(strict=False, delimiters="=", allow_no_value=True)
    presets.read_string((project / "export_presets.cfg").read_text(encoding="utf-8"))
    names = [presets.get(section, "name") for section in presets.sections() if presets.get(section, "platform", fallback="") == f'"{PLATFORM}"']
    if not names:
        raise Refused("The project has no export preset for .ayr files.")
    file = scratch / "game.ayr"
    prefix = f"ERROR: {PLATFORM}: "
    run([*args, "--export-release", json.loads(names[0]), str(file)], env, scratch, 150,
        lambda lines: [line.removeprefix(prefix) for line in lines if line.startswith(prefix)])
    unpack(file, release)


def unpack(file, release):
    """What the add-on exported. The code of the project ran beside it, so this trusts nothing about the file."""
    if file.is_symlink() or not file.is_file():
        raise Refused("Godot made no file.")
    with zipfile.ZipFile(file) as archive:
        entries = [entry for entry in archive.infolist() if entry.filename != "mimetype"]
        if len(entries) > 1000 or sum(entry.file_size for entry in entries) > 128 * MIB:
            raise Refused("The game has more than 1,000 files, or more than 128 MiB.")
        for entry in entries:
            paths["check_name"](entry.filename)
            target = release / entry.filename
            target.parent.mkdir(parents=True, exist_ok=True)
            with archive.open(entry) as source, target.open("xb") as output:
                shutil.copyfileobj(source, output, MIB)


def play(source, output, scratch, env):
    """Plays a work that is ready, in a browser with a sandbox of its own. Only the report comes out."""
    for name in ("test.json", "work/ayr.json"):
        if not (source / name).is_file():
            raise Refused("Supply a work and what to test.")
    for _ in files_of(source, 128 * MIB):
        pass
    env["BROWSER_EXECUTABLE"] = os.environ["BROWSER_EXECUTABLE"]
    run(["node", str(TOOLS / "play.mjs"), str(source), str(output)], env, scratch, 170, lambda _: ["The work couldn't be played."])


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
        if recipe == "play-v1":
            return play(source, output, scratch, env)
        project = scratch / "project"
        release = scratch / "site"
        project.mkdir()
        release.mkdir()
        stage(source, project)
        if recipe == "web-v1":
            # Node keeps the compiler inside the project, however the project names a file.
            kept = ["--permission", f"--allow-fs-read={ROOT}", f"--allow-fs-read={project}", f"--allow-fs-write={release}",
                    "--allow-addons", "--allow-child-process", "--disable-warning=SecurityWarning"]
            run(["node", *kept, str(TOOLS / "web.mjs"), str(project), str(release)], env, scratch, says=lambda lines: lines)
        elif recipe == "godot-v1":
            godot(project, release, scratch, env)
        else:
            raise Refused("Unknown build recipe.")
        # The project's code may have run by now, so what it left is checked like everything from outside.
        page = release / "index.html"
        if release.is_symlink() or page.is_symlink() or not page.is_file() or not page.stat().st_size:
            raise Refused("The build made no index.html.")
        for path, file, meta in list(files_of(release, 128 * MIB)):
            # The add-on completes the project's contents list. The other compiler knows nothing about it.
            if path != "ayr.json" or recipe == "godot-v1":
                copy(file, meta, output / path)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("recipe", choices=["web-v1", "godot-v1", "play-v1"])
    parser.add_argument("source", type=Path)
    parser.add_argument("output", type=Path)
    try:
        build(**vars(parser.parse_args()))
    except Refused as error:
        sys.exit(str(error))
    except (OSError, ValueError, zipfile.BadZipFile, configparser.Error, subprocess.SubprocessError, KeyError):
        sys.exit("Build failed. Check runner resources and source files.")
