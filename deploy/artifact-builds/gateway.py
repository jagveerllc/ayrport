"""Private single-slot Docker build service. Only a trusted HTTPS proxy may reach loopback."""
import argparse
import hmac
import os
import re
import runpy
import selectors
import shutil
import stat
import struct
import subprocess
import tempfile
import threading
import time
import zipfile
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from uuid import uuid4

HERE = Path(__file__).resolve().parent
policy = runpy.run_path(str(HERE / "render.py"))
paths = runpy.run_path(str(HERE.parents[1] / "tools/build/paths.py"))
EXPORT = (HERE / "export.py").read_text(encoding="utf-8")
MAX = 128 * 1024**2
# What has to go in, and what has to come out.
RECIPES = {"web-v1": ("index.html", "index.html"), "godot-v1": ("project.godot", "index.html"), "play-v1": ("test.json", "report.json")}
DOCKER = ["/usr/bin/docker", "--host=unix:///var/run/docker.sock"]
ENV = {"PATH": "/usr/bin:/bin", "DOCKER_CONFIG": "/var/empty/ayrport-docker"}
LOCK = threading.Lock()


def inventory(stream, target=None, normalized=None):
    """Bound the central directory before ZipFile allocates entries. Never use extractall."""
    length = stream.seek(0, 2)
    if not 22 <= length <= MAX:
        raise ValueError()
    if length >= 42:
        stream.seek(-42, 2)
        if stream.read(4) == b"PK\x06\x07":
            raise ValueError()  # Zip64 is outside these limits.
    stream.seek(-22, 2)
    signature, disk, start, count, entries, size, offset, comment = struct.unpack("<4s4H2IH", stream.read(22))
    if (signature != b"PK\x05\x06" or disk or start or comment or count != entries or not 0 < entries <= 1000
            or offset + size != length - 22 or size > 512 * 1024):
        raise ValueError()
    files = set()
    folders = {}
    total = 0
    with zipfile.ZipFile(stream) as archive:
        if len(archive.infolist()) != entries or archive.start_dir != offset:
            raise ValueError()
        for entry in archive.infolist():
            path = entry.filename
            parts = path.split("/")
            total += entry.file_size
            if (entry.flag_bits & ~0x808 or entry.compress_type != zipfile.ZIP_STORED
                    or entry.file_size != entry.compress_size or entry.file_size > 64 * 1024**2
                    or total > MAX or path != entry.orig_filename
                    or stat.S_IFMT(entry.external_attr >> 16) not in (0, stat.S_IFREG)
                    or path.lower() in files or path.lower() in folders):
                raise ValueError()
            paths["check_name"](path)
            for i in range(1, len(parts)):
                folder = "/".join(parts[:i])
                key = folder.lower()
                if key in files or folders.setdefault(key, folder) != folder or len(folders) > 1000:
                    raise ValueError()
            files.add(path.lower())
            with archive.open(entry) as source:
                if normalized is not None:
                    with normalized.open(path, "w") as destination:
                        shutil.copyfileobj(source, destination, 65536)
                elif target is None:
                    while source.read(65536):
                        pass  # force CRC and local header validation
                else:
                    file = target / path
                    file.parent.mkdir(parents=True, exist_ok=True)
                    with file.open("xb") as destination:
                        shutil.copyfileobj(source, destination, 65536)
                    file.chmod(0o444)
        return set(archive.namelist())


def command(recipe, pins, source, name):
    if recipe not in RECIPES or not policy["IMAGE"].fullmatch(pins.get(recipe, "")):
        raise ValueError()
    # A browser alone starts some hundred threads, and its own sandbox needs calls that Docker's filter holds back. The other recipes keep that filter.
    limits = (["--pids-limit=1024", f"--security-opt=seccomp={HERE / 'play-seccomp.json'}"] if recipe == "play-v1" else ["--pids-limit=128"])
    return [*DOCKER, "run", "--rm", "--name", name, "--pull=never", "--runtime=runsc",
            "--user=10001:10001", "--network=none", "--read-only", "--cap-drop=ALL",
            "--security-opt=no-new-privileges", *limits, "--memory=2g", "--memory-swap=2g",
            "--cpus=2", "--ulimit=nofile=512:512", "--log-driver=none",
            "--mount", f"type=bind,source={source},target=/input,readonly,bind-recursive=disabled",
            "--tmpfs=/tmp:rw,nosuid,nodev,noexec,size=2g,uid=10001,gid=10001,mode=700",
            "--tmpfs=/output:rw,nosuid,nodev,noexec,size=128m,uid=10001,gid=10001,mode=700",
            "--workdir=/tmp", "--env=HOME=/tmp", "--env=TMPDIR=/tmp", "--entrypoint=python3",
            pins[recipe], "-I", "-c", EXPORT, recipe]


def destroy(name):
    # The exact container name is derived only from the gateway's private attempt directory.
    subprocess.run([*DOCKER, "rm", "-f", name], env=ENV, timeout=10, stdin=subprocess.DEVNULL,
                   stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, check=False)


def execute(recipe, pins, source, result):
    name = "ayrport-" + source.parent.name
    args = command(recipe, pins, source, name)
    deadline = time.monotonic() + 205
    with subprocess.Popen(args, env=ENV, stdin=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                          stdout=subprocess.PIPE) as process:
        try:
            with selectors.DefaultSelector() as selector:
                selector.register(process.stdout, selectors.EVENT_READ)
                while True:
                    remaining = deadline - time.monotonic()
                    if remaining <= 0 or not selector.select(remaining):
                        raise TimeoutError()
                    block = os.read(process.stdout.fileno(), 65536)
                    if not block:
                        break
                    if result.tell() + len(block) > MAX:
                        raise ValueError()
                    result.write(block)
            code = process.wait(timeout=max(0.1, deadline - time.monotonic()))
            if code == 3:  # The worker says what is wrong with the project. Only its maker reads it, as plain text.
                result.seek(0)
                raise paths["Refused"](result.read(4096).decode(errors="replace"))
            if code:
                raise ValueError()
        finally:
            if process.poll() is None:
                process.kill()
            destroy(name)


def build(recipe, pins, scratch, request, result, run=execute):
    folder = scratch / ("attempt-" + uuid4().hex)
    folder.mkdir(mode=0o700)
    try:
        source = folder / "input"
        source.mkdir()
        needed, made = RECIPES[recipe]
        if needed not in inventory(request, source):
            raise ValueError()
        for path, _, _ in os.walk(source):
            Path(path).chmod(0o755)
        # Serialize a fresh stored archive. No container-supplied ZIP metadata reaches the browser.
        with tempfile.TemporaryFile(dir=scratch) as untrusted:
            run(recipe, pins, source, untrusted)
            with zipfile.ZipFile(result, "w", allowZip64=False) as normalized:
                names = inventory(untrusted, normalized=normalized)
        if made not in names or result.seek(0, 2) > MAX:
            raise ValueError()
        return result.tell()
    finally:
        shutil.rmtree(folder)


class Handler(BaseHTTPRequestHandler):
    timeout = 20

    def log_message(self, *args):
        pass  # no request metadata, auth headers or worker output in logs

    def refuse(self, reason):
        text = "\n".join("".join(c for c in line if c.isprintable()).strip() for line in reason.splitlines()).strip()[:1500].encode()
        self.send_response(422)
        self.send_header("Content-Type", "text/plain; charset=utf-8")
        self.send_header("Content-Length", str(len(text)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(text)

    def body(self, remaining):
        deadline = time.monotonic() + 20
        while remaining:
            if time.monotonic() >= deadline:
                raise TimeoutError()
            block = self.rfile.read1(min(remaining, 65536))
            if not block:
                raise ValueError()
            yield block
            remaining -= len(block)

    def do_POST(self):
        self.close_connection = True
        recipe = self.path.removeprefix("/")
        if self.path != "/" + recipe or recipe not in RECIPES or recipe not in self.server.pins:
            return self.send_error(404)
        auth = self.headers.get_all("Authorization", [])
        if len(auth) != 1 or not hmac.compare_digest(auth[0].encode(), self.server.authorization):
            return self.send_error(401)
        lengths = self.headers.get_all("Content-Length", [])
        if ("Transfer-Encoding" in self.headers or "Content-Encoding" in self.headers
                or self.headers.get_all("Content-Type") != ["application/zip"] or len(lengths) != 1
                or not re.fullmatch("[0-9]{1,9}", lengths[0]) or not 0 < int(lengths[0]) <= MAX):
            return self.send_error(400)
        if not LOCK.acquire(blocking=False):
            # Whoever is still sending when the connection closes never reads the answer.
            try:
                for _ in self.body(int(lengths[0])):
                    pass
            except (ValueError, OSError):
                return None
            return self.send_error(429)
        try:
            with tempfile.TemporaryFile(dir=self.server.scratch) as request, tempfile.TemporaryFile(
                    dir=self.server.scratch) as result:
                try:
                    for block in self.body(int(lengths[0])):
                        request.write(block)
                    size = build(recipe, self.server.pins, self.server.scratch, request, result)
                except paths["Refused"] as error:
                    return self.refuse(str(error))
                except (ValueError, OSError, EOFError, subprocess.SubprocessError, zipfile.BadZipFile,
                        RuntimeError, NotImplementedError):
                    return self.send_error(422)
                self.send_response(200)
                self.send_header("Content-Type", "application/zip")
                self.send_header("Content-Length", str(size))
                self.send_header("Cache-Control", "no-store")
                self.end_headers()
                result.seek(0)
                shutil.copyfileobj(result, self.wfile, 65536)
        finally:
            LOCK.release()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("pins", type=Path)
    parser.add_argument("token", type=Path)
    parser.add_argument("scratch", type=Path)
    args = parser.parse_args()
    token = args.token.read_bytes().strip()
    scratch = args.scratch.resolve(strict=True)
    if (not re.fullmatch(rb"[!-~]{32,256}", token) or not re.fullmatch("/[a-zA-Z0-9_./-]+", str(scratch))
            or scratch.stat().st_mode & 0o077 or scratch.stat().st_uid != os.geteuid()):
        parser.error("Require a private scratch directory and a 32–256 byte bearer token")
    with ThreadingHTTPServer(("127.0.0.1", 9047), Handler) as server:
        server.daemon_threads = False
        server.pins = policy["approvals"](args.pins)
        server.authorization = b"Bearer " + token
        server.scratch = scratch
        for directory in scratch.iterdir():
            if re.fullmatch(r"attempt-[0-9a-f]{32}", directory.name) and not directory.is_symlink():
                destroy("ayrport-" + directory.name)
                shutil.rmtree(directory)
        server.serve_forever()
