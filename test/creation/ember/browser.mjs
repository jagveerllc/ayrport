// Real Chromium input and WebGL. Drive the presentation clock in fixed increments
// so replay assertions don't depend on the test machine's GPU or frame rate.
import { createRequire } from "node:module";
import { fileURLToPath } from "node:url";
import { readFileSync } from "node:fs";
import assert from "node:assert/strict";
import {
  starter,
  challenge,
} from "../../../spa/ayrport/src/app/features/game-designer/ember.ts";

const { chromium } = createRequire(
  new URL("../../e2e/package.json", import.meta.url),
)("playwright");
const replay = JSON.parse(
  readFileSync(
    new URL("../../../sdk/ember/winning-replay.json", import.meta.url),
  ),
);
const runtime = fileURLToPath(
  new URL(
    "../../../spa/ayrport/public/studio-kit/v1/ember.js",
    import.meta.url,
  ),
);
const browser = await chromium.launch({
  executablePath: process.env.BROWSER_EXECUTABLE,
  args: ["--enable-unsafe-swiftshader"],
});
try {
  const page = await browser.newPage({
    viewport: { width: 390, height: 844 },
    hasTouch: true,
  });
  const errors = [];
  page.on("pageerror", (e) => errors.push(e.message));
  await page.setContent(
    "<style>*{margin:0}canvas{width:100vw;height:100vh;object-fit:contain}</style><canvas></canvas>",
  );
  await page.addScriptTag({ path: runtime });
  await page.evaluate((p) => {
    const canvas = document.querySelector("canvas");
    const context = HTMLCanvasElement.prototype.getContext;
    HTMLCanvasElement.prototype.getContext = function (...args) {
      const result = context.apply(this, args);
      if (args[0] === "webgl") {
        window.gl = result;
        window.loss = result?.getExtension("WEBGL_lose_context");
      }
      return result;
    };
    let nextId = 0,
      time = 0;
    const pending = new Map();
    window.requestAnimationFrame = (fn) => {
      pending.set(++nextId, fn);
      return nextId;
    };
    window.cancelAnimationFrame = (id) => pending.delete(id);
    window.advance = (ticks) => {
      do {
        const count = Math.min(ticks, 6);
        time += (count * 1000) / 60;
        const callbacks = Array.from(pending.values());
        pending.clear();
        callbacks.forEach((fn) => fn(time));
        ticks -= count;
      } while (ticks > 0);
    };
    window.mount = (detail) => {
      window.kit?.dispose();
      window.results = [];
      window.kit = startKit(canvas, p, {
        detail,
        challenge: true,
        paused: true,
        get progress() {
          throw Error("demo read progress");
        },
        get onSave() {
          throw Error("demo wrote progress");
        },
        onFinish: (result) => results.push(result),
      });
      window.kit.pause(false);
      window.advance(0);
    };
    window.isVisible = () => {
      const c = canvas.getContext("2d");
      const pixel = c.getImageData(
        canvas.width / 2,
        canvas.height * 0.62,
        1,
        1,
      ).data;
      return pixel[0] + pixel[1] + pixel[2] > 0;
    };
    window.isIdle = () => pending.size === 0;
  }, challenge(starter()));

  const advance = (t) => page.evaluate((t) => window.advance(t), t);
  const win = async () => {
    assert.deepEqual(await page.evaluate(() => results), [
      { won: true, score: replay.gamelet.score },
    ]);
    assert.equal(await page.evaluate(() => isIdle()), true);
  };
  for (const detail of ["high", "low"]) {
    await page.evaluate((q) => window.mount(q), detail);
    if (detail === "high")
      assert.equal(
        await page.evaluate(() => !!window.loss),
        true,
        "WebGL unavailable",
      );
    await page.keyboard.down("ArrowLeft");
    await page.evaluate(() => {
      kit.pause(true);
      advance(1200);
      kit.pause(false);
      advance(0);
    });
    await page.keyboard.up("ArrowLeft");
    assert.deepEqual(await page.evaluate(() => results), []);
    let tick = 0,
      held = 0;
    const names = ["", "ArrowLeft", "ArrowRight"];
    for (const [when, input] of replay.changes) {
      if (when > replay.gamelet.ticks) break;
      await advance(when - tick - 1);
      tick = when - 1;
      if (held) await page.keyboard.up(names[held]);
      if (input) await page.keyboard.down(names[input]);
      held = input;
      if (detail === "high" && when === 117) {
        await page.evaluate(() => loss.loseContext());
        await page.waitForFunction(() => gl.isContextLost(), null, {
          polling: 20,
        });
      }
      if (detail === "high" && when === 311) {
        assert.equal(await page.evaluate(() => isVisible()), true);
        await page.evaluate(() => loss.restoreContext());
        await page.waitForFunction(() => !gl.isContextLost(), null, {
          polling: 20,
        });
      }
    }
    await advance(replay.gamelet.ticks - tick + 2);
    await win();
  }
  // Cover loss and retry with real touch input through a letterboxed canvas.
  const session = await page.context().newCDPSession(page);
  const press = async (x) =>
    session.send("Input.dispatchTouchEvent", {
      type: x === null ? "touchEnd" : "touchStart",
      touchPoints: x === null ? [] : [{ x: (x * 390) / 960, y: 450 }],
    });
  const restart = () =>
    page.evaluate(() => {
      window.results = [];
      kit.restart();
      advance(0);
    });
  await restart();
  await press(110);
  await advance(900);
  await press(null);
  assert.equal(await page.evaluate(() => results[0]?.won), false);
  await restart();
  let tick = 0;
  for (const [start, x] of [
    [105, 592],
    [311, 312],
    [463, 576],
  ]) {
    await advance(start - tick - 1);
    await press(x);
    await advance(42);
    await press(null);
    tick = start + 41;
  }
  await advance(700 - tick);
  await win();
  await page.evaluate(() => {
    kit.dispose();
    kit.restart();
    advance(100);
  });
  assert.equal(await page.evaluate(() => isIdle()), true);
  assert.deepEqual(errors, []);
  console.log(
    "Ember demo passed both renderers, WebGL recovery, keyboard, touch retry and disposal.",
  );
} finally {
  await browser.close();
}
