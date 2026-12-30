"""Exercise the static story starter locally, with no signed-in session or network access."""

import os
from functools import partial
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from threading import Thread
from time import perf_counter

from playwright.sync_api import expect, sync_playwright


def trial(browser, url, phone):
    width, height = (390, 844) if phone else (1366, 768)
    context = browser.new_context(viewport=dict(width=width, height=height), has_touch=phone,
                                  is_mobile=phone, color_scheme="light" if phone else "dark")
    page = context.new_page()
    errors = []
    page.on("pageerror", lambda error: errors.append(str(error)))
    page.route("**/*", lambda route: route.continue_() if route.request.url.startswith(url)
               and route.request.method == "GET" else route.abort())

    def press(name):
        button = page.get_by_role("button", name=name, exact=True)
        button.tap() if phone else button.click()
        assert page.evaluate("document.documentElement.scrollWidth <= innerWidth")

    page.goto(url)
    assert page.evaluate("sessionStorage.length") == 0
    start = perf_counter()
    press("Use this story")
    words = page.get_by_label("Scene text")
    text = "A bell rang.\n\n<img src=x onerror=alert()>"
    words.fill(text)
    press("Preview story")
    expect(page.locator("#passage")).to_have_text(text)
    assert page.locator("#passage img").count() == 0
    elapsed = perf_counter() - start
    press("Signal the boat")
    expect(page.get_by_role("heading", name="Rescue")).to_be_visible()
    press("Read again")
    press("Wait for dawn")
    expect(page.get_by_role("heading", name="Morning")).to_be_visible()
    press("Return to editor")
    expect(words).to_be_focused()
    page.reload()
    press("Continue editing")
    expect(words).to_have_value(text)
    page.get_by_label("Scene", exact=True).select_option(index=2)
    words.fill(" ")
    expect(page.locator("#preview")).to_be_disabled()
    words.fill("A gull landed.")
    press("Back to studio")
    page.reload()
    press("Continue editing")
    expect(words).to_have_value("A gull landed.")
    press("Preview story")
    press("Wait for dawn")
    expect(page.locator("#passage")).to_have_text("A gull landed.")
    press("Return to editor")
    expect(words).to_have_value("A gull landed.")
    page.add_init_script("Object.defineProperty(window, 'sessionStorage', {get(){throw Error()}})")
    page.reload()
    press("Use this story")
    words.fill("Still editable")
    expect(page.get_by_role("status")).to_contain_text("Unable to save")
    press("Preview story")
    expect(page.locator("#passage")).to_have_text("Still editable")
    assert not errors, errors
    print(f"{width}×{height} automated edit to preview {elapsed:.2f}s, branches and reopen passed")
    context.close()


if __name__ == "__main__":
    handler = partial(SimpleHTTPRequestHandler, directory=Path(__file__).parent)
    with ThreadingHTTPServer(("127.0.0.1", 0), handler) as server, sync_playwright() as playwright:
        Thread(target=server.serve_forever, daemon=True).start()
        browser = playwright.chromium.launch(executable_path=os.getenv("CHROMIUM"))
        print("Chromium", browser.version)
        for mobile in (False, True):
            trial(browser, f"http://127.0.0.1:{server.server_port}/", mobile)
        browser.close()
        server.shutdown()
