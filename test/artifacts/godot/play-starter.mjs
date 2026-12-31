// Exercise a single-threaded, self-contained export, including its page-local challenge events.
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { join } from 'node:path';
import { createReadStream, existsSync } from 'node:fs';
import { createServer } from 'node:http';
import { once } from 'node:events';

const require = createRequire(new URL('../../e2e/package.json', import.meta.url));
const { chromium } = require('@playwright/test');
const types = {
  html: 'text/html',
  png: 'image/png',
  wasm: 'application/wasm',
  js: 'text/javascript',
  pck: 'application/octet-stream',
};
const server = createServer((request, response) => {
  const path = request.url === '/' ? 'index.html' : request.url.slice(1);
  if (!/^index[.a-z-]+$/.test(path) || !existsSync(join(process.argv[2], path)))
    return response.writeHead(404).end();
  response.writeHead(200, {
    'Content-Type': types[path.split('.').pop()],
    'Content-Security-Policy':
      "default-src 'self' data: blob:; script-src 'self' 'unsafe-inline' 'wasm-unsafe-eval'; style-src 'self' 'unsafe-inline'; connect-src 'self' data: blob:; worker-src 'self' blob:; base-uri 'none'; object-src 'none'; form-action 'none'",
  });
  createReadStream(join(process.argv[2], path)).pipe(response);
});
const browser = await chromium.launch({
  executablePath: process.env.BROWSER_EXECUTABLE || undefined,
  args: ['--enable-unsafe-swiftshader'],
});
try {
  server.listen(0, '127.0.0.1');
  await once(server, 'listening');
  const origin = 'http://127.0.0.1:' + server.address().port;
  const page = await browser.newPage({ viewport: { width: 960, height: 540 }, hasTouch: true });
  const errors = [];
  page.on('pageerror', (e) => errors.push(e.message));
  page.on('console', (m) => {
    if (m.type() === 'error' || m.text().includes('SCRIPT ERROR')) {
      errors.push(m.text());
      console.error(m.text());
    }
  });
  page.on('request', (r) => {
    if (r.url().startsWith('http')) assert.equal(new URL(r.url()).origin, origin);
  });
  await page.addInitScript(() => {
    window.play = { jumps: 0, lit: 0 };
    for (const stage of ['channel', 'delta'])
      window.addEventListener('challenge:' + stage + ':lit', () => window.play.lit++);
    window.addEventListener('challenge:channel:begin', () => (window.play.ready = true));
    window.addEventListener('challenge:delta:begin', () => (window.play.advanced = true));
    window.addEventListener('challenge:delta:complete', () => (window.play.finished = true));
    window.addEventListener('challenge:harbor:begin', () => (window.play.ready = true));
    window.addEventListener('challenge:harbor:jump', () => window.play.jumps++);
  });
  const started = Date.now();
  await page.goto(origin);
  await page.waitForFunction(() => window.play.ready, null, { timeout: 60000 });
  await page.locator('canvas').focus();
  if (process.argv[3] === 'adventure-3d') {
    // Project the real island coordinates through the example's orthographic camera.
    let lit = 0;
    const sail = async (points) => {
      for (const [x, z] of points) {
        const scale = 540 / 9.4;
        await page.touchscreen.tap(480 + x * scale, 270 + z * scale * 13 / Math.hypot(13, 12));
        await page.waitForFunction(count => window.play.lit >= count, ++lit, {timeout: 30000});
      }
    };
    await sail([[-4, -2.2], [0, 1.8], [4.2, -1.6]]);
    await page.waitForFunction(() => window.play.advanced, null, {timeout: 15000});
    await sail([[-4, -1.8], [-1.8, 2.4], [0.5, -2.6], [3.0, 2.2], [5.3, -0.8]]);
    await page.waitForFunction(() => window.play.finished, null, {timeout: 15000});
    console.log('Both 3D charts completed by touch.');
  } else {
    await page.keyboard.press('Space');
    await page.waitForFunction(() => window.play.jumps === 1);
    console.log('Platformer ready and keyboard jump in', Date.now() - started, 'ms');
    await page.waitForTimeout(1600);
    await page.touchscreen.tap(822, 505);
    await page.waitForFunction(() => window.play.jumps === 2);
    console.log('Touch jump acknowledged.');
  }
  assert.deepEqual(errors, []);
} finally {
  await browser.close();
  server.close();
}
