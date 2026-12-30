#!/usr/bin/env python3
# SPDX-License-Identifier: Apache-2.0
"""Upload a local browser build to an existing game. Run with Python 3.10+ and -I.

Signs in once, in the browser, at the authorization server the Ayrport app names, for this upload only."""

import argparse
import base64
import hashlib
import http.client
import json
import os
import re
import secrets
import stat
import sys
import tempfile
import threading
import time
import unicodedata
import urllib.error
import urllib.parse
import urllib.request
import uuid
import webbrowser
import zipfile
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

MIB = 1024 * 1024
MAX_ZIP = 256 * MIB
MAX_BYTES = 512 * MIB
MAX_FILES = 2000
MAC_METADATA = "__MACOSX/"
SCOPES = "ayrport.read ayrport.write"
ORIGIN = re.compile(r"https://[a-z0-9][a-z0-9.-]*(:[0-9]{1,5})?")
PRIVATE = re.compile(
    r"^\.|^node_modules$|^(?:id_rsa|id_ed25519|id_ecdsa|thumbs\.db|__macosx|ayrport-(?:desktop-)?upload\.py)$"
    r"|\.(?:pem|key|p12|pfx|kdbx|jks|keystore|sqlite3?|tfstate|(?:js|mjs|css)\.map)$", re.I)
# Words that name credentials, in files that hold text. Artwork, sound and levels may use them freely.
CREDENTIALS = re.compile(
    r"(?:^|[-_.])(?:creds|credentials?|secrets?|service[-_]?account|private[-_]?key|env)(?:[-_.]|$)", re.I)
TEXT = re.compile(r"^[^.]*$|\.(?:json|txt|ya?ml|ini|env)$", re.I)
CONTROLS = re.compile(r"[\x00-\x1f\x7f-\x9f\u2028-\u202e\u2066-\u2069]")


class Refused(Exception):
    """A user-facing error. Never display server response bodies or authorization data."""


def info(text):
    print(text, file=sys.stderr, flush=True)


def check_name(name, allowed=(), *, prebuilt=False):
    parts = name.removesuffix("/").split("/")
    if (len(name.encode("utf-16-le")) > 1024 or len(name.encode()) > 900
            or any(len(part.encode()) > 255 for part in parts) or ":" in name or "\\" in name or CONTROLS.search(name)
            or {"", ".", ".."}.intersection(parts)):
        raise Refused(f"A file's path isn't safe or is too long: {name!r}.")
    # Finder puts AppleDouble files beside the export in a prebuilt ZIP. The original ZIP
    # is uploaded unchanged, so check the underlying names for credentials there too.
    if prebuilt and name.startswith(MAC_METADATA):
        parts = [part.removeprefix("._") for part in parts[1:]]
    if name.removesuffix("/") in allowed:
        return
    if any(not part or PRIVATE.search(part) for part in parts) or (
            not name.endswith("/") and TEXT.search(parts[-1]) and CREDENTIALS.search(parts[-1])):
        raise Refused(f"Remove hidden files, credentials and development files from the export: {name!r}. "
                      "If players need this file, repeat the command with --allow and its path.")


def reserved_path(path):
    """Paths the processor writes or game hosts answer themselves (GamePackageInspector.ReservedPath)."""
    path = path.casefold()
    return path.partition("/")[0] in ("release-inventory.json", "package-rejection.json", "__launch", "__session") or any(
        path == folder or path.startswith(folder + "/")
        for folder in ("api", "mcp", "health", "__gamelet", ".well-known/oauth-protected-resource"))


def display(value, limit):
    if not isinstance(value, str):
        return False
    value = unicodedata.normalize("NFC", value.strip())
    if not value or "  " in value or any(
            c not in (" ", "\u200d") and unicodedata.category(c)[0] in "CZ" for c in value):
        return False
    # Ayrport counts graphemes. Leave exact segmentation of complex text to
    # the processor instead of counting the parts of an emoji separately.
    return len(value.encode("utf-16-le")) <= limit * 16 and (not value.isascii() or len(value) <= limit)


def valid_slug(value):
    return (isinstance(value, str) and len(value) <= 64 and
            re.fullmatch(r"[a-z0-9]+(?:-[a-z0-9]+)*", value) is not None)


def check_story(story):
    """Validate the public destinations. The scene graph belongs to the reader."""
    if (not isinstance(story, dict) or set(story) - {"version", "routes", "excerpts"}
            or type(story.get("version")) is not int or story["version"] != 1):
        raise Refused("Use a version 1 story declaration with named routes and optional excerpts.")
    routes = story.get("routes")
    if (not isinstance(routes, list) or not 1 <= len(routes) <= 256
            or not all(map(valid_slug, routes)) or len(set(routes)) != len(routes)):
        raise Refused("Provide 1 to 256 distinct story route slugs.")
    excerpts = story.get("excerpts", [])
    if not isinstance(excerpts, list) or len(excerpts) > 20:
        raise Refused("Provide an array of up to 20 story excerpts.")
    seen = set()
    for index, sample in enumerate(excerpts, 1):
        if not isinstance(sample, dict) or set(sample) - {
                "slug", "title", "durationSeconds", "routeId", "suitability", "contentNotes"}:
            raise Refused(f"Excerpt {index} contains invalid fields.")
        slug = sample.get("slug")
        if not valid_slug(slug) or slug in seen or sample.get("routeId") not in routes:
            raise Refused(f"Excerpt {index} needs a unique slug and a declared story destination.")
        seen.add(slug)
        seconds = sample.get("durationSeconds")
        if not display(sample.get("title"), 80) or type(seconds) is not int or not 1 <= seconds <= 120:
            raise Refused(f"Excerpt {index} needs a single-line title and an integer duration of 1 to 120 seconds.")
        rating = sample.get("suitability", "general")
        if (rating not in ("general", "mature") or
                (rating == "mature" or "contentNotes" in sample) and not display(sample.get("contentNotes"), 500)):
            raise Refused(f"Excerpt {index} needs general or mature suitability and notes for mature themes.")


def check_gamelets(entries):
    """Gamelets select levels in this package's index.html. They cannot supply a second entrypoint."""
    if not isinstance(entries, list) or len(entries) > 20:
        raise Refused("Provide an array of up to 20 gamelets.")
    seen = set()

    for index, entry in enumerate(entries, 1):
        if not isinstance(entry, dict) or set(entry) - {
                "slug", "title", "objective", "durationSeconds", "achievementId"}:
            raise Refused(f"Gamelet {index} contains invalid fields.")
        slug = entry.get("slug")
        if not valid_slug(slug) or slug in seen:
            raise Refused(f"Gamelet {index} needs a unique lowercase slug of up to 64 letters, digits and hyphens.")
        seen.add(slug)
        if not display(entry.get("title"), 80) or not display(entry.get("objective"), 200):
            raise Refused(f"Gamelet {index} needs a single-line title and objective of up to 80 and 200 characters.")
        seconds = entry.get("durationSeconds")
        if type(seconds) is not int or not 5 <= seconds <= 120:
            raise Refused(f"Gamelet {index} needs a durationSeconds integer between 5 and 120.")
        if "achievementId" in entry and (not isinstance(entry["achievementId"], str)
                                         or not re.fullmatch(r"[A-Za-z0-9_-]{1,32}", entry["achievementId"])):
            raise Refused(f"Gamelet {index} has an invalid achievementId.")


def check_artifact(data, paths):
    """Mirror the version 3 declaration and the release inventory rules without dependencies."""
    if (set(data) - {"schemaVersion", "runtime", "entrypoint", "action", "categories", "routes",
                     "capabilities", "previews"} or data.get("runtime") != "web"
            or data.get("entrypoint") != "index.html"
            or data.get("action", "explore") not in ("view", "listen", "play", "read", "watch", "explore")):
        raise Refused("Use the web runtime, index.html and supported version 3 fields.")

    def slugs(name, limit):
        values = data.get(name, [])
        if (not isinstance(values, list) or len(values) > limit or not all(map(valid_slug, values))
                or len(set(values)) != len(values)):
            raise Refused(f"Provide an array of up to {limit} unique slugs in {name}.")
        return set(values)

    def label(value, limit):
        return (isinstance(value, str) and value.strip() and len(value) <= limit
                and not re.search(r"[\x00-\x1f\x7f-\x9f\u2028\u2029\ud800-\udfff]", value))

    slugs("categories", 12)
    if slugs("capabilities", 5) - {"progress", "preferences", "scores", "achievements", "rooms"}:
        raise Refused("Unknown capability.")
    routes = slugs("routes", 256)
    previews = data.get("previews", [])
    if not isinstance(previews, list) or len(previews) > 20:
        raise Refused("Provide an array of up to 20 previews.")
    seen = set()
    for index, preview in enumerate(previews, 1):
        if not isinstance(preview, dict) or set(preview) - {
                "slug", "mode", "title", "durationSeconds", "objective", "routeId"}:
            raise Refused(f"Preview {index} contains invalid fields.")
        slug, mode = preview.get("slug"), preview.get("mode")
        if not valid_slug(slug) or slug in seen or not label(preview.get("title"), 80):
            raise Refused(f"Preview {index} needs a unique slug and a single-line title.")
        seen.add(slug)
        seconds = preview.get("durationSeconds")
        if (mode not in ("view", "clip", "continue", "challenge") or type(seconds) is not int
                or not (5 if mode == "challenge" else 1) <= seconds <= 120):
            raise Refused(f"Preview {index} needs a supported mode and duration.")
        if (("objective" in preview) != (mode == "challenge")
                or mode == "challenge" and not label(preview["objective"], 200)):
            raise Refused("Only challenges require an objective.")
        if (("routeId" in preview) != (mode == "continue")
                or mode == "continue" and (not valid_slug(preview["routeId"]) or preview["routeId"] not in routes)):
            raise Refused("Only continuation previews require a declared route.")
        if f"previews/{slug}/index.html" not in paths:
            raise Refused(f"Include previews/{slug}/index.html.")

    names = {}
    for path in paths:
        check_name(path)
        parts = path.split("/")
        parent = ""
        for part in parts:
            if parent and parent[1:] in paths:
                raise Refused(f"A file is also used as a directory: {path!r}.")
            if not re.fullmatch(r"[A-Za-z0-9_-][A-Za-z0-9._ -]*", part) or part.endswith((" ", ".")):
                raise Refused(f"Invalid artifact path: {path!r}.")
            parent += "/" + part
            if names.setdefault(parent.lower(), parent) != parent:
                raise Refused(f"Inconsistent path casing: {path!r}.")
        if path != "ayrport-game.json" and any(part.lower() == "ayrport-game.json" for part in parts):
            raise Refused("Include only one declaration at the root of the release.")
        if parts[0].lower() == "previews" and (
                len(parts) < 3 or parts[0] != "previews" or parts[1] not in seen
                or reserved_path("/".join(parts[2:]))):
            raise Refused(f"Invalid or undeclared preview path: {path!r}.")


def check_manifest(archive, prefix, paths):
    """Validate the optional manifest with the processor's size and shape limits."""
    manifest = prefix + "ayrport-game.json"
    if manifest not in paths:
        if any(path.casefold() == manifest.casefold() for path in paths):
            raise Refused("Use the exact filename ayrport-game.json.")
        return
    if archive.getinfo(manifest).file_size > 32768:
        raise Refused("The game manifest exceeds 32 KiB.")

    def unique(pairs):
        obj = dict(pairs)
        if len(obj) != len(pairs):
            raise Refused("Duplicate properties in the game manifest.")
        return obj

    def reject_constant(_):
        raise Refused("The game manifest contains an invalid number.")

    def check_depth(item, depth=1):
        if isinstance(item, (dict, list)):
            if depth > 8:
                raise Refused("The game manifest is too deeply nested.")
            for value in (item.values() if isinstance(item, dict) else item):
                check_depth(value, depth + 1)

    try:
        data = json.loads(archive.read(manifest).decode("utf-8-sig"), object_pairs_hook=unique,
                          parse_constant=reject_constant)
    except (ValueError, RecursionError, zipfile.BadZipFile) as error:
        raise Refused("The game manifest is unreadable or invalid JSON.") from error
    check_depth(data)
    if isinstance(data, dict) and type(data.get("schemaVersion")) is int and data["schemaVersion"] == 3:
        check_artifact(data, {path.removeprefix(prefix) for path in paths})
        return 3
    if (not isinstance(data, dict) or type(data.get("schemaVersion")) is not int or data["schemaVersion"] != 2
            or data.get("entrypoint") != "index.html" or data.get("runtime") != "web"):
        raise Refused("The game manifest must declare schemaVersion 3, the web runtime and the entrypoint index.html.")
    if "engine" in data and (not isinstance(data["engine"], str) or not data["engine"].strip()):
        raise Refused("Optional engine metadata must be a non-empty string.")
    if "excerpts" in data:
        raise Refused("Declare excerpts inside the story extension.")
    if "story" in data:
        if "gamelets" in data:
            raise Refused("A story can't have gamelets.")
        check_story(data["story"])
    if "gamelets" in data:
        check_gamelets(data["gamelets"])


def inspect(package, allowed=()):
    """Check ZIP structure and the optional manifest without extracting or running the game."""
    size = package.tell()
    if not 0 < size <= MAX_ZIP:
        raise Refused("Provide a nonempty ZIP of at most 256 MiB.")
    with zipfile.ZipFile(package) as archive:
        if len(archive.infolist()) > 4000:
            raise Refused("Too many ZIP entries. The limit is 4,000.")
        seen, paths, folders = set(), set(), set()
        expanded = 0
        for entry in archive.infolist():
            name = entry.filename
            check_name(name, allowed, prebuilt=True)
            kind = stat.S_IFMT(entry.external_attr >> 16)
            if entry.orig_filename != name or kind not in (0, stat.S_IFDIR if entry.is_dir() else stat.S_IFREG):
                raise Refused("Links, special files and unsafe names are not supported.")
            if entry.flag_bits & 1 or entry.compress_type not in (zipfile.ZIP_STORED, zipfile.ZIP_DEFLATED):
                raise Refused("Use an unencrypted ZIP with standard compression.")
            key = name.casefold()
            if key in seen:
                raise Refused("ZIP entries must have unique names, including case variations.")
            seen.add(key)
            folders.update(key[:i] for i, ch in enumerate(key) if ch == "/")
            if not entry.is_dir():
                paths.add(name)
                expanded += entry.file_size
                if expanded > MAX_BYTES or len(paths) > MAX_FILES:
                    raise Refused("The export exceeds 512 MiB unpacked or 2,000 files.")
        if folders.intersection(name.casefold() for name in paths):
            raise Refused("A file and directory share the same path.")
        # Count and validate every entry above. Exclude only top-level Finder metadata
        # from game discovery, including detection of the common export directory.
        game_paths = {name for name in paths if not name.startswith(MAC_METADATA)}
        if not game_paths:
            raise Refused("The ZIP has no game files.")
        root = "/".join(os.path.commonprefix([name.split("/")[:-1] for name in game_paths]))
        prefix = root + "/" if root else ""
        if prefix + "index.html" not in game_paths or any(
                not (name.startswith(prefix) or prefix.startswith(name))
                for name in archive.namelist() if not name.startswith(MAC_METADATA)):
            raise Refused("Choose the web export with index.html at its root.")
        if any(reserved_path(name.removeprefix(prefix)) for name in game_paths):
            raise Refused("Move files at paths Ayrport keeps for itself (api/, mcp/, health/, __launch, ...).")
        schema = check_manifest(archive, prefix, game_paths)
    package.seek(0)
    report = dict(files=len(paths), bytes=expanded, archiveBytes=size)
    if schema is not None:
        report["schemaVersion"] = schema
    return report


def checked_stat(path):
    meta = path.lstat()
    if (not (stat.S_ISDIR(meta.st_mode) or stat.S_ISREG(meta.st_mode))
            or getattr(meta, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT
            or (stat.S_ISREG(meta.st_mode) and meta.st_nlink != 1)):
        raise Refused("Export ordinary files only. Links and special files are not supported.")
    return meta


def copy_exact(path, meta, output):
    with path.open("rb") as source:
        if not os.path.samestat(meta, os.fstat(source.fileno())):
            raise Refused("The export changed while packaging. Finish building first.")
        remaining = meta.st_size
        while remaining:
            block = source.read(min(remaining, MIB))
            if not block:
                break
            remaining -= len(block)
            output.write(block)
        if remaining or source.read(1):
            raise Refused("The export changed while packaging. Finish building first.")


def prepare(source, package, allowed=()):
    """Snapshot the selected bytes before consent, including a prebuilt ZIP."""
    meta = checked_stat(source)
    if stat.S_ISREG(meta.st_mode):
        if source.suffix.lower() != ".zip" or meta.st_size > MAX_ZIP:
            raise Refused("Choose a web export folder or a ZIP up to 256 MiB.")
        copy_exact(source, meta, package)
    else:
        root = source.resolve(strict=True)
        todo, total, count = [root], 0, 0
        with zipfile.ZipFile(package, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=1) as archive:
            while todo:
                directory = todo.pop()
                for path in directory.iterdir():
                    name = path.relative_to(root).as_posix()
                    item = checked_stat(path)
                    if path.resolve(strict=True) != path:
                        raise Refused("Links are not supported in a game export.")
                    if path.name in (".DS_Store", "Thumbs.db") and stat.S_ISREG(item.st_mode):
                        continue
                    check_name(name + "/" if stat.S_ISDIR(item.st_mode) else name, allowed)
                    if stat.S_ISDIR(item.st_mode):
                        todo.append(path)
                        continue
                    count += 1
                    total += item.st_size
                    if total > MAX_BYTES or count > MAX_FILES:
                        raise Refused("The export exceeds 512 MiB unpacked or 2,000 files.")
                    with archive.open(name, "w") as target:
                        copy_exact(path, item, target)
                    if package.tell() > MAX_ZIP:
                        raise Refused("The ZIP exceeds 256 MiB.")
    return inspect(package, allowed)


class NoRedirects(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args):
        return None


def request(url, body=None, *, token=None, size=None, expected=200, timeout=20, schema=None):
    headers = {"Accept": "application/json"}
    if token:
        headers["Authorization"] = "Bearer " + token
    if size is not None:
        headers.update({"Content-Type": "application/zip", "Content-Length": str(size)})
        if schema == 3:
            headers["Ayrport-Release-Schema"] = "3"
    elif isinstance(body, dict):
        headers["Content-Type"] = "application/json"
        body = json.dumps(body).encode()
    elif body is not None:
        headers["Content-Type"] = "application/x-www-form-urlencoded"
        body = body.encode()
    req = urllib.request.Request(url, body, headers)
    try:
        with urllib.request.build_opener(NoRedirects()).open(req, timeout=timeout) as response:
            if response.status != expected:
                raise Refused(f"Unexpected server status {response.status}.")
            payload = response.read(MIB + 1)
            if len(payload) > MIB:
                raise Refused("Unexpected server response size.")
            data = json.loads(payload) if payload else {}
            if not isinstance(data, dict):
                raise Refused("Expected a JSON object from Ayrport.")
            return data
    except urllib.error.HTTPError as exc:
        hints = {401: "Sign in again.", 403: "Check publishing rights and consent for this workspace.",
                 404: "Check the app address, game ID and selected workspace.",
                 413: "Check the workspace upload limit.", 429: "Wait before trying again."}
        raise Refused(f"Request refused (HTTP {exc.code}). " + hints.get(exc.code, "Check Creator studio.")) from None


def callback(handler):
    """Accept only the registered path, state and issuer. Never echo the code."""
    if handler.headers.get_all("Host") != [handler.server.host] or handler.server.done.is_set():
        return 400
    if handler.path == "/":
        return 302
    if not handler.path.startswith("/callback?"):
        return 404
    try:
        query = urllib.parse.parse_qs(handler.path.partition("?")[2], keep_blank_values=True,
                                      strict_parsing=True, max_num_fields=12)
    except ValueError:
        return 400
    if (any(len(v) != 1 for v in query.values()) or
            query.get("state") != [handler.server.state] or query.get("iss") != [handler.server.issuer]):
        return 400
    if "error" in query:
        handler.server.result = ""
    elif query.get("code") and re.fullmatch(r"[a-zA-Z0-9_-]{43}", query["code"][0]):
        handler.server.result = query["code"][0]
    else:
        return 400
    handler.server.done.set()
    return 200


class BrowserHandler(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_GET(self):
        status = callback(self)
        self.send_response(status)
        self.send_header("Cache-Control", "no-store")
        self.send_header("Referrer-Policy", "no-referrer")
        self.send_header("Content-Type", "text/plain; charset=utf-8")
        if status == 302:
            self.send_header("Location", self.server.login)
        self.end_headers()
        if status == 200:
            self.wfile.write(b"You can close this tab. Return to the Ayrport upload in your terminal.")


def sign_in(resource, expected=None):
    """One loopback PKCE authorization at the app's authorization server. No refresh grant or credential store."""
    meta = request(resource.removesuffix("/mcp") + "/.well-known/oauth-protected-resource/mcp")
    servers = meta.get("authorization_servers")
    if (meta.get("resource") != resource or not isinstance(servers, list) or len(servers) != 1
            or not isinstance(servers[0], str) or not ORIGIN.fullmatch(servers[0]) or expected and servers[0] != expected):
        raise Refused("Check the Ayrport app address and --issuer. Its connection settings did not match.")
    issuer = servers[0]
    server_info = request(issuer + "/.well-known/oauth-authorization-server")
    oauth = issuer + "/api/oauth/"
    endpoints = {"registration": "register", "authorization": "authorize", "token": "token", "revocation": "revoke"}
    if (server_info.get("issuer") != issuer or server_info.get("authorization_response_iss_parameter_supported") is not True
            or "S256" not in server_info.get("code_challenge_methods_supported", [])
            or any(server_info.get(k + "_endpoint") != oauth + v for k, v in endpoints.items())):
        raise Refused("Unexpected authorization server settings.")
    with ThreadingHTTPServer(("127.0.0.1", 0), BrowserHandler) as server:
        server.host = f"127.0.0.1:{server.server_port}"
        start = f"http://{server.host}/"
        redirect = start + "callback"
        registered = request(oauth + "register", {
            "redirect_uris": [redirect], "client_name": "Ayrport upload", "grant_types": ["authorization_code"],
            "response_types": ["code"], "token_endpoint_auth_method": "none",
        }, expected=201)
        client = registered.get("client_id")
        if (not isinstance(client, str) or not client or registered.get("redirect_uris") != [redirect]
                or registered.get("token_endpoint_auth_method") != "none"):
            raise Refused("The authorization server could not register this upload.")
        verifier = secrets.token_urlsafe(48)
        challenge = base64.urlsafe_b64encode(hashlib.sha256(verifier.encode()).digest()).decode().rstrip("=")
        server.issuer, server.state, server.done = issuer, secrets.token_urlsafe(32), threading.Event()
        server.login = oauth + "authorize?" + urllib.parse.urlencode(dict(
            client_id=client, response_type="code", redirect_uri=redirect, resource=resource, scope=SCOPES,
            state=server.state, code_challenge_method="S256", code_challenge=challenge))
        threading.Thread(target=server.serve_forever, args=(0.1,), daemon=True).start()
        try:
            info(f"Choose the game's workspace at {issuer} and allow build uploads for this desktop client.")
            info(f"If your browser didn't open, visit {start} on this computer.")
            webbrowser.open(start)
            if not server.done.wait(300):
                raise Refused("Sign-in timed out. Start a new upload.")
            if not server.result:
                raise Refused("Sign-in canceled.")
        finally:
            server.shutdown()
    response = request(oauth + "token", urllib.parse.urlencode(dict(
        grant_type="authorization_code", code=server.result, code_verifier=verifier, redirect_uri=redirect,
        client_id=client, resource=resource)))
    token = response.get("access_token", "")
    if not re.fullmatch(r"jgmcp_[a-zA-Z0-9_-]{43}", token) or response.get("token_type") != "Bearer":
        raise Refused("The authorization server did not return a usable access token.")
    return issuer, client, token, response.get("scope", "")


def upload(resource, game, version, package, size, token, schema=None):
    path = f"{resource}/games/{game}/uploads"
    query = "?" + urllib.parse.urlencode({"version": version}) if version else ""
    # A dropped response may still mean the upload succeeded. Never replay the POST.
    state = request(path + query, package, token=token, size=size, expected=202, timeout=300, schema=schema)
    upload_id = str(uuid.UUID(state["id"]))
    info(f"Ayrport is checking upload {upload_id}.")
    deadline, delay = time.monotonic() + 300, 2
    while state.get("gameId") == game and state.get("id") == upload_id:
        status = state.get("status")
        if status == "Ready":
            return dict(gameId=game, uploadId=upload_id, releaseId=str(uuid.UUID(state["releaseId"])), status=status)
        if status == "Failed":
            reason = state.get("detail")
            raise Refused("Package rejected. " + (reason if display(reason, 300) else "Creator studio shows why."))
        if status not in ("Pending", "Processing"):
            break
        if time.monotonic() + delay > deadline:
            raise Refused(f"Check upload {upload_id} in Creator studio or with ayrport_upload_status.")
        time.sleep(delay)
        delay = min(10, delay + 1)
        state = request(path + "/" + upload_id, token=token)
    raise Refused("Unexpected game or upload in response. Check Creator studio.")


def origin(value):
    if not ORIGIN.fullmatch(value.removesuffix("/")):
        raise argparse.ArgumentTypeError("Use an HTTPS origin, e.g. https://app.example.org")
    return value.rstrip("/")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("build", type=Path, help="Static export folder or ZIP containing index.html")
    parser.add_argument("--url", type=origin, help="Ayrport app HTTPS origin")
    parser.add_argument("--issuer", type=origin, help="Optional: refuse any authorization server but this origin")
    parser.add_argument("--game", type=uuid.UUID, help="Game ID from Creator studio or ayrport_save_game")
    parser.add_argument("--version", help="Optional release label (up to 40 characters)")
    parser.add_argument("--allow", action="append", default=[], metavar="PATH",
                        help="Include this path of the export although its name looks private (repeatable)")
    parser.add_argument("--check", action="store_true", help="Validate locally without sending anything")
    args = parser.parse_args()
    if args.version and (len(args.version.encode("utf-16-le")) > 80 or CONTROLS.search(args.version)):
        parser.error("Use a one-line version up to 40 characters.")
    if not args.check and (not args.url or not args.game):
        parser.error("Specify --url and --game.")
    with tempfile.TemporaryFile() as package:
        report = prepare(args.build, package, args.allow)
        if args.check:
            print(json.dumps(report))
            return
        resource = args.url + "/mcp"
        info(f"{report['files']} files, {report['archiveBytes']} ZIP bytes for game {args.game} on {args.url}.")
        issuer, client, token, granted = sign_in(resource, args.issuer)
        try:
            if set(granted.split()) != set(SCOPES.split()):
                raise Refused("Choose a workspace where you can publish games and allow Ayrport build uploads.")
            result = upload(resource, str(args.game), args.version, package, report["archiveBytes"], token,
                            report.get("schemaVersion"))
            print(json.dumps(result))
        finally:
            try:
                request(issuer + "/api/oauth/revoke", urllib.parse.urlencode(dict(client_id=client, token=token)))
            except (Refused, OSError, http.client.HTTPException, ValueError):
                info(f"Could not revoke the short-lived upload grant. Disconnect it at {issuer}.")


if __name__ == "__main__":
    try:
        main()
    except Refused as exc:
        sys.exit(str(exc))
    except (zipfile.BadZipFile, OSError, http.client.HTTPException, ValueError, KeyError, TypeError, AttributeError):
        sys.exit("Check the export and connection. If uploading began, check Creator studio before retrying.")
