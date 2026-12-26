#!/usr/bin/env python3
"""Validate, preview and export a trusted local Ayrport Stories project."""

import argparse
import base64
import html
import io
import json
import re
import shutil
import sys
import zipfile
from graphlib import CycleError, TopologicalSorter
from math import isclose
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from string import Template
from urllib.parse import urlsplit

try:
    from jsonschema import Draft202012Validator
except ImportError:
    sys.exit("Install the build tools with python3 -m pip install -r sdk/stories/requirements.txt")

SDK = Path(__file__).resolve().parent
SCHEMA = Draft202012Validator(json.loads((SDK / "story.schema.json").read_text("utf-8")))
MIB = 1024 * 1024
TYPES = {
    ".html": "text/html; charset=utf-8", ".js": "text/javascript; charset=utf-8",
    ".css": "text/css; charset=utf-8", ".json": "application/json", ".txt": "text/plain",
    ".md": "text/markdown", ".woff2": "font/woff2", ".mp3": "audio/mpeg",
    ".webp": "image/webp", ".jpg": "image/jpeg", ".png": "image/png", ".svg": "image/svg+xml",
}


def unique_keys(pairs):
    obj = {}
    for key, value in pairs:
        if key in obj:
            raise ValueError(f"story.json: duplicate property {key!r}")
        obj[key] = value
    return obj


def validate(story):
    """Validate graph topology and stable references after per-field validation."""
    errors = [f"story.json {error.json_path}: {error.message}" for error in SCHEMA.iter_errors(story)]
    if errors:
        raise ValueError("\n".join(errors))
    encoded(story)  # Reject non-finite JSON numbers before computing timings.
    scenes = {scene["id"]: scene for scene in story["scenes"]}
    if len(scenes) != len(story["scenes"]):
        raise ValueError("story.json scenes: duplicate scene ID")
    if story["start"] != next(iter(scenes)):
        raise ValueError("story.json start: expected the first scene ID")
    for retired, target in story.get("migrations", {}).items():
        if retired in scenes or target not in scenes:
            raise ValueError(f"story.json migrations.{retired}: expected a retired ID mapped to a live scene")

    graph = TopologicalSorter()
    incoming = set()
    choices = {}
    for i, scene in enumerate(scenes.values()):
        field = f"story.json scenes[{i}]"
        if "paragraphIds" in scene and len(scene["paragraphIds"]) != len(scene["text"]):
            raise ValueError(f"{field}.paragraphIds: provide one stable ID per paragraph")
        if "paragraphCueSeconds" in scene:
            cues = scene["paragraphCueSeconds"]
            if len(cues) != len(scene["text"]) or cues[0] != 0 or any(
                    a >= b for a, b in zip(cues, [*cues[1:], scene["durationSeconds"]])):
                raise ValueError(f"{field}.paragraphCueSeconds: ascending cue per paragraph, starting at zero before scene end")
        if "interaction" in scene and scene["interaction"]["atSeconds"] >= scene["durationSeconds"]:
            raise ValueError(f"{field}.interaction.atSeconds: must precede scene end")
        points = [point["id"] for point in scene.get("hotspots", [])]
        if len(points) != len(set(points)):
            raise ValueError(f"{field}.hotspots: duplicate ID")
        targets = {"next": scene["next"]} if "next" in scene else {}
        for j, choice in enumerate(scene.get("choices", [])):
            if choice["id"] in choices:
                raise ValueError(f"{field}.choices[{j}].id: duplicate choice ID")
            choices[choice["id"]] = choice["next"]
            targets[f"choices[{j}].next"] = choice["next"]
        graph.add(scene["id"])
        for key, target in targets.items():
            if target not in scenes:
                raise ValueError(f"{field}.{key}: unknown scene {target!r}")
            graph.add(target, scene["id"])
            incoming.add(target)

    # A finite acyclic graph with exactly one source is entirely reachable.
    try:
        order = list(graph.static_order())
    except CycleError as error:
        raise ValueError("story.json scenes: cycle at " + " → ".join(error.args[1])) from error
    for i, scene_id in enumerate(scenes):
        if scene_id not in incoming and scene_id != story["start"]:
            raise ValueError(f"story.json scenes[{i}]: unreachable scene {scene_id!r}")

    # Only referenced choices matter when computing possible text variants.
    needed = {item["whenChoiceId"] for scene in scenes.values() for item in scene.get("variants", [])}
    reached = {scene_id: set() for scene_id in scenes}
    for scene_id in order:
        scene = scenes[scene_id]
        if "next" in scene:
            reached[scene["next"]].update(reached[scene_id])
        for option in scene.get("choices", []):
            target = reached[option["next"]]
            target.update(reached[scene_id])
            if option["id"] in needed:
                target.add(option["id"])
    for i, scene in enumerate(scenes.values()):
        seen = set()
        for j, variant in enumerate(scene.get("variants", [])):
            field = f"story.json scenes[{i}].variants[{j}]"
            if len(variant["text"]) != len(scene["text"]):
                raise ValueError(f"{field}.text: match the number of base paragraphs")
            choice = variant["whenChoiceId"]
            if choice not in reached[scene["id"]] or choice in seen:
                raise ValueError(f"{field}.whenChoiceId: duplicate or unreachable choice")
            seen.add(choice)

    seen = set()
    for i, excerpt in enumerate(story.get("excerpts", [])):
        field = f"story.json excerpts[{i}]"
        if excerpt["slug"] in seen:
            raise ValueError(f"{field}.slug: duplicate excerpt slug")
        seen.add(excerpt["slug"])
        sample = excerpt["scenes"]
        for j, scene_id in enumerate(sample):
            if scene_id not in scenes or (j and scenes[sample[j - 1]].get("next") != scene_id):
                raise ValueError(f"{field}.scenes[{j}]: expected a contiguous path without choices")
        duration = sum(scenes[s]["durationSeconds"] for s in sample)
        if not isclose(duration, excerpt["durationSeconds"]):
            raise ValueError(f"{field}.durationSeconds: expected {duration:g} for the selected scenes")
        if excerpt["routeId"] not in scenes:
            raise ValueError(f"{field}.routeId: unknown destination")
        for key, limit in (("title", 80), ("contentNotes", 500)):
            value = excerpt.get(key, "")
            if len(value.encode("utf-16-le")) > 2 * limit or not value.isprintable():
                raise ValueError(f"{field}.{key}: expected printable text up to {limit} UTF-16 units")


def encoded(obj):
    return json.dumps(obj, ensure_ascii=False, allow_nan=False, separators=(",", ":")).encode()


def manifest(story):
    fields = ("slug", "title", "durationSeconds", "routeId", "suitability", "contentNotes")
    samples = [{key: item[key] for key in fields if key in item} for item in story.get("excerpts", [])]
    routes = [story["start"]] + [sample["routeId"] for sample in samples]
    return encoded({
        "schemaVersion": 2, "runtime": "web", "entrypoint": "index.html",
        "engine": "ayrport-stories",
        "story": {"version": 1, "routes": list(dict.fromkeys(routes)), "excerpts": samples}
    })


def load(project, *, draft=False):
    """Build an allowlisted inventory. Never walk the author's directory."""
    source = project / "story.json"
    if source.is_symlink():
        raise ValueError("story.json: symbolic links are not supported")
    story = json.loads(source.read_text("utf-8"), object_pairs_hook=unique_keys)
    validate(story)
    files = {"story.json": encoded(story), "ayrport-game.json": manifest(story)}
    for path in ("LICENSE", "NOTICE"):
        files[path] = (SDK.parent / path).read_bytes()
    files["ayrport.v2.js"] = (SDK.parent / "javascript/ayrport.v2.js").read_bytes()
    for path in ("reader/reader.js", "reader/reader.css", "bridge/bridge.js"):
        files[path] = (SDK / path).read_bytes()
    for font in (SDK / "reader/fonts").glob("*"):
        if font.suffix in (".woff2", ".txt"):
            files[font.relative_to(SDK).as_posix()] = font.read_bytes()

    assets = set(story.get("assets", []))
    for scene in story["scenes"]:
        assets.update(scene[key] for key in ("audio", "image") if key in scene)
    if "audio/audio.js" not in assets and any("audio" in scene for scene in story["scenes"]):
        files["reader/narration.js"] = (SDK / "reader/narration.js").read_bytes()
    if len(files) + len(assets) + 1 > 2000:
        raise ValueError("Package exceeds 2,000 files")
    if len(set(a.casefold() for a in assets)) != len(assets):
        raise ValueError("story.json: asset names must be unique ignoring case")
    remaining = 512 * MIB - sum(map(len, files.values()))
    for path in sorted(assets):
        file = project / path
        if file.is_symlink() or file.parent.is_symlink() or not path.isprintable() or len(path) > 512:
            raise ValueError(f"story.json: invalid asset path {path!r}")
        if draft and not file.exists():
            print(f"Draft preview is missing {path}", file=sys.stderr)
            continue
        if not file.is_file() or file.stat().st_size == 0:
            raise ValueError(f"story.json: missing or empty asset {path}")
        remaining -= file.stat().st_size
        if remaining < 0:
            raise ValueError("Package exceeds 512 MiB expanded")
        files[path] = file.read_bytes()

    files["index.html"] = page(story, files)
    if remaining < len(files["index.html"]) or len(files["ayrport-game.json"]) > 32 * 1024:
        raise ValueError("Package or manifest exceeds the Ayrport size limit")
    return story, files


def mime(path):
    # Keep embedded data URLs stable even on machines without font/media MIME mappings.
    return TYPES.get(Path(path).suffix, "application/octet-stream")


def page(story, files, *, standalone=False):
    """Generate the reader once for both the ZIP and file:// distribution."""
    def data_url(path):
        content = base64.b64encode(files[path]).decode()
        return f"data:{mime(path)};base64,{content}"

    def stylesheet(path):
        if not standalone:
            return f'<link rel="stylesheet" href="{path}">'
        css = files[path].decode()

        def inline(match):
            relative = match.group(1)
            if relative.startswith(("data:", "#")):
                return match.group()
            asset = (Path(path).parent / relative).as_posix()
            if asset not in files:
                raise ValueError(f"{path}: unknown CSS resource {relative}")
            return f'url("{data_url(asset)}")'

        css = re.sub(r"""url\(\s*['"]?([^'"()\s]+)['"]?\s*\)""", inline, css)
        return "<style>" + re.sub("</style", r"<\\/style", css, flags=re.I) + "</style>"

    def script(path):
        if not standalone:
            return f'<script src="{path}"></script>'
        js = files[path].decode()
        # Art hooks use literal, package-relative asset names.
        if path.startswith("art/"):
            for name in files:
                if name.startswith("art/") and mime(name).startswith("image/"):
                    inline = data_url(name)
                    for quote in ("'", '"'):
                        js = js.replace(quote + name + quote, quote + inline + quote)
        return "<script>" + re.sub("</script", r"<\\/script", js, flags=re.I) + "</script>"

    styles = ["reader/reader.css", "art/art.css"]
    scripts = ["ayrport.v2.js", "bridge/bridge.js", "art/art.js", "audio/audio.js",
               "reader/narration.js", "reader/reader.js"]
    credits = ""
    if standalone:
        story = json.loads(files["story.json"])
        for scene in story["scenes"]:
            for key in ("audio", "image"):
                if key in scene:
                    scene[key] = data_url(scene[key])
        notices = [f"{key}\n{html.escape(files[key].decode())}" for key in sorted(files)
                   if key in ("NOTICE", "LICENSE") or key.endswith((".txt", ".md"))]
        credits = '<template id="licenses"><pre>' + "\n\n".join(notices) + "</pre></template>"
    template = Template((SDK / "index.html").read_text("utf-8"))
    return template.substitute(
        title=html.escape(story["title"]), language=html.escape(story["language"]),
        styles="\n  ".join(stylesheet(path) for path in styles if path in files),
        scripts="\n  ".join(script(path) for path in scripts if path in files),
        data=encoded(story).decode().replace("<", r"\u003c"), credits=credits
    ).encode()


def package(files):
    """Stable order, timestamp and permissions keep successive exports identical."""
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, "w") as archive:
        for name in sorted(files):
            info = zipfile.ZipInfo(name)
            info.create_system = 3
            info.external_attr = 0o100644 << 16
            archive.writestr(info, files[name], compress_type=zipfile.ZIP_DEFLATED)
    if buffer.tell() > 256 * MIB:
        raise ValueError("ZIP exceeds 256 MiB")
    return buffer.getvalue()


def byte_range(header, size):
    """Resolve a single inclusive byte range for seeking in bundled narration."""
    match = re.fullmatch(r"bytes=([0-9]{0,18})-([0-9]{0,18})", header, re.I)
    if not match:
        return None
    first, last = match.groups()
    if first:
        start = int(first)
        end = min(int(last), size - 1) if last else size - 1
    else:
        start = max(0, size - int(last or 0))
        end = size - 1
    return (start, end) if start <= end else None


def preview(files, port):
    """Loopback preview of a snapshot. The host simulator is never in the ZIP."""
    for name in ("preview.html", "preview.css", "preview.js"):
        path = SDK / "bridge" / name
        if path.is_file():
            files[f"bridge/{name}"] = path.read_bytes()

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            if self.headers.get("Host") not in (f"127.0.0.1:{self.server.server_port}",
                                                f"localhost:{self.server.server_port}"):
                self.send_error(400)
                return
            path = urlsplit(self.path).path.removeprefix("/") or "index.html"
            if path not in files:
                self.send_error(404)
                return
            body = files[path]
            requested = self.headers.get("Range") if self.command == "GET" else None
            if requested is not None:
                span = byte_range(requested, len(body))
                if span is None:
                    self.send_response(416)
                    self.send_header("Content-Range", f"bytes */{len(body)}")
                    self.send_header("Content-Length", "0")
                    self.end_headers()
                    return
                start, end = span
                self.send_response(206)
                self.send_header("Content-Range", f"bytes {start}-{end}/{len(body)}")
                body = body[start:end + 1]
            else:
                self.send_response(200)
            self.send_header("Accept-Ranges", "bytes")
            self.send_header("Content-Type", mime(path))
            self.send_header("Content-Length", str(len(body)))
            self.send_header("Cache-Control", "no-store")
            self.send_header("X-Content-Type-Options", "nosniff")
            self.send_header("Content-Security-Policy", "default-src 'self' data: blob:; "
                             "script-src 'self' 'unsafe-inline' 'wasm-unsafe-eval'; "
                             "style-src 'self' 'unsafe-inline'; connect-src 'self' blob: data:; "
                             "base-uri 'none'; object-src 'none'; form-action 'none'; frame-ancestors 'self'")
            self.end_headers()
            if self.command != "HEAD":
                self.wfile.write(body)

        do_HEAD = do_GET

        def log_message(self, *args):
            pass

    with ThreadingHTTPServer(("127.0.0.1", port), Handler) as server:
        url = f"http://127.0.0.1:{server.server_port}/"
        print(url, flush=True)
        if "bridge/preview.html" in files:
            print(url + "bridge/preview.html", flush=True)
        server.serve_forever()


FORMATS = SCHEMA.schema["properties"]["format"]["enum"]


def starter(project, story_format=None):
    slug = project.name
    if story_format is not None:
        if story_format not in FORMATS:
            raise ValueError(f"Unknown format {story_format!r}")
        template = SDK / "templates" / story_format
        data = json.loads((template / "story.json").read_text("utf-8"))
        data["id"] = slug
        validate(data)
        shutil.copytree(template, project)
        (project / "story.json").write_text(json.dumps(data, indent=2, ensure_ascii=False) + "\n", "utf-8")
        return
    story = {
        "formatVersion": 1, "id": slug, "title": slug.replace("-", " ").title(),
        "language": "en", "start": "platform",
        "scenes": [
            {"id": "platform", "title": "The platform", "durationSeconds": 8,
             "text": ["The train was late again. This time, someone had left a letter."],
             "description": "A folded letter waits on an empty bench.", "next": "letter"},
            {"id": "letter", "title": "The letter", "durationSeconds": 8,
             "text": ["It was in my own handwriting."], "description": "A handwritten note."}
        ],
        "excerpts": [{"slug": "the-bench", "title": "The bench", "durationSeconds": 8,
                      "scenes": ["platform"], "routeId": "letter"}]
    }
    validate(story)
    project.mkdir(parents=True)
    (project / "story.json").write_text(json.dumps(story, indent=2) + "\n", "utf-8")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="action", required=True)
    for name in ("init", "check", "preview", "pack", "standalone"):
        cmd = commands.add_parser(name)
        cmd.add_argument("project", type=Path)
        if name == "init":
            cmd.add_argument("--format", choices=FORMATS, help="copy a fully illustrated starter project")
        if name == "preview":
            cmd.add_argument("--port", type=int, default=0, help="loopback port, 0 chooses a free port")
            cmd.add_argument("--draft", action="store_true", help="allow absent author assets while composing")
        if name in ("pack", "standalone"):
            cmd.add_argument("--out", type=Path, required=True)
    options = parser.parse_args()
    if options.action == "init":
        starter(options.project, options.format)
        return
    story, files = load(options.project, draft=getattr(options, "draft", False))
    if options.action == "preview":
        if not 0 <= options.port <= 65535:
            parser.error("port must be between 0 and 65535")
        preview(files, options.port)
        return
    output = page(story, files, standalone=True) if options.action == "standalone" else package(files)
    if options.action == "check":
        scenes, excerpts = len(story["scenes"]), len(story.get("excerpts", []))
        print(f'{story["title"]} — {scenes} scene{"" if scenes == 1 else "s"}, '
              f'{excerpts} excerpt{"" if excerpts == 1 else "s"}')
        return
    if options.out.suffix.lower() != (".zip" if options.action == "pack" else ".html"):
        parser.error("output must be a .zip for pack or an .html for standalone")
    options.out.parent.mkdir(parents=True, exist_ok=True)
    options.out.write_bytes(output)
    print(options.out)


if __name__ == "__main__":
    try:
        main()
    except KeyboardInterrupt:
        pass
    except (OSError, ValueError) as error:
        sys.exit(str(error))
