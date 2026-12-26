"""Build what creators download from Creator studio: python3 sdk/downloads.py [--check]"""

import io
import sys
import zipfile
from pathlib import Path

SDK = Path(__file__).resolve().parent
DOWNLOADS = SDK.parent / "spa/ayrport/public/sdk"
STORY_TOOLS = """Ayrport Story tools

Unzip this file into an empty folder. You need Python 3.10 or later. In that folder run

  python3 -m venv .venv
  . .venv/bin/activate
  python3 -m pip install -r sdk/stories/requirements.txt
  python3 sdk/stories/story.py init my-story --format illustrated-story

The other formats are motion-comic, interactive-fiction, living-storybook, cinematic-short and
interactive-documentary. Edit my-story/story.json, replace the pictures in my-story/art, then run

  python3 sdk/stories/story.py check my-story
  python3 sdk/stories/story.py preview my-story
  python3 sdk/stories/story.py pack my-story --out story-build.zip

Upload story-build.zip to your story in Creator studio. sdk/stories/README.md explains the rest.
Everything here is under the Apache License 2.0 (sdk/LICENSE).
"""


def pack(files):
    """A ZIP that is the same on every machine: fixed dates and permissions, and nothing compressed."""
    data = io.BytesIO()
    with zipfile.ZipFile(data, "w") as archive:
        for name, content in files.items():
            info = zipfile.ZipInfo(name)
            info.create_system = 3
            info.external_attr = 0o100644 << 16
            archive.writestr(info, content)
    return data.getvalue()


def tree(root, folder, *patterns):
    """The files under folder that match, by their path from root."""
    paths = sorted(path for pattern in patterns for path in (root / folder).glob(pattern) if path.is_file())
    return {path.relative_to(root).as_posix(): path.read_bytes() for path in paths}


def downloads():
    library = (SDK / "javascript/ayrport.v2.js").read_bytes()
    stories = tree(SDK.parent, "sdk/stories", "story.*", "index.html", "requirements.txt", "README.md",
                   "reader/reader.js", "reader/reader.css", "reader/narration.js", "reader/README.md",
                   "reader/fonts/*", "bridge/bridge.js", "bridge/preview.*", "templates/*/story.json",
                   "templates/*/art/*.svg")
    return {
        "ayrport.v2.js": library,
        "ayrport.v2.d.ts": (SDK / "javascript/ayrport.v2.d.ts").read_bytes(),
        "ayrport-upload.mjs": (SDK / "upload/ayrport-upload.mjs").read_bytes(),
        "ayrport-godot.zip": pack(tree(SDK / "godot", "addons/ayrport", "**/*")),
        "ayrport-stories.zip": pack({
            "README.txt": STORY_TOOLS.encode(), **stories,
            **{f"sdk/{name}": (SDK / name).read_bytes() for name in ("LICENSE", "NOTICE")},
            "sdk/javascript/ayrport.v2.js": library}),
        # Ready to upload as it is.
        "ayrport-sample-game.zip": pack({
            **tree(SDK.parent / "examples/web-game", ".", "index.html", "game.mjs", "style.css", "ayrport-game.json"),
            "LICENSE": (SDK / "LICENSE").read_bytes(), "ayrport.v2.js": library}),
    }


if __name__ == "__main__":
    built = downloads()
    if sys.argv[1:] == ["--check"]:
        shipped = {path.name: path.read_bytes() for path in DOWNLOADS.iterdir()}
        if shipped != built:
            sys.exit("Creator studio's downloads are behind their sources: run python3 sdk/downloads.py")
    else:
        DOWNLOADS.mkdir(exist_ok=True)
        for old in DOWNLOADS.iterdir():
            old.unlink()
        for name, content in built.items():
            (DOWNLOADS / name).write_bytes(content)
