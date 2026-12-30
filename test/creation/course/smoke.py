"""Exercise the real renderer and input paths in headless Chromium."""
import functools
import http.server
import pathlib
import secrets
import shutil
import threading

from playwright.sync_api import sync_playwright, expect


class StaticFiles(http.server.SimpleHTTPRequestHandler):
    def log_message(self, *args):
        pass


def serve():
    handler = functools.partial(StaticFiles, directory=pathlib.Path(__file__).parent)
    server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), handler)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    return f"http://127.0.0.1:{server.server_port}"


def smoke():
    with sync_playwright() as tools:
        browser = tools.chromium.launch(executable_path=shutil.which("chromium"))
        page = browser.new_page(viewport={"width": 390, "height": 844}, has_touch=True)
        errors = []
        page.on("pageerror", lambda error: errors.append(error))
        host, course = serve(), serve()
        nonce = secrets.token_hex(16)
        page.goto(host + "/README.md")
        page.evaluate("""([origin, nonce]) => {
            const frame = document.createElement('iframe')
            frame.width = 390
            frame.height = 844
            frame.sandbox = 'allow-scripts allow-same-origin'
            frame.src = origin + '/#' + nonce
            document.body.style.margin = 0
            frame.style.border = 0
            document.body.replaceChildren(frame)
            window.addEventListener('message', e => {
                if (e.origin === origin && e.source === frame.contentWindow &&
                    e.data.nonce === nonce && e.data.event === 'finish' &&
                    typeof e.data.won === 'boolean') window.finished = e.data.won
            })
        }""", [course, nonce])
        game = page.frame_locator("iframe")
        game.locator("#go").tap()
        # Aim for the first three diamonds, then keep left through the split.
        progress = game.locator("progress")

        def wait_until(metres):
            expect(progress).to_have_js_property("max", 420)
            page.frames[1].wait_for_function(
                "m => document.querySelector('progress').value >= m", arg=metres)

        wait_until(36)
        game.locator("canvas").tap(position={"x": 281, "y": 545})
        wait_until(94)
        game.locator("canvas").tap(position={"x": 109, "y": 545})
        expect(game.locator("h1")).to_have_text("Pass cleared", timeout=45000)
        expect(game.locator("#hint")).to_contain_text("Shortcut")
        expect(game.locator("#metrics")).to_contain_text("2 touches")
        page.wait_for_function("window.finished === true")
        print(game.locator("#hint").inner_text(), game.locator("#metrics").inner_text())
        game.locator("#go").tap()
        assert 223 < progress.evaluate("el => el.value") < 300
        game.locator("#pause").tap()
        game.locator("#reset").tap()
        assert progress.evaluate("el => el.value") < 40
        expect(game.locator("#score")).to_have_text("◆ 0 / 6")
        page.goto(course)
        page.set_viewport_size({"width": 1024, "height": 640})
        page.locator("#go").click()
        page.keyboard.down("ArrowRight")
        page.wait_for_function("parseFloat(document.querySelector('i').style.left)>75")
        page.keyboard.up("ArrowRight")
        page.keyboard.press("Escape")
        expect(page.locator("h1")).to_have_text("Paused")
        assert not errors, errors
        browser.close()
        print("Touch, restart, checkpoint, isolated finish message and keyboard passed")


if __name__ == "__main__":
    smoke()
