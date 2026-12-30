"""Local, offline compositor. Only approved raster layers cross the input boundary."""
import argparse
import hashlib
import io
import json
import os
from pathlib import Path
import re
import resource
import stat

from PIL import Image


def require(condition, message):
    if not condition:
        raise ValueError(message)


def integer(value, minimum, maximum):
    require(type(value) is int and minimum <= value <= maximum, "invalid integer")
    return value


def approved(path, digest, limit):
    # No device, symlink, pipe, URL, or value from the environment is a layer.
    with os.fdopen(os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK), "rb") as file:
        require(stat.S_ISREG(os.fstat(file.fileno()).st_mode), "expected a regular file")
        data = file.read(limit + 1)
    require(len(data) <= limit, "oversized file")
    require(hashlib.sha256(data).hexdigest() == digest, "input changed since approval")
    return data


def unique(pairs):
    result = dict(pairs)
    require(len(result) == len(pairs), "duplicate key")
    return result


def load_layer(folder, spec):
    require(type(spec) is dict and set(spec) == {"file", "sha256", "from", "to"}, "invalid layer")
    name = spec["file"]
    require(type(name) is str and re.fullmatch(r"[A-Za-z0-9_-]{1,96}\.png", name), "unsafe path")
    for pair in [spec["from"], spec["to"]]:
        require(type(pair) is list and len(pair) == 2, "expected a coordinate pair")
        for coordinate in pair:
            integer(coordinate, -4096, 4096)
    data = approved(folder / name, spec["sha256"], 4 * 1024 * 1024)
    with Image.open(io.BytesIO(data), formats=["PNG"]) as image:
        require(image.n_frames == 1 and max(image.size) <= 2048, "expected a small still")
        # The output is always a new canvas. Source text chunks and profiles are private.
        return image.convert("RGBA"), spec["from"], spec["to"]


def render(source, digest, output):
    folder = source.parent.resolve()
    target = output.resolve()
    require(not target.is_relative_to(folder), "choose a new directory outside the source tree")
    spec = json.loads(approved(source, digest, 16384), object_pairs_hook=unique)
    require(type(spec) is dict and set(spec) == {"size", "frames", "ms", "layers"}, "invalid scene")
    require(type(spec["size"]) is list and len(spec["size"]) == 2, "invalid size")
    size = tuple(integer(n, 1, 1280) for n in spec["size"])
    frames = integer(spec["frames"], 1, 30)
    require(frames * size[0] * size[1] <= 12000000, "frame pixel budget exceeded")
    duration = integer(spec["ms"], 50, 2000)
    require(type(spec["layers"]) is list and 1 <= len(spec["layers"]) <= 8, "invalid layer count")
    layers = [load_layer(folder, layer) for layer in spec["layers"]]
    results = []
    for frame in range(frames):
        image = Image.new("RGBA", size)
        for layer, start, end in layers:
            position = tuple(round(a + (b - a) * frame / max(frames - 1, 1)) for a, b in zip(start, end))
            image.alpha_composite(layer, position)
        results.append(image)
    target.mkdir(mode=0o700)
    poster = results[0]
    poster.save(target / "poster.png")
    thumbnail = poster.copy()
    thumbnail.thumbnail((320, 320), Image.Resampling.LANCZOS)
    thumbnail.save(target / "thumbnail.png")
    if frames > 1:
        poster.save(target / "motion.png", save_all=True, append_images=results[1:], duration=duration, loop=0)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("scene", type=Path)
    parser.add_argument("--approve", required=True, help="reviewed scene SHA-256")
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    for key, limit in [(resource.RLIMIT_AS, 512 << 20), (resource.RLIMIT_FSIZE, 64 << 20),
                       (resource.RLIMIT_CPU, 15)]:
        resource.setrlimit(key, (limit, limit))
    try:
        render(args.scene, args.approve, args.out)
    except (ValueError, OSError, MemoryError, Image.DecompressionBombError) as exc:
        parser.error(str(exc))
