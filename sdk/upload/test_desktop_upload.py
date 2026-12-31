"""Exercise the downloaded helper with real loopback callbacks and no external services."""

import base64
import hashlib
import http.client
import importlib.util
import io
import json
import os
import stat
import sys
import tempfile
import threading
import unittest
import urllib.request
import zipfile
from contextlib import redirect_stderr, redirect_stdout
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from unittest.mock import patch
from urllib.parse import parse_qs, urlencode, urlsplit

SCRIPT = Path(__file__).resolve().parents[2] / "spa/ayrport/public/ayrport-desktop-upload.py"
spec = importlib.util.spec_from_file_location("desktop_upload", SCRIPT)
uploader = importlib.util.module_from_spec(spec)
spec.loader.exec_module(uploader)

APP = "https://app.example.org"
ISSUER = "https://account.example.org"
OAUTH = ISSUER + "/api/oauth/"
GAME = "c62c3042-a8f4-47fa-8d7b-06b86cf62541"
UPLOAD = "1c7f10cb-1db1-4bd6-ae4b-a8399eae144c"
RELEASE = "4023d20f-4dc8-4e7c-ad32-c0d30de2dd5e"
UPLOAD_URL = f"{APP}/mcp/games/{GAME}/uploads"
CODE = "C" * 43
TOKEN = "jgmcp_" + "T" * 43


MANIFEST = '{"schemaVersion":3,"runtime":"web","entrypoint":"index.html","action":"play","categories":["game"]}'


class DesktopUploadTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.build = Path(folder.name) / "dist"
        self.build.mkdir()
        (self.build / "ayrport-game.json").write_text(MANIFEST)
        (self.build / "index.html").write_bytes(b"original")
        self.out, self.err = io.StringIO(), io.StringIO()

    def cli(self, *args):
        with patch.object(sys, "argv", [str(SCRIPT), *map(str, args)]), \
                redirect_stdout(self.out), redirect_stderr(self.err):
            uploader.main()

    def test_offline_preflight_takes_no_credentials(self):
        (self.build / "images").mkdir()
        (self.build / "images/icon.png").write_bytes(b"content")
        (self.build / ".DS_Store").touch()
        with patch.object(uploader, "request", side_effect=AssertionError("unexpected network request")):
            self.cli("--check", self.build)
        result = json.loads(self.out.getvalue())
        self.assertEqual((result["files"], result["bytes"]), (3, 15 + len(MANIFEST)))
        self.assertGreater(result["archiveBytes"], 0)

    def test_misnamed_story_manifest_is_not_silently_skipped(self):
        package = io.BytesIO()
        with zipfile.ZipFile(package, "w") as archive:
            archive.writestr("dist/index.html", "story")
            archive.writestr("dist/Ayrport-Game.json", "{}")
        with self.assertRaises(uploader.Refused):
            uploader.inspect(package)

    def test_package_contract_cases_match_the_processor(self):
        fixture = SCRIPT.parents[3] / "test/fixtures/package-validation.json"
        manifest = MANIFEST
        cases = json.loads(fixture.read_text())
        for bad in ("{", "[]" + " " * 32768, '{"schemaVersion":3,"entrypoint":"index.html"}'):
            cases.append(dict(name="invalid", valid=False, extraFiles=[], manifest=bad))
        for case in cases:
            with self.subTest(case=case["name"]):
                package = io.BytesIO()
                with zipfile.ZipFile(package, "w") as archive:
                    archive.writestr("dist/index.html", "game")
                    archive.writestr("dist/ayrport-game.json", case.get("manifest", manifest))
                    for path in case["extraFiles"]:
                        archive.writestr("dist/" + path, "x")
                if case["valid"]:
                    uploader.inspect(package)
                else:
                    with self.assertRaises(uploader.Refused):
                        uploader.inspect(package)

    def test_gamelet_preflight_boundaries(self):
        entry = dict(slug="a" * 64, title="x" * 80, objective="y" * 200,
                     durationSeconds=5, mode="challenge")
        def check_previews(previews):
            uploader.check_artifact(dict(json.loads(MANIFEST), previews=previews),
                                    {"previews/" + p["slug"] + "/index.html" for p in previews})
        check_previews([entry])
        entries = [dict(entry, slug=f"route-{i}") for i in range(21)]
        check_previews(entries[:20])
        with self.assertRaises(uploader.Refused):
            check_previews(entries)
        for key, bad in (("slug", "a" * 65), ("title", "a" * 81), ("objective", "x" * 201),
                         ("durationSeconds", True), ("durationSeconds", 121),
                         ("achievementId", "z" * 33), ("achievementId", None)):
            with self.subTest(key=key), self.assertRaises(uploader.Refused):
                check_previews([dict(entry, **{key: bad})])

    def test_a_preview_shares_only_files_the_release_has_and_its_folder_lacks(self):
        def check(shared, *own):
            manifest = dict(json.loads(MANIFEST), previews=[dict(slug="run", mode="challenge", title="Run",
                                                                 objective="Finish", durationSeconds=10, shared=shared)])
            uploader.check_artifact(manifest, {"index.html", "ayrport-game.json", "index.js", "data/index.pck",
                                               "previews/run/index.html", *own})
        check(["index.js", "data/index.pck"])
        for shared in ([], "index.js", None, ["index.js", "index.js"], [1], ["missing.js"], ["Index.js"], ["*.js"],
                       ["index.html"], ["ayrport-game.json"], ["previews/run/index.html"], ["index.js"] * 101):
            with self.subTest(shared=shared), self.assertRaises(uploader.Refused):
                check(shared)
        with self.assertRaises(uploader.Refused):
            check(["index.js"], "previews/run/Index.js")

    def test_bad_args_do_not_attempt_authorization(self):
        with patch.object(uploader, "sign_in", side_effect=AssertionError("unexpected login")):
            for extra in (["--url", "http://app.example.org"], ["--url", APP + "/mcp"],
                          ["--url", "https://user@" + APP[8:]], ["--issuer", "http://account.example.org"],
                          ["--issuer", ISSUER + "/path"], ["--game", "invalid"],
                          ["--version", "two\nlines"], ["--version", "😃" * 21]):
                with self.subTest(extra=extra), self.assertRaises(SystemExit):
                    self.cli(self.build, "--game", GAME, "--url", APP, *extra)

    def test_export_does_not_follow_links_or_include_common_secret_files(self):
        private = self.build.parent / "private"
        private.write_bytes(b"private")
        for name in (".env.local", ".git", "Service-Account.json", "config.p12", "id_rsa", "credentials.json",
                     "game.js.map", "node_modules", "ayrport-upload.py", "ayrport-desktop-upload.py", "symlink",
                     "hardlink"):
            path = self.build / name
            if name == "symlink":
                path.symlink_to(private)
            elif name == "hardlink":
                os.link(private, path)
            else:
                path.touch()
            with self.subTest(name=name), self.assertRaises(uploader.Refused):
                uploader.prepare(self.build, io.BytesIO())
            path.unlink()

    def test_ordinary_asset_names_pass_and_private_ones_need_allow(self):
        for name in ("secret-door.png", "secrets.ogg", "env.hdr", "forest.map", "secret-rooms/level.bin"):
            uploader.check_name(name)
        uploader.check_name("secrets/")
        for name in ("secrets.json", "prod.env", "client_secret", "credentials.txt", "app.js.map", "style.css.map"):
            with self.subTest(name=name), self.assertRaisesRegex(uploader.Refused, "--allow"):
                uploader.check_name(name)
            uploader.check_name(name, [name])
        with self.assertRaises(uploader.Refused):
            uploader.check_name("../secrets.json", ["../secrets.json", ".."])

    def test_size_and_file_limits_apply_before_consent(self):
        for key in ("MAX_ZIP", "MAX_FILES", "MAX_BYTES"):
            with self.subTest(limit=key), patch.object(uploader, key, 0), self.assertRaises(uploader.Refused):
                uploader.prepare(self.build, io.BytesIO())

    def test_wrapped_zip_passes_unchanged(self):
        source = self.build.parent / "game.zip"
        with zipfile.ZipFile(source, "w") as archive:
            archive.writestr("output/", b"")
            archive.writestr("output/game/index.html", b"ok")
            archive.writestr("output/game/ayrport-game.json", MANIFEST)
        data = io.BytesIO()
        self.assertEqual(uploader.prepare(source, data)["files"], 2)
        self.assertEqual(data.read(), source.read_bytes())

    def test_finder_metadata_does_not_change_the_game_root_but_still_counts(self):
        source = self.build.parent / "export.zip"
        with zipfile.ZipFile(source, "w") as archive:
            archive.writestr("build/index.html", b"game")
            archive.writestr("build/ayrport-game.json", MANIFEST)
            archive.writestr("__MACOSX/", b"")
            archive.writestr("__MACOSX/build/._index.html", b"metadata")
        data = io.BytesIO()
        report = uploader.prepare(source, data)
        self.assertEqual((report["files"], report["bytes"]), (3, 12 + len(MANIFEST)))
        self.assertEqual(data.read(), source.read_bytes())
        for setting, limit in (("MAX_FILES", 1), ("MAX_BYTES", 11)):
            with self.subTest(setting=setting), patch.object(uploader, setting, limit):
                with self.assertRaises(uploader.Refused):
                    uploader.prepare(source, io.BytesIO())

    def test_finder_exception_preserves_path_and_private_file_checks(self):
        link = zipfile.ZipInfo("__MACOSX/._image")
        link.external_attr = (stat.S_IFLNK | 0o777) << 16
        for entry in (link, "__MACOSX/../index.html", "__MACOSX/._.env", "__MACOSX/._credentials.json",
                      "__MACOSX/._private.pem", "build/__MACOSX/data", "__macosx/game.txt"):
            data = io.BytesIO()
            with zipfile.ZipFile(data, "w") as archive:
                archive.writestr("build/index.html", b"game")
                archive.writestr("build/ayrport-game.json", MANIFEST)
                archive.writestr(entry, b"x")
            with self.subTest(entry=entry), self.assertRaises(uploader.Refused):
                uploader.inspect(data)

    def test_invalid_or_unsafe_zip_is_rejected(self):
        link = zipfile.ZipInfo("asset")
        link.external_attr = (stat.S_IFLNK | 0o777) << 16
        for entries in (["sub/index.html", "sibling/"], ["Index.html"], ["assets/data"],
                        ["index.html", link], ["index.html", "../outside"], ["index.html", "/abs"],
                        ["index.html", "a\\b.js"], ["index.html", "creds.json"], ["index.html", "INDEX.html"],
                        ["index.html", "a", "a/b"], ["dist/index.html", "dist/release-inventory.json"]):
            data = io.BytesIO()
            with zipfile.ZipFile(data, "w") as archive:
                for entry in entries:
                    archive.writestr(entry, b"content")
            with self.subTest(entries=entries), self.assertRaises(uploader.Refused):
                uploader.inspect(data)

    def test_never_follows_a_redirect_with_bearer_or_build(self):
        calls = []

        class Redirect(BaseHTTPRequestHandler):
            def log_message(self, *args):
                pass

            def do_GET(self):
                calls.append(self.path)
                self.send_response(302)
                self.send_header("Location", "/unexpected")
                self.end_headers()

            do_POST = do_GET

        with ThreadingHTTPServer(("127.0.0.1", 0), Redirect) as server, patch.dict(os.environ, {"no_proxy": "*"}):
            threading.Thread(target=server.serve_forever, args=(0.1,), daemon=True).start()
            url = f"http://127.0.0.1:{server.server_port}"
            try:
                with self.assertRaisesRegex(uploader.Refused, "302"):
                    uploader.request(url + "/status", token=TOKEN)
                with self.assertRaisesRegex(uploader.Refused, "302"):
                    uploader.request(url + "/build", io.BytesIO(b"zip"), token=TOKEN, size=3)
                self.assertEqual(calls, ["/status", "/build"])
            finally:
                server.shutdown()

    def browser(self, start):
        address = urlsplit(start)
        self.assertEqual((address.scheme, address.hostname), ("http", "127.0.0.1"))
        self.assertEqual(self.redirect, [start + "callback"])
        conn = http.client.HTTPConnection(address.hostname, address.port, timeout=5)
        self.addCleanup(conn.close)

        def visit(path, status):
            conn.request("GET", path)
            response = conn.getresponse()
            self.assertEqual(response.status, status)
            self.assertNotIn(CODE.encode(), response.read())
            return response.getheader("Location")

        location = visit("/", 302)
        self.assertEqual(location.split("?")[0], OAUTH + "authorize")
        query = parse_qs(urlsplit(location).query)
        self.assertEqual(query["redirect_uri"], self.redirect)
        self.assertEqual(query["resource"], [APP + "/mcp"])
        self.assertEqual(query["scope"], ["ayrport.read ayrport.write"])
        self.assertEqual(query["code_challenge_method"], ["S256"])
        self.challenge = query["code_challenge"]
        params = dict(state=query["state"][0], iss=ISSUER)
        if self.scenario == "cancel":
            visit("/callback?" + urlencode(params, doseq=True) + "&error=access_denied", 200)
            return
        params["code"] = CODE
        visit("/callback?" + urlencode(params | {"iss": APP}), 400)
        visit("/callback?" + urlencode(params | {"state": "wrong"}), 400)
        visit("/callback?" + urlencode(params) + "&state=duplicate", 400)
        visit("/different?" + urlencode(params), 404)
        (self.build / "ayrport-game.json").write_text(MANIFEST)
        (self.build / "index.html").write_bytes(b"changed after authorization started")
        visit("/callback?" + urlencode(params), 200)

    def exchange(self, req, timeout):
        url, data = req.full_url, req.data
        self.calls.append(url)
        self.assertNotIn(TOKEN, url)
        self.assertNotIn(CODE, url)
        auth = "Bearer " + TOKEN if url.startswith(UPLOAD_URL) else None
        self.assertEqual(req.get_header("Authorization"), auth)
        status = 200
        if url == APP + "/.well-known/oauth-protected-resource/mcp":
            value = dict(resource=APP + "/mcp", authorization_servers=[ISSUER])
            if self.scenario == "wrong issuer":
                value["authorization_servers"] = ["https://other.example"]
            if self.scenario == "insecure issuer":
                value["authorization_servers"] = ["http://account.example.org"]
            if self.scenario == "two issuers":
                value["authorization_servers"] = [ISSUER, "https://other.example"]
        elif url == ISSUER + "/.well-known/oauth-authorization-server":
            value = dict(issuer=ISSUER, authorization_endpoint=OAUTH + "authorize",
                         registration_endpoint=OAUTH + "register", token_endpoint=OAUTH + "token",
                         revocation_endpoint=OAUTH + "revoke", code_challenge_methods_supported=["S256"],
                         authorization_response_iss_parameter_supported=True)
            if self.scenario == "wrong token endpoint":
                value["token_endpoint"] = "https://other.example/token"
        elif url == OAUTH + "register":
            body, status = json.loads(data), 201
            self.assertEqual(body["token_endpoint_auth_method"], "none")
            self.assertEqual(body["grant_types"], ["authorization_code"])
            self.redirect = body["redirect_uris"]
            value = dict(client_id="desktop", token_endpoint_auth_method="none", redirect_uris=self.redirect)
        elif url == OAUTH + "token":
            form = parse_qs(data.decode())
            self.assertEqual(form["code"], [CODE])
            self.assertEqual(form["redirect_uri"], self.redirect)
            self.assertEqual(form["resource"], [APP + "/mcp"])
            digest = hashlib.sha256(form["code_verifier"][0].encode()).digest()
            self.assertEqual(self.challenge, [base64.urlsafe_b64encode(digest).decode().rstrip("=")])
            scopes = "ayrport.read" if self.scenario == "read only" else "ayrport.write ayrport.read"
            value = dict(access_token=TOKEN, token_type="Bearer", scope=scopes)
        elif url == UPLOAD_URL + "?version=1.0+rc":
            status = 202
            archive = data.read()
            self.assertEqual(req.get_header("Content-type"), "application/zip")
            self.assertEqual(req.get_header("Content-length"), str(len(archive)))
            with zipfile.ZipFile(io.BytesIO(archive)) as package:
                self.assertEqual(package.read("index.html"), b"original")
            if self.scenario == "lost reply":
                raise OSError("connection lost")
            value = dict(id=UPLOAD, status="Pending", gameId=GAME)
        elif url == UPLOAD_URL + "/" + UPLOAD:
            value = dict(id=UPLOAD, status="Ready", gameId=GAME, releaseId=RELEASE)
            if self.scenario == "invalid build":
                value.update(status="Failed", errorCode="package-invalid-manifest", detail="Correct the manifest.")
            if self.scenario == "unexpected game":
                value.update(gameId=RELEASE)
        elif url == OAUTH + "revoke":
            self.assertEqual(parse_qs(data.decode()), {"client_id": ["desktop"], "token": [TOKEN]})
            value = None
        else:
            self.fail("unexpected endpoint")
        response = io.BytesIO(json.dumps(value).encode() if value else b"")
        response.status = status
        return response

    def execute(self, scenario):
        self.scenario, self.calls = scenario, []
        (self.build / "ayrport-game.json").write_text(MANIFEST)
        (self.build / "index.html").write_bytes(b"original")
        with patch.object(urllib.request.OpenerDirector, "open", side_effect=self.exchange), \
                patch.object(uploader.webbrowser, "open", side_effect=self.browser), patch.object(uploader.time, "sleep"):
            # Without --issuer the uploader signs in where the app's metadata says; with it, only there.
            expected = ["--issuer", ISSUER] if self.scenario == "wrong issuer" else []
            self.cli("--url", APP, "--game", GAME, "--version", "1.0 rc", *expected, self.build)

    def test_upload_polls_only_the_returned_id_and_revokes_the_grant(self):
        self.execute("success")
        self.assertEqual(self.calls[-2:], [UPLOAD_URL + "/" + UPLOAD, OAUTH + "revoke"])
        self.assertEqual(json.loads(self.out.getvalue()), dict(gameId=GAME, uploadId=UPLOAD, releaseId=RELEASE,
                                                                status="Ready"))
        for secret in (TOKEN, CODE):
            self.assertNotIn(secret, self.out.getvalue() + self.err.getvalue())

    def test_trust_failures_and_canceled_login_cannot_upload(self):
        for scenario in ("wrong issuer", "insecure issuer", "two issuers", "wrong token endpoint", "cancel"):
            with self.subTest(scenario=scenario), self.assertRaises(uploader.Refused):
                self.execute(scenario)
            self.assertNotIn(OAUTH + "token", self.calls)
            self.assertFalse(any(url.startswith(UPLOAD_URL) for url in self.calls))

    def test_failed_uploads_never_replay_and_always_revoke(self):
        for scenario, error in (("read only", uploader.Refused), ("unexpected game", uploader.Refused),
                                ("invalid build", uploader.Refused), ("lost reply", OSError)):
            with self.subTest(scenario=scenario), self.assertRaises(error):
                self.execute(scenario)
            self.assertEqual(self.calls[-1], OAUTH + "revoke")
            self.assertEqual(self.calls.count(UPLOAD_URL + "?version=1.0+rc"), int(scenario != "read only"))
            self.assertEqual(self.out.getvalue(), "")


if __name__ == "__main__":
    unittest.main()
