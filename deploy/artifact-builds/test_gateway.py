"""Use a fake build process. These tests never launch containers."""
import http.client
import io
import runpy
import stat
import threading
import unittest
import zipfile
from http.server import ThreadingHTTPServer
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest.mock import patch

gateway = runpy.run_path(str(Path(__file__).with_name("gateway.py")))
pins = {"web-v1": "example.invalid/worker@sha256:" + "b" * 64}
token = "Bearer " + "test" * 10


def package(files, compression=zipfile.ZIP_STORED):
    stream = io.BytesIO()
    with zipfile.ZipFile(stream, "w", compression=compression) as archive:
        for name, body in files:
            archive.writestr(name, body)
    return stream


def input_zip():
    return package([("index.html", b"input")])


def output_zip():
    return package([("index.html", b"built"), ("assets/main.js", b"script")])


class GatewayTests(unittest.TestCase):
    def test_worker_contract(self):
        command = gateway["command"]("web-v1", pins, "/input", "example")
        for flag in ("--network=none", "--runtime=runsc", "--cap-drop=ALL", "--read-only",
                     "--pull=never", "--user=10001:10001", "--pids-limit=128"):
            self.assertIn(flag, command)
        self.assertIn("target=/input,readonly", command[command.index("--mount") + 1])
        self.assertIn(pins["web-v1"], command)
        self.assertNotIn(token, command)
        with self.assertRaises(ValueError):
            gateway["command"]("web-v1", {"web-v1": "image:latest"}, "/input", "example")
        with self.assertRaises(ValueError):
            gateway["command"]("play-v1", pins, "/input", "example")

    def test_only_the_player_has_a_filter_of_its_own(self):
        for recipe in gateway["RECIPES"]:
            options = [option for option in gateway["command"](recipe, {recipe: pins["web-v1"]}, "/input", "example")
                       if option.startswith(("--security-opt", "--privileged", "--cap-add"))]
            filters = [option.removeprefix("--security-opt=seccomp=") for option in options if "seccomp" in option]
            with self.subTest(recipe=recipe):
                self.assertEqual(options[0], "--security-opt=no-new-privileges")
                self.assertEqual(len(options), 1 + len(filters))
                self.assertEqual([Path(file).name for file in filters], ["play-seccomp.json"] if recipe == "play-v1" else [])
                self.assertTrue(all(Path(file).is_absolute() and Path(file).is_file() for file in filters))

    def test_rejects_unsafe_sources_before_writing(self):
        link = zipfile.ZipInfo("link")
        link.external_attr = (stat.S_IFLNK | 0o777) << 16
        for key in ("../file", "/absolute", "dist//a", "Program/../a", "a\\b", ".env", "CON.txt", link):
            with self.subTest(key=key), self.assertRaises((ValueError, gateway["paths"]["Refused"])):
                gateway["inventory"](package([(key, b"a")]))
        for stream in [package([("a", b"a"), ("A", b"a")]),
                       package([("a", b"a"), ("a/b", b"b")]),
                       package([("a", b"compressed")], zipfile.ZIP_DEFLATED)]:
            with self.assertRaises(ValueError):
                gateway["inventory"](stream)

    def test_recheck_output_and_clean_failure(self):
        with TemporaryDirectory() as folder:
            scratch = Path(folder)
            def bad_job(recipe, images, source, output):
                self.assertEqual((source / "index.html").read_bytes(), b"input")
                output.write(package([("../result", b"bad")]).getvalue())
            with self.assertRaises(gateway["paths"]["Refused"]):
                gateway["build"]("web-v1", pins, scratch, input_zip(), io.BytesIO(), bad_job)
            self.assertEqual(list(scratch.iterdir()), [])

            def no_page(recipe, images, source, output):
                output.write(package([("main.js", b"script")]).getvalue())
            with self.assertRaises(ValueError):
                gateway["build"]("web-v1", pins, scratch, input_zip(), io.BytesIO(), no_page)
            self.assertEqual(list(scratch.iterdir()), [])

    def test_a_test_has_a_report_and_no_page(self):
        def played(recipe, images, source, output):
            self.assertEqual((source / "work/index.html").read_bytes(), b"work")
            output.write(package([("report.json", b"{}")]).getvalue())
        with TemporaryDirectory() as folder:
            result = io.BytesIO()
            order = package([("work/index.html", b"work"), ("test.json", b"{}")])
            gateway["build"]("play-v1", pins, Path(folder), order, result, played)
            self.assertEqual(gateway["inventory"](result), {"report.json"})
            with self.assertRaises(ValueError):
                gateway["build"]("play-v1", pins, Path(folder), input_zip(), io.BytesIO(), played)

    def test_authenticated_round_trip(self):
        def fake_job(recipe, images, source, result):
            self.assertEqual(recipe, "web-v1")
            self.assertEqual(images, pins)
            self.assertEqual((source / "index.html").read_bytes(), b"input")
            result.write(output_zip().getvalue())

        def broken(recipe, images, source, result):
            raise gateway["paths"]["Refused"]("main.gd has a mistake.\x1b[31m\r\n Look at it.\n")

        with TemporaryDirectory() as folder, ThreadingHTTPServer(("127.0.0.1", 0), gateway["Handler"]) as server:
            server.pins = pins
            server.scratch = Path(folder)
            server.authorization = token.encode()
            def request(path="/web-v1", auth=token, data=input_zip().getvalue()):
                conn = http.client.HTTPConnection(*server.server_address, timeout=5)
                conn.request("POST", path, body=data,
                             headers={"Authorization": auth, "Content-Type": "application/zip"})
                response = conn.getresponse()
                answer = response.read()
                conn.close()
                return response, answer
            # Replace the worker before any HTTP request. A real daemon is never needed.
            with patch.object(gateway["build"], "__defaults__", (fake_job,)):
                thread = threading.Thread(target=server.serve_forever, daemon=True)
                thread.start()
                try:
                    self.assertEqual(request(auth="wrong")[0].status, 401)
                    self.assertEqual(request("/unknown")[0].status, 404)
                    with gateway["LOCK"]:
                        # The answer comes through also when more is sent than fits on the way.
                        self.assertEqual(request(data=bytes(8 << 20))[0].status, 429)
                    response, body = request()
                    self.assertEqual(response.status, 200)
                    self.assertEqual(response.headers["Content-Type"], "application/zip")
                    self.assertEqual(int(response.headers["Content-Length"]), len(body))
                    self.assertEqual(gateway["inventory"](io.BytesIO(body)), {"index.html", "assets/main.js"})
                    self.assertEqual(list(server.scratch.iterdir()), [])
                    # The gateway takes the next build only when it is done with its answer.
                    with gateway["LOCK"]:
                        pass
                    # What is wrong with a project goes to its maker, as text only.
                    with patch.object(gateway["build"], "__defaults__", (broken,)):
                        response, body = request()
                    self.assertEqual((response.status, response.headers["Content-Type"], body.decode()),
                                     (422, "text/plain; charset=utf-8", "main.gd has a mistake.[31m\nLook at it."))
                finally:
                    server.shutdown()
                    thread.join()


if __name__ == "__main__":
    unittest.main()
