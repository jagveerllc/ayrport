// Play the release bytes from an ephemeral loopback origin, including real browser audio worklets.
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { join } from 'node:path';
import { createReadStream, existsSync } from 'node:fs';
import { createServer } from 'node:http';
import { once } from 'node:events';

const require = createRequire(new URL('../../e2e/package.json', import.meta.url));
const { chromium, expect } = require('@playwright/test');
const files = new Map([
  ['lamp.js', 'text/javascript'],
  ['lamp.pck', 'application/octet-stream'],
  ['lamp.wasm', 'application/wasm'],
  ['lamp.audio.worklet.js', 'text/javascript'],
  ['lamp.audio.position.worklet.js', 'text/javascript'],
]);
const browser = await chromium.launch({
  executablePath: process.env.BROWSER_EXECUTABLE || undefined,
  args: ['--enable-unsafe-swiftshader'],
});
const requested = [];
const errors = [];
const server = createServer((request, response) => {
  if (request.url === '/') {
    response.writeHead(200, {
      'Content-Type': 'text/html',
      'Content-Security-Policy': "default-src 'self' data: blob:; script-src 'self' 'unsafe-inline' 'wasm-unsafe-eval'; style-src 'self' 'unsafe-inline'; connect-src 'self' data: blob:; worker-src 'self' blob:; base-uri 'none'; object-src 'none'; form-action 'none'",
    });
    return createReadStream(new URL('shell.html', import.meta.url)).pipe(response);
  }
  if (request.url === '/favicon.ico') return response.writeHead(204).end();
  const name = request.url.slice(1);
  if (!files.has(name) || !existsSync(join(process.argv[2], name))) {
    errors.push(name);
    return response.writeHead(404).end();
  }
  requested.push(name);
  response.writeHead(200, { 'Content-Type': files.get(name) });
  createReadStream(join(process.argv[2], name)).pipe(response);
});
try {
  server.listen(0, '127.0.0.1');
  await once(server, 'listening');
  const url = 'http://127.0.0.1:' + server.address().port + '/';
  const page = await browser.newPage();
  page.on('pageerror', e => errors.push(e.message));
  // The 4.7.2 Web template can log this diagnostic even on a zero-status exit.
  // Surface it for the resource gate. Fail on any other engine or page error.
  let allocatorTrace = false;
  page.on('console', m => {
    if (m.type() !== 'error') return;
    const message = m.text().trim();
    if (!process.env.STRICT_GODOT_EXIT && message === 'ERROR: Pages in use exist at exit in PagedAllocator: N16WorkerThreadPool5GroupE') {
      allocatorTrace = true;
      console.warn(message);
    } else if (!(allocatorTrace && message === 'at: ~PagedAllocator (./core/templates/paged_allocator.h:170)')) {
      errors.push(message);
    }
    if (message.startsWith('at: ')) allocatorTrace = false;
  });
  await page.goto(url);
  assert.deepEqual(requested, []);
  assert.ok(await page.evaluate(() => !!document.createElement('canvas').getContext('webgl2')), 'Requires WebGL2');
  const start = page.getByRole('button', { name: 'Start' });
  const output = page.locator('output');
  const canvas = page.locator('canvas');
  const marker = await page.evaluate(() => window.marker = Math.random());
  for (let attempt = 1; attempt <= 2; attempt++) {
    const before = Date.now();
    await start.click();
    await expect(output).toHaveText('Waiting for signal', { timeout: 60000 });
    for (const name of ['lamp.js', 'lamp.wasm', 'lamp.pck']) assert.ok(requested.includes(name), name);
    assert.equal(page.frames().length, 1);
    await canvas.click();
    await expect(output).toHaveText('Signal received');
    console.log('Entry', attempt, 'to acknowledged input:', Date.now() - before, 'ms');
    await page.getByRole('button', { name: 'Leave' }).click();
    await expect(output).toHaveText('Exited', { timeout: 10000 });
    await expect(canvas).toHaveCount(0);
    await expect(start).toBeFocused();
    assert.equal(await page.evaluate(() => window.marker), marker);
    assert.deepEqual(errors, []);
  }
} finally {
  server.close();
  await browser.close();
}
