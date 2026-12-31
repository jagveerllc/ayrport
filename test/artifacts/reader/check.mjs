// Run with test/e2e dependencies and its Chromium installation.
import { createRequire } from "node:module";
import { readFile } from "node:fs/promises";
import { execFileSync } from "node:child_process";
const require = createRequire(
  new URL("../../e2e/package.json", import.meta.url),
);
const { chromium, expect } = require("@playwright/test");
const { AxeBuilder } = require("@axe-core/playwright");
// A local speech fixture exercises the entire playback path without a provider or a recording.
const opening = execFileSync("ffmpeg", [
  "-loglevel", "error", "-f", "lavfi", "-i",
  "flite=text='On the last day of the flood, I found a letter from my sister wedged under the kitchen door.'",
  "-c:a", "libvorbis", "-f", "ogg", "pipe:1",
]);
const browser = await chromium.launch({
  executablePath: process.env.BROWSER_EXECUTABLE || undefined,
});
try {
  for (const blocked of [false, true]) {
    const context = await browser.newContext({
      viewport: blocked
        ? { width: 320, height: 650 }
        : { width: 1366, height: 768 },
    });
    const page = await context.newPage();
    page.setDefaultTimeout(30000);
    const errors = [];
    page.on("pageerror", (e) => errors.push(e.message));
    if (blocked)
      await page.addInitScript(() => {
        Object.defineProperty(window, "localStorage", {
          get() {
            throw new Error("Storage disabled");
          },
        });
      });
    let editText = false;
    await page.route("**/*", async (route) => {
      const url = new URL(route.request().url());
      if (
        url.host !== "player.invalid" ||
        !/^\/(tide-lines|paper-lighthouse)\/[a-z.]+$/.test(url.pathname)
      )
        return route.abort();
      const file = new URL(
        "../../../examples/artifacts" + url.pathname,
        import.meta.url,
      );
      if (file.pathname.endsWith("opening.ogg")) {
        if (blocked) return route.abort();
        return route.fulfill({ body: opening, contentType: "audio/ogg" });
      }
      if (file.pathname.endsWith("reader.js")) {
        const body = (await readFile(file, "utf8")).replace(
          "// post:",
          "post:",
        );
        return route.fulfill({ contentType: "text/javascript", body });
      }
      if (editText && file.pathname.endsWith("index.html")) {
        const body = (await readFile(file, "utf8")).replace(
          "last day",
          "second day",
        );
        return route.fulfill({ contentType: "text/html", body });
      }
      return route.fulfill({ path: file.pathname });
    });
    async function checkLayout() {
      expect(
        await page.evaluate(
          () => document.documentElement.scrollWidth <= innerWidth,
        ),
      ).toBe(true);
      const report = await new AxeBuilder({ page }).analyze();
      expect(
        report.violations.map((v) => [v.id, v.nodes.map((n) => n.target)]),
      ).toEqual([]);
    }
    const story = "https://player.invalid/paper-lighthouse/index.html";
    await page.goto(story);
    await expect(page.locator("audio")).toBeVisible();
    if (!blocked) {
      await page.locator("audio").evaluate((audio) => audio.play());
      await page.waitForFunction(() => document.querySelector("audio").currentTime > 0.15);
      await page.locator("audio").evaluate((audio) => audio.pause());
    }
    await checkLayout();
    editText = true;
    await page.reload();
    await expect(page.locator("audio")).toBeHidden();
    await expect(page.getByRole("status")).toContainText("Text changed");
    await page
      .getByRole("combobox", { name: "Paragraph" })
      .selectOption("folds");
    await expect(page.locator("#folds")).toBeFocused();
    await page.getByText("Climb aboard").click();
    await expect(page.locator("#sail")).toBeFocused();
    await page
      .getByRole("combobox", { name: "Chapter" })
      .selectOption("upstairs");
    await expect(page.locator("#upstairs")).toBeFocused();
    await page.goto("about:blank");
    await page.goto(story);
    await expect(page.locator("p[aria-current]")).toHaveId(
      blocked ? "post" : "upstairs",
    );
    const poem = "https://player.invalid/tide-lines/index.html";
    await page.goto(poem);
    await checkLayout();
    await page.getByText("Third", { exact: true }).click();
    await expect(page.locator("#third")).toBeFocused();
    // The page keeps its bookmark on hashchange, which can come after the focus.
    await expect(page.locator("p[data-mark]")).toHaveId("third");
    await page.goto("about:blank");
    await page.goto(poem);
    await expect(page.locator("p[data-mark]")).toHaveId(
      blocked ? "first" : "third",
    );
    expect(errors).toEqual([]);
    await context.close();
  }
} finally {
  await browser.close();
}
