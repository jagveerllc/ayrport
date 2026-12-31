// SPDX-License-Identifier: Apache-2.0
// Run from the Ayrport root after installing the test/e2e Playwright dependencies.
// node --test sdk/stories/test/browser.test.mjs
import assert from 'node:assert/strict';
import { once } from 'node:events';
import { execFileSync, spawn } from 'node:child_process';
import { mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync } from 'node:fs';
import { createRequire } from 'node:module';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { createInterface } from 'node:readline';
import { after, before, test } from 'node:test';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('../../../', import.meta.url));
const e2e = createRequire(new URL('../../../test/e2e/package.json', import.meta.url));
const { chromium, expect } = e2e('@playwright/test');
const story = JSON.parse(readFileSync(join(root, 'examples/web-story/story.json'), 'utf8'));
const phone = { width: 390, height: 844 };
const compact = { width: 568, height: 320 };
const desktop = { width: 1366, height: 768 };
const snapshots = process.env.STORY_SCREENSHOTS;
const key = 'ayrport.story.v1.' + story.id;
const temp = mkdtempSync(join(tmpdir(), 'ayrport-story-'));
const html = join(temp, 'offline.html');
const zip = join(temp, 'pilot.zip');
const release = join(temp, 'release');

let browser, server, url;
before(async () => {
  const cli = 'sdk/stories/story.py';
  const example = 'examples/web-story';
  for (const [command, output] of [['pack', zip], ['standalone', html]]) {
    execFileSync('python3', [cli, command, example, '--out', output], { cwd: root });
  }
  execFileSync('python3', ['-m', 'zipfile', '-e', zip, release]);
  server = spawn('python3', [cli, 'preview', example, '--port', '0'], {
    cwd: root, stdio: ['ignore', 'pipe', 'inherit'],
  });
  const lines = createInterface({ input: server.stdout });
  const [address] = await once(lines, 'line', { signal: AbortSignal.timeout(15000) });
  url = new URL(address).origin;
  assert.match(url, /^http:\/\/127\.0\.0\.1:\d+$/);
  browser = await chromium.launch({ executablePath: process.env.BROWSER_EXECUTABLE });
  if (snapshots) mkdirSync(snapshots, { recursive: true });
});

after(async () => {
  server?.kill();
  await browser?.close();
  rmSync(temp, { recursive: true, force: true });
});

async function client(t, viewport = phone, reducedMotion = 'no-preference') {
  const mobile = viewport.width < 1000;
  const context = await browser.newContext({
    viewport, reducedMotion, hasTouch: mobile, isMobile: mobile, serviceWorkers: 'block',
  });
  const page = await context.newPage();
  const errors = [];
  page.setDefaultTimeout(6000);
  page.on('pageerror', (e) => errors.push(e.message));
  page.on('response', (r) => {
    if (r.status() >= 400) errors.push(r.status() + ' ' + r.url());
  });
  page.on('console', (message) => {
    if (message.type() === 'error') errors.push(message.text().slice(0, 240));
  });
  await context.route('**/*', route => {
    const request = new URL(route.request().url());
    if (request.origin === url) return route.continue();
    errors.push('Unexpected request to ' + request.origin);
    return route.abort();
  });
  t.after(async () => {
    await context.close();
    assert.deepEqual(errors, []);
  });
  return page;
}

async function scene(frame, id) {
  await expect(frame.locator('#reader')).toHaveAttribute('data-scene', id);
  const { text, description } = story.scenes.find(s => s.id === id);
  await expect(frame.locator('#passage p')).toHaveText(text);
  await expect(frame.locator('#art')).toHaveAccessibleName(description);
  await expect(frame.locator('#art [data-mounted] img')).toBeVisible();
}

async function snapshot(page, name) {
  if (!snapshots) return;
  // Capture the settled page, after the artwork and tap highlights fade in/out.
  await Promise.all(page.frames().map(frame => frame.evaluate(async () => {
    await document.fonts.ready;
    await Promise.allSettled(document.getAnimations().filter(a =>
      Number.isFinite(a.effect?.getComputedTiming().endTime)).map(a => a.finished));
  })));
  await page.waitForTimeout(220); // Chromium draws the last touch highlight outside the DOM.
  await page.screenshot({ path: join(snapshots, name + '.png') });
}

const bookmark = page => page.evaluate(key => localStorage.getItem(key), key);

async function checkLayout(page) {
  // Cropped backgrounds are allowed. Controls must be usable, including in short landscape.
  const issues = await page.evaluate(async () => {
    await document.fonts.ready;
    const issues = [];
    if (document.documentElement.scrollWidth > innerWidth + 1) issues.push('Horizontal overflow');
    for (const control of document.querySelectorAll('button:enabled')) {
      if (!control.checkVisibility({ visibilityProperty: true, opacityProperty: true })) continue;
      const { x, y, height, width } = control.getBoundingClientRect();
      const label = control.id || control.ariaLabel || control.textContent;
      // Measure the hit target, independent of its transient pressed transform.
      if (control.offsetWidth < 44 || control.offsetHeight < 44) issues.push('Undersized ' + label);
      const middle = document.elementFromPoint(x + width / 2, y + height / 2);
      if (!control.contains(middle)) issues.push('Obscured ' + label);
    }
    return issues;
  });
  assert.deepEqual(issues, []);
}

test('touch, silent reveal and device bookmark across rotation and reload', async t => {
  const page = await client(t);
  await page.goto(url);
  for (const id of ['logbook', 'signal', 'window']) {
    if (id !== 'logbook') await page.locator('#next').tap();
    await scene(page, id);
    await checkLayout(page);
    await snapshot(page, 'mobile-' + id);
  }
  await page.getByRole('button', { name: 'Look closer' }).tap();
  await expect(page.locator('#reader')).toHaveAttribute('data-revealed', 'true');
  await expect(page.getByText(story.scenes[2].interaction.reveal)).toBeVisible();
  await expect.poll(async () => JSON.parse(await bookmark(page))?.data?.revealed).toBe(true);
  await snapshot(page, 'mobile-reveal');
  await page.setViewportSize(compact);
  await checkLayout(page);
  await snapshot(page, 'landscape-window');
  await page.reload();
  await scene(page, 'window');
  await expect(page.locator('#reader')).toHaveAttribute('data-revealed', 'true');
  await page.locator('#next').tap();
  await scene(page, 'postcard');
  await page.setViewportSize(phone);
  await checkLayout(page);
  await snapshot(page, 'mobile-postcard');
});

test('swiping on the glass reveals the clue without changing the scene', async t => {
  const page = await client(t);
  await page.goto(url);
  await page.locator('#next').tap();
  await scene(page, 'signal');
  await page.locator('#next').tap();
  await scene(page, 'window');
  await expect(page.locator('.wren-glass')).toBeVisible();
  const cdp = await page.context().newCDPSession(page);
  const touch = (type, x) => cdp.send('Input.dispatchTouchEvent', {
    type, touchPoints: x ? [{ x, y: phone.height * 0.35 }] : [],
  });
  await touch('touchStart', 140);
  for (let x = 150; x < 260; x += 10) await touch('touchMove', x);
  await touch('touchEnd');
  await expect(page.locator('#reader')).toHaveAttribute('data-revealed', 'true');
  await scene(page, 'window');
});

test('keyboard and accessible alternative reach the clue with motion reduced', async t => {
  const page = await client(t, desktop, 'reduce');
  await page.goto(url);
  await scene(page, 'logbook');
  await page.addScriptTag({ path: e2e.resolve('axe-core/axe.min.js') });
  async function checkAccessibility() {
    const findings = await page.evaluate(async () => {
      const results = await axe.run({ runOnly: { type: 'tag', values: ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'] } });
      return results.violations.map(v => [v.id, v.nodes.map(n => n.target)]);
    });
    assert.deepEqual(findings, []);
  }
  await checkAccessibility();
  await expect(page.locator('#reader')).toHaveAttribute('data-reduced-motion', 'true');
  await snapshot(page, 'desktop-logbook');
  await page.locator('#settings').focus();
  await page.keyboard.press('Enter');
  await expect(page.locator('#autoplay')).not.toBeChecked();
  await checkAccessibility();
  await page.keyboard.press('Escape');
  await expect(page.locator('#settings')).toBeFocused();
  await expect(page.locator('#reader')).toHaveAttribute('data-paused', 'false');
  await page.keyboard.press('ArrowRight');
  await scene(page, 'signal');
  await checkAccessibility();
  await snapshot(page, 'desktop-signal');
  await page.keyboard.press('ArrowRight');
  await scene(page, 'window');
  await checkAccessibility();
  await page.keyboard.press('ArrowRight');
  await expect(page.locator('#reader')).toHaveAttribute('data-revealed', 'true');
  assert.ok((await page.locator('body').ariaSnapshot()).includes(story.scenes[2].interaction.reveal));
  await snapshot(page, 'desktop-window');
  await page.keyboard.press('ArrowRight');
  await scene(page, 'postcard');
  await snapshot(page, 'desktop-postcard');
  await checkAccessibility();
  await page.keyboard.press('ArrowRight');
  await scene(page, 'logbook');
});

test('large print fits the narrow screen with an independently scrollable passage', async t => {
  const page = await client(t, { width: 320, height: 568 });
  await page.goto(url);
  await scene(page, 'logbook');
  await page.locator('#settings').tap();
  for (let i = 0; i < 7; i++) await page.locator('#larger').tap();
  await expect(page.locator('#size')).toHaveText('200%');
  await snapshot(page, 'mobile-settings');
  await page.getByRole('button', { name: 'Close settings' }).tap();
  await page.locator('#next').tap();
  await scene(page, 'signal');
  await checkLayout(page);
  const passage = page.locator('article');
  await passage.focus();
  await page.keyboard.press('End');
  await expect.poll(() => passage.evaluate(p => p.scrollTop)).toBeGreaterThan(0);
  assert.equal(await page.evaluate(() => scrollY), 0);
  await page.locator('#next').tap();
  await scene(page, 'window');
  await page.locator('#reveal').tap();
  await expect(page.locator('#discovery')).toBeInViewport();
  await page.locator('#next').tap();
  await scene(page, 'postcard');
  await checkLayout(page);
});

test('standalone HTML opens without a server and narration follows user controls', async t => {
  const page = await client(t);
  await page.context().setOffline(true);
  await page.evaluate(() => {
    // The narration element is kept outside the DOM, so listen on the element itself.
    window.played = [];
    window.Audio = class extends Audio {
      constructor(...args) {
        super(...args);
        this.addEventListener('playing', () => window.played.push(this));
      }
    };
  });
  // Blank context with no origin-bound storage and no file URL permissions.
  await page.setContent(readFileSync(html, 'utf8'));
  await scene(page, 'logbook');
  assert.equal(await page.evaluate(() => window.played.length), 0);
  await page.locator('#listen').tap();
  await page.waitForFunction(() => window.played.some(a => a.currentTime > 0 && a.duration > 2));
  await page.locator('#pause').tap();
  await page.waitForFunction(() => window.played.every(a => a.paused));
  await expect(page.locator('#reader')).toHaveAttribute('data-paused', 'true');
  await page.locator('#pause').tap();
  for (const id of ['signal', 'window', 'postcard']) {
    const events = await page.evaluate(() => window.played.length);
    await page.locator('#next').tap();
    await scene(page, id);
    await page.waitForFunction(count => window.played.length > count &&
      window.played.at(-1).currentTime > 0 && window.played.at(-1).duration > 2, events);
    if (id === 'window') await page.locator('#reveal').tap();
  }
});

test('preview, replay and Continue preserve an existing reading position', async t => {
  const page = await client(t);
  await page.goto(url);
  await scene(page, 'logbook');
  await page.locator('#next').tap();
  await expect.poll(async () => JSON.parse(await bookmark(page))?.data?.sceneId).toBe('signal');
  await page.goto(url + '/bridge/preview.html?excerpt=blue-window');
  const previous = await bookmark(page);
  const excerpt = page.frameLocator('iframe');
  await scene(excerpt, 'signal');
  await snapshot(page, 'sample-start');
  await excerpt.locator('#next').tap();
  await scene(excerpt, 'window');
  await excerpt.locator('#reveal').tap();
  await excerpt.locator('#next').tap();
  await expect(page.locator('#label')).toHaveText('End of excerpt');
  await snapshot(page, 'sample-end');
  await page.getByRole('button', { name: /replay/i }).tap();
  await scene(excerpt, 'signal');
  assert.equal(await bookmark(page), previous);
  await page.getByRole('button', { name: /continue reading/i }).tap();
  await expect(page.getByRole('button', { name: 'Resume saved chapter' })).toBeVisible();
  await snapshot(page, 'choose-bookmark');
  await page.getByRole('button', { name: 'Try this scene' }).tap();
  await scene(page, 'postcard');
  assert.equal(await bookmark(page), previous);
  await page.reload();
  await scene(page, 'signal');
  await page.goto(url + '/bridge/preview.html');
  await scene(page.frameLocator('iframe'), 'signal');
  await page.locator('#continue').tap();
  await page.locator('#try').tap();
  await scene(page, 'postcard');
  await page.locator('#adopt').tap();
  await expect.poll(async () => JSON.parse(await bookmark(page))?.data?.sceneId).toBe('postcard');
});

test('a fresh excerpt can pause and continue at the declared route', async t => {
  const page = await client(t, compact);
  await page.goto(url + '/bridge/preview.html');
  const excerpt = page.frameLocator('iframe');
  await scene(excerpt, 'signal');
  await checkLayout(page);
  await snapshot(page, 'sample-landscape');
  await page.getByRole('button', { name: 'Pause' }).tap();
  await expect(excerpt.locator('#reader')).toHaveAttribute('data-paused', 'true');
  await page.getByRole('button', { name: 'Resume' }).tap();
  await expect(excerpt.locator('#reader')).toHaveAttribute('data-paused', 'false');
  assert.equal(await bookmark(page), null);
  await page.locator('#continue').tap();
  await scene(page, 'postcard');
  assert.equal(new URL(page.url()).hash, '');
});

test('a silent excerpt advances and reveals automatically without saving', async t => {
  const page = await client(t, phone, 'reduce');
  await page.clock.install();
  await page.goto(url + '/bridge/preview.html');
  const excerpt = page.frameLocator('iframe');
  await scene(excerpt, 'signal');
  await expect(page.locator('#sound')).toHaveAttribute('data-muted', 'true');
  await page.clock.fastForward(15500);
  await scene(excerpt, 'window');
  await page.clock.fastForward(8000);
  await expect(excerpt.locator('#reader')).toHaveAttribute('data-revealed', 'true');
  await page.clock.fastForward(7500);
  await expect(page.locator('#label')).toHaveText('End of excerpt');
  assert.equal(await bookmark(page), null);
});

test('two readers resolve a bookmark conflict without overwriting the saved scene', async t => {
  const page = await client(t, desktop);
  await page.goto(url);
  await scene(page, 'logbook');
  const other = await page.context().newPage();
  await other.goto(url);
  await scene(other, 'logbook');
  await other.locator('#next').click();
  await scene(other, 'signal');
  await other.locator('#next').click();
  await expect.poll(async () => JSON.parse(await bookmark(page))?.data?.sceneId).toBe('window');
  const saved = await bookmark(page);
  await page.locator('#next').click();
  await expect(page.locator('#conflict')).toBeVisible();
  await page.locator('#remote').click();
  await scene(page, 'window');
  assert.equal(await bookmark(page), saved);
  await other.close();
});

// The actual publication origin is new each launch. Serve the built ZIP on two
// different origins and mock only the outer application's bridge responses.
const app = 'http://app.localhost';
const origins = ['http://first.localhost', 'http://second.localhost'];
const policy = "default-src 'self' data: blob:; script-src 'self' 'unsafe-inline' 'wasm-unsafe-eval'; " +
  "style-src 'self' 'unsafe-inline'; connect-src 'self' blob: data:; frame-src blob: data:; frame-ancestors " + app +
  "; worker-src 'self' blob:; base-uri 'none'; object-src 'none'; form-action 'none'";

function mockHost({ cloud }) {
  let host = null;
  const frame = document.querySelector('iframe');
  window.saved = null;
  window.errors = [];
  window.openReader = origin => {
    host = { origin, nonce: crypto.randomUUID() };
    window.ready = 0;
    frame.src = origin + '/index.html#' + new URLSearchParams({
      ayrport_origin: location.origin, ayrport_nonce: host.nonce,
    });
  };
  addEventListener('message', event => {
    const { source, origin, data } = event;
    if (source !== frame.contentWindow || origin !== host.origin ||
        data.protocol !== 'ayrport.bridge' || data.nonce !== host.nonce || data.version !== 2) return;
    if (data.type === 'lifecycle') {
      if (data.event === 'ready') window.ready++;
      return;
    }
    const { method, payload } = data;
    let result;
    if (method === 'capabilities') {
      result = { canSave: cloud, canAutosaveLocally: !cloud };
    } else if (method === 'loadSave' && payload.slot === 'autosave') {
      result = window.saved;
    } else if (method === 'save' && payload.slot === 'autosave') {
      if (payload.expectedRevision !== (window.saved?.revision ?? null)) window.errors.push('stale revision');
      if (!payload.requestKey) window.errors.push('missing request key');
      result = { revision: crypto.randomUUID(), slot: 'autosave', updatedAt: new Date().toISOString() };
      window.saved = { ...result, data: payload.data };
    } else {
      window.errors.push(method);
    }
    source.postMessage({
      protocol: 'ayrport.bridge', version: 2, type: 'response', id: data.id,
      nonce: host.nonce, ok: true, result,
    }, origin);
  });
}

for (const cloud of [false, true]) {
  test('packaged SDK saves across isolated launches with ' + (cloud ? 'cloud' : 'guest') + ' capability', async t => {
    const page = await client(t, desktop);
    const files = readdirSync(release, { recursive: true });
    await page.route('**/*', route => {
      const { origin, pathname } = new URL(route.request().url());
      if (origin === app) return route.fulfill({
        contentType: 'text/html',
        body: '<iframe style="width:100%;height:90vh" sandbox="allow-scripts allow-same-origin" allow="autoplay"></iframe>',
      });
      const path = pathname.slice(1);
      if (!origins.includes(origin) || !files.includes(path)) return route.fallback();
      return route.fulfill({
        path: join(release, path),
        headers: { 'Content-Security-Policy': policy, 'X-Content-Type-Options': 'nosniff' },
      });
    });
    await page.goto(app);
    await page.evaluate(mockHost, { cloud });
    const reader = page.frameLocator('iframe');
    for (const origin of origins) {
      await page.evaluate(origin => window.openReader(origin), origin);
      await page.waitForFunction(() => window.ready === 1);
      await scene(reader, origin === origins[0] ? 'logbook' : 'signal');
      if (origin === origins[0]) assert.equal(await page.evaluate(() => window.saved), null);
      await reader.locator('#next').click();
      const id = origin === origins[0] ? 'signal' : 'window';
      await expect.poll(() => page.evaluate(() => window.saved?.data.sceneId)).toBe(id);
      assert.deepEqual(await page.evaluate(() => window.errors), []);
    }
  });
}


// Cross-origin simulation of the launch bootstrap. No bridge handles game
// requests on the excerpt frame, even if a stale credential is supplied.
test('isolated excerpt and continuation validate the parent and hold old saves', async t => {
  const page = await client(t, desktop);
  // Distinct origins under a common site as required by cookie delivery.
  const app = 'https://app.example.test';
  const origins = ['https://first.example.test', 'https://second.example.test'];
  const entryPolicy = policy.replace('http://app.localhost', app);
  const files = readdirSync(release, {recursive:true});
  await page.route('**/*', route => {
    const {origin, pathname} = new URL(route.request().url());
    if (origin === app) return route.fulfill({
      contentType:'text/html',
      body:'<iframe style="width:100%;height:90vh" sandbox="allow-scripts allow-same-origin" allow="autoplay"></iframe>',
    });
    if (origins.includes(origin) && pathname === '/bootstrap') return route.fulfill({
      contentType:'text/html',
      body:`<script>
        const args = new URLSearchParams(location.hash.slice(1));
        sessionStorage.setItem('ayrport.bridge.v1.origin',args.get('origin'));
        sessionStorage.setItem('ayrport.bridge.v1.nonce',args.get('nonce'));
        location.replace('/index.html#' + args.get('hash'));
      </script>`,
    });
    const path = pathname.slice(1);
    if (!origins.includes(origin) || !files.includes(path)) return route.fallback();
    return route.fulfill({path:join(release, path), headers:{'Content-Security-Policy':entryPolicy}});
  });
  await page.goto(app);
  await page.evaluate(origins => {
    const nonce = crypto.randomUUID();
    const frame = document.querySelector('iframe');
    const slug = 'blue-window';
    const channel = 'ayrport.excerpt.v1';
    window.commands = [];
    window.requests = [];
    window.sampleCommand = (type, payload) => frame.contentWindow.postMessage({ channel, type, payload, nonce, slug }, origins[0]);
    window.readerCommand = (type, wrong = false) => frame.contentWindow.postMessage({
      protocol:'ayrport.bridge', version:2, type:'event', event:'story.control',
      data:{type}, nonce:wrong ? 'unrelated' : nonce,
    }, origins[1]);
    window.saved = { revision:'prior', data:{ storyId:'the-lights-on-wren-hill', formatVersion:1, sceneId:'signal' } };
    window.addEventListener('message', event => {
      const {source,origin,data} = event;
      if (source !== frame.contentWindow || !origins.includes(origin) || data?.nonce !== nonce) return;
      if (origin === origins[0] && data.channel === channel) {
        window.commands.push(data.type);
        if (data.type === 'hello') window.sampleCommand('initialize',{paused:false,muted:true,reducedMotion:true});
      } else if (data.type === 'request') {
        window.requests.push([origin,data.method]);
        if (origin !== origins[1]) return;
        const result = data.method === 'capabilities' ? {canSave:true} : data.method === 'save'
          ? (window.saved = { revision:crypto.randomUUID(), data:data.payload.data }) : window.saved;
        source.postMessage({ protocol:'ayrport.bridge', version:2, type:'response',
          id:data.id, nonce, ok:true, result },origin);
      }
    });
    window.launch = (origin,hash) => frame.src = origin + '/bootstrap#' + new URLSearchParams({
      origin:location.origin, nonce, hash,
    });
    window.launch(origins[0], String(new URLSearchParams({
      ayrport_excerpt:slug, excerpt_origin:location.origin, excerpt_nonce:nonce,
    })));
  }, origins);
  const frame = page.frameLocator('iframe');
  await scene(frame, 'signal');
  await expect.poll(() => page.evaluate(() => commands)).toEqual(['hello', 'ready', 'started']);
  await frame.locator('#next').click();
  await frame.locator('#reveal').click();
  await frame.locator('#next').click();
  await expect.poll(() => page.evaluate(() => commands.at(-1))).toBe('finished');
  assert.deepEqual(await page.evaluate(() => requests), []);
  await page.evaluate(origin => window.launch(origin, 'ayrport_continue=blue-window'), origins[1]);
  await scene(frame, 'postcard');
  await expect(frame.locator('#adopt')).toBeVisible();
  await page.evaluate(() => window.readerCommand('pause'));
  await expect(frame.locator('#reader')).toHaveAttribute('data-paused','true');
  await page.evaluate(() => window.readerCommand('resume',true));
  await frame.locator('#reader').evaluate(() => new Promise(resolve => requestAnimationFrame(() => resolve(true))));
  await expect(frame.locator('#reader')).toHaveAttribute('data-paused','true');
  await page.evaluate(() => window.readerCommand('resume'));
  await expect(frame.locator('#reader')).toHaveAttribute('data-paused','false');
  assert.equal(await page.evaluate(() => saved.data.sceneId), 'signal');
  await frame.locator('#adopt').click();
  await expect.poll(() => page.evaluate(() => saved.data.sceneId)).toBe('postcard');
  await page.evaluate(() => window.readerCommand('restart'));
  await scene(frame,'logbook');
  await expect(frame.locator('#adopt')).toBeVisible();
  assert.equal(await page.evaluate(() => saved.data.sceneId), 'postcard');
});
