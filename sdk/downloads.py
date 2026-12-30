"""Build what creators download from Creator studio: python3 sdk/downloads.py [--check]"""

import io
import sys
import zipfile
from pathlib import Path

SDK = Path(__file__).resolve().parent
DOWNLOADS = SDK.parent / "spa/ayrport/public/sdk"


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
    return {
        "ayrport.v2.js": library,
        "ayrport.v2.d.ts": (SDK / "javascript/ayrport.v2.d.ts").read_bytes(),
        "ayrport-upload.mjs": (SDK / "upload/ayrport-upload.mjs").read_bytes(),
        "ayrport-godot.zip": pack(tree(SDK / "godot", "addons/ayrport", "**/*")),
        # Ready to upload as it is.
        "ayrport-sample-game.zip": pack({
            **tree(SDK.parent / "examples/web-game", ".", "index.html", "game.mjs", "gamelet.mjs", "style.css", "ayrport-game.json"),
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
