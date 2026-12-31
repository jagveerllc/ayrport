#!/usr/bin/env python3
# SPDX-License-Identifier: Apache-2.0
"""Build self-contained, static Ayrport artifacts with Python 3.10+."""
import argparse
import html
import io
import json
import re
import runpy
import shutil
import stat
import sys
import tempfile
import zipfile
from functools import partial
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

# Share the desktop uploader's file, path and package rules. Loading this module
# does not start sign-in or send anything to the network.
ROOT = Path(__file__).resolve().parents[2]
upload = runpy.run_path(str(ROOT / "spa/ayrport/public/ayrport-desktop-upload.py"))
Refused = upload["Refused"]
MAX_SOURCE = 32 * 1024 * 1024
MAX_TEXT = 2 * 1024 * 1024
MANIFEST = "ayrport-game.json"
DEFAULT_MANIFEST = b'{"schemaVersion":3,"runtime":"web","entrypoint":"index.html"}\n'


def page(label, body):
    return f"""<!doctype html>
<html lang="en"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>{label}</title></head><body>{body}</body></html>
""".encode()


def wrap(source, meta, label):
    """Only read a single input file. Never grab the rest of its directory."""
    if meta.st_size > MAX_SOURCE:
        raise Refused("A single source file must fit in 32 MiB.")
    ext = source.suffix.lower()
    title = html.escape(label or source.stem)
    if ext in (".html", ".htm"):
        return {"index.html": (source, meta)}
    if ext in (".js", ".mjs"):
        module = ' type="module"' if ext == ".mjs" else ""
        name = "main" + ext
        return {"index.html": page(title, f'<script{module} src="{name}"></script>'),
                name: (source, meta)}

    style = """<style>
body{margin:0;background:#141820;color:#fafafa;font:1.2rem/1.6 system-ui}
main{display:grid;min-height:100vh;place-items:center}
img,video{display:block;max-width:100%;max-height:100vh}
audio{width:min(90vw,38rem)}article{padding:1em;max-width:60ch;white-space:pre-wrap;overflow-wrap:anywhere}
</style>"""
    if ext == ".txt":
        if meta.st_size > MAX_TEXT:
            raise Refused("Plain text must fit in 2 MiB.")
        with io.BytesIO() as buffer:
            upload["copy_exact"](source, meta, buffer)
            buffer.seek(0)
            text = html.escape(buffer.read().decode("utf-8-sig"))
        return {"index.html": page(title, f"{style}<main><article>{text}</article></main>")}

    name = "media" + ext
    if ext in (".jpg", ".jpeg", ".webp", ".png", ".gif", ".avif"):
        media = f'<img src="{name}" alt="{title}">'
    elif ext in (".mp3", ".wav", ".ogg", ".m4a", ".mp4", ".webm"):
        tag = "video" if ext in (".mp4", ".webm") else "audio"
        media = f'<{tag} controls playsinline preload="metadata" src="{name}" aria-label="{title}"></{tag}>'
    else:
        raise Refused("Use HTML, JS, plain text, an image, audio, video or a built web directory.")
    return {"index.html": page(title, f"{style}<main>{media}</main>"), name: (source, meta)}


def collect(source, label):
    meta = upload["checked_stat"](source)
    if not stat.S_ISDIR(meta.st_mode):
        upload["check_name"](source.name)
        return wrap(source, meta, label)

    root = source.resolve(strict=True)
    directories, files = [root], {}
    total = 0
    while directories:
        for path in directories.pop().iterdir():
            name = path.relative_to(root).as_posix()
            meta = upload["checked_stat"](path)
            if path.resolve(strict=True) != path:
                raise Refused("Links are not allowed.")
            upload["check_name"](name)
            if stat.S_ISDIR(meta.st_mode):
                directories.append(path)
                continue
            total += meta.st_size
            if len(files) >= upload["MAX_FILES"] or total > upload["MAX_BYTES"]:
                raise Refused("The web export exceeds 2,000 files or 512 MiB.")
            files[name] = (path, meta)
    if "index.html" not in files:
        raise Refused("Choose a built directory with index.html at its root.")
    return files


def has_cue(text):
    def milliseconds(value):
        match = re.fullmatch(r"(?:([0-9]{2,6}):)?([0-5][0-9]):([0-5][0-9])\.([0-9]{3})", value)
        if not match:
            return float("nan")
        hours, minutes, seconds, ms = map(int, match.groups("0"))
        return ((hours * 60 + minutes) * 60 + seconds) * 1000 + ms

    header, *blocks = re.split(r"\n{2,}", text.replace("\r\n", "\n").replace("\r", "\n"))
    if not re.match(r"^WEBVTT(?:[ \t]|$)", header.split("\n")[0]):
        return False
    for block in blocks:
        if re.match(r"^(NOTE|STYLE|REGION)(\s|$)", block):
            continue
        lines = block.split("\n")
        index = 0 if "-->" in lines[0] else 1
        if len(lines) <= index + 1 or not lines[index + 1].strip():
            continue
        parts = re.split(r"[ \t]+", lines[index])
        if len(parts) >= 3 and parts[1] == "-->" and milliseconds(parts[0]) < milliseconds(parts[2]):
            return True
    return False


def film(files, source, captions, poster):
    if source.suffix.lower() not in (".webm", ".mp4") or not source.is_file():
        raise Refused("Captions and a poster require a single WebM or MP4 input.")
    if poster:
        meta = upload["checked_stat"](poster)
        suffix = poster.suffix.lower()
        if suffix not in (".jpg", ".jpeg", ".png", ".webp") or meta.st_size > MAX_SOURCE:
            raise Refused("Choose a PNG, JPEG or WebP poster up to 32 MiB.")
        name = "poster" + suffix
        files[name] = (poster, meta)
        files["index.html"] = files["index.html"].replace(b"<video ", f'<video poster="{name}" '.encode(), 1)
    if captions:
        meta = upload["checked_stat"](captions)
        if captions.suffix.lower() != ".vtt" or meta.st_size > MAX_TEXT:
            raise Refused("Choose a WebVTT file up to 2 MiB.")
        with io.BytesIO() as buffer:
            upload["copy_exact"](captions, meta, buffer)
            text = buffer.getvalue().decode("utf-8-sig")
        if not has_cue(text):
            raise Refused("Start the file with WEBVTT and include at least one timed cue.")
        files["captions.vtt"] = text.encode()
        track = b'<track default kind="captions" label="Captions" src="captions.vtt">'
        files["index.html"] = files["index.html"].replace(b"</video>", track + b"</video>")


def build(source, output, label=None, *, captions=None, poster=None, action=None, categories=()):
    files = collect(source, label)
    if captions or poster:
        film(files, source, captions, poster)
        action, categories = action or "watch", categories or ["film"]
    if action or categories:
        if MANIFEST in files:
            raise Refused("Set the action and categories in the project's own ayrport-game.json.")
        files[MANIFEST] = json.dumps({**json.loads(DEFAULT_MANIFEST), **({"action": action} if action else {}),
                                      **({"categories": list(categories)} if categories else {})}).encode()
    files.setdefault(MANIFEST, DEFAULT_MANIFEST)
    with zipfile.ZipFile(output, "w") as archive:
        for name, item in sorted(files.items()):
            # Fixed timestamps, OS and permissions. No local paths or metadata.
            member = zipfile.ZipInfo(name)
            member.create_system = 3
            member.external_attr = 0o100644 << 16
            member.compress_type = zipfile.ZIP_DEFLATED
            with archive.open(member, "w") as dest:
                if isinstance(item, bytes):
                    dest.write(item)
                else:
                    upload["copy_exact"](*item, dest)
            if output.tell() > upload["MAX_ZIP"]:
                raise Refused("The archive exceeds 256 MiB.")
    return require_artifact(upload["inspect"](output))


def require_artifact(report):
    if report.get("schemaVersion") != 3:
        raise Refused("Provide a version 3 declaration in ayrport-game.json.")
    return report


def preview(package, port):
    # Only unpack the archive we just created from a checked local input.
    with tempfile.TemporaryDirectory() as folder:
        with zipfile.ZipFile(package) as archive:
            archive.extractall(folder)
        handler = partial(SimpleHTTPRequestHandler, directory=folder)
        with ThreadingHTTPServer(("127.0.0.1", port), handler) as server:
            print(f"Trusted local content only. Open http://127.0.0.1:{server.server_port}/", flush=True)
            server.serve_forever()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("init").add_argument("folder", type=Path)
    for command in ("check", "pack", "preview"):
        cmd = commands.add_parser(command)
        cmd.add_argument("source", type=Path)
        cmd.add_argument("--label", help="Page title and media description")
        cmd.add_argument("--captions", type=Path, help="WebVTT cues for a single video")
        cmd.add_argument("--poster", type=Path, help="Poster image for a single video")
        cmd.add_argument("--action", help="Launch verb, for a source without a declaration: play, read, view, listen, watch or explore")
        cmd.add_argument("--category", action="append", default=[], help="Category, such as poem (repeatable, up to 12)")
        if command == "pack":
            cmd.add_argument("--out", type=Path, required=True)
        if command == "preview":
            cmd.add_argument("--port", type=int, default=0)
    args = parser.parse_args()
    if args.command == "init":
        args.folder.mkdir()
        (args.folder / MANIFEST).write_bytes(DEFAULT_MANIFEST)
        (args.folder / "main.js").write_text('document.body.textContent = "Hello, Ayrport!";\n', encoding="utf-8")
        (args.folder / "index.html").write_bytes(page("Untitled", '<script src="main.js"></script>'))
        return

    with tempfile.TemporaryFile() as package:
        if args.command == "check" and args.source.suffix.lower() == ".zip" and args.source.is_file():
            if args.captions or args.poster or args.action or args.category:
                raise Refused("These options are for a source, not for a finished ZIP.")
            report = require_artifact(upload["prepare"](args.source, package))
        else:
            report = build(args.source, package, args.label, captions=args.captions, poster=args.poster,
                           action=args.action, categories=args.category)
        if args.command == "pack":
            if args.source.is_dir() and args.out.resolve().is_relative_to(args.source.resolve()):
                raise Refused("Save the ZIP outside the input directory.")
            with args.out.open("xb") as dest:
                shutil.copyfileobj(package, dest)
        if args.command == "preview":
            if not 0 <= args.port <= 65535:
                raise Refused("Invalid port.")
            preview(package, args.port)
        else:
            print(json.dumps(report))


if __name__ == "__main__":
    try:
        main()
    except (Refused, OSError, ValueError, zipfile.BadZipFile) as error:
        sys.exit(str(error))
    except KeyboardInterrupt:
        pass
