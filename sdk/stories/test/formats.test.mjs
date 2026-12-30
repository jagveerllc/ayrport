// SPDX-License-Identifier: Apache-2.0
// Serve each unmodified standalone export on an intercepted loopback origin.
// This allows bookmark/reload checks without a running server or network.
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { cpSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, rmSync, writeFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { after, before, test } from 'node:test';
import { fileURLToPath } from 'node:url';

const sdk = fileURLToPath(new URL('../', import.meta.url));
const deps = createRequire(new URL('../../../test/e2e/package.json', import.meta.url));
const { chromium, expect } = deps('@playwright/test');
const temp = mkdtempSync(join(tmpdir(), 'ayrport-formats-'));
const formats = readdirSync(join(sdk, 'templates')).sort();
const outputs = new Map();
let browser;

before(async () => {
  browser = await chromium.launch({ executablePath: process.env.BROWSER_EXECUTABLE });
  for (const name of formats) {
    const output = join(temp, name + '.html');
    execFileSync('python3', ['-B', join(sdk, 'story.py'), 'standalone', join(sdk, 'templates', name), '--out', output]);
    outputs.set(name, readFileSync(output, 'utf8'));
  }
});

after(async () => {
  await browser?.close();
  rmSync(temp, { recursive:true, force:true });
});

async function open(t, name, modify, reducedMotion = 'reduce') {
  const page = await browser.newPage({
    viewport: { width:390, height:844 }, hasTouch:true, isMobile:true, reducedMotion, serviceWorkers:'block',
  });
  page.setDefaultTimeout(5000);
  const errors = [];
  page.on('pageerror', e => errors.push(e.message));
  t.after(async () => { await page.close(); assert.deepEqual(errors, []); });
  const url = 'http://localhost/' + name;
  const content = outputs.get(name).replace(/(<script id="story-data"[^>]*>)([^<]+)/,
    (_, element, json) => {
      const data = JSON.parse(json);
      modify?.(data);
      return element + JSON.stringify(data);
    });
  await page.route('**/*', route => {
    if (route.request().url() === url) return route.fulfill({ contentType:'text/html', body:content });
    errors.push(route.request().url());
    return route.abort();
  });
  await page.goto(url);
  await expect(page.locator('#reader')).toHaveAttribute('data-format', name);
  await expect(page.locator('#figure img')).toBeVisible();
  await page.evaluate(async () => {
    await document.fonts.ready;
    await document.querySelector('#figure img').decode();
  });
  return page;
}

async function bookmark(page) {
  return page.evaluate(() => JSON.parse(localStorage.getItem(localStorage.key(0)))?.data);
}

async function next(page) {
  for (let i = 0; i < 12; i++) {
    const more = await page.locator('#next').getAttribute('data-label') === 'More';
    await page.locator('#next').click();
    if (!more) return;
  }
  assert.fail('Reader did not advance');
}

for (const format of formats) {
  test('offline starter has a visible, accessible first scene · ' + format, async t => {
    const page = await open(t, format);
    await expect(page.locator('#art')).toHaveAccessibleName(/.+/);
    await expect(page.locator('#heading')).not.toBeEmpty();
    await expect(page.locator('#figure img')).toHaveAttribute('src', /^data:image\/svg\+xml;base64,/);
    await page.addScriptTag({ path:deps.resolve('axe-core/axe.min.js') });
    const violations = await page.evaluate(async () => {
      const results = await axe.run({ runOnly: { type:'tag', values:['wcag2a','wcag2aa','wcag21a','wcag21aa'] } });
      return results.violations.map(v => [v.id, v.nodes.map(n => n.target)]);
    });
    assert.deepEqual(violations, []);
    if (process.env.STORY_SCREENSHOTS) {
      mkdirSync(process.env.STORY_SCREENSHOTS, { recursive:true });
      await page.screenshot({ path:join(process.env.STORY_SCREENSHOTS, format + '.png') });
    }
    await page.setViewportSize({ width:568, height:320 });
    await expect(page.locator('#figure img')).toBeInViewport({ ratio:.98 });
  });
}

test('choices pause the clock, preserve conditional text, and rewind the selected path', async t => {
  const page = await open(t, 'interactive-fiction');
  await page.clock.install();
  await page.click('#settings');
  await page.check('#autoplay');
  await page.keyboard.press('Escape');
  await expect(page.locator('#reader')).toHaveAttribute('data-paused','false');
  await page.clock.fastForward(45000);
  await expect(page.locator('#reader')).toHaveAttribute('data-scene', 'ring');
  await page.locator('#choices button').last().click();
  await expect(page.locator('#reader')).toHaveAttribute('data-scene', 'music');
  await page.clock.fastForward(15000);
  await expect(page.locator('#reader')).toHaveAttribute('data-scene', 'choice');
  await expect(page.locator('#passage')).toContainText('Dad');
  await expect.poll(() => bookmark(page).then(s => s.choiceIds)).toEqual(['listen']);
  await page.reload();
  await expect(page.locator('#passage')).toContainText('Dad');
  await page.locator('#choices button').first().click();
  await expect(page.locator('#reader')).toHaveAttribute('data-scene', 'lights');
  await expect(page.locator('#next')).toHaveAccessibleName('Replay');
  await page.click('#previous');
  await page.locator('#choices button').last().click();
  await expect.poll(() => bookmark(page).then(s => s.choiceIds)).toEqual(['listen','stay']);
  await page.click('#contents');
  await page.locator('#chapters button').filter({ hasText:'A call from below' }).click();
  await page.locator('#choices button').first().click();
  await next(page);
  await expect(page.locator('#passage')).toContainText('child');
  await expect.poll(() => bookmark(page).then(s => s.choiceIds)).toEqual(['speak']);
});

test('touch markers and the keyboard inventory reach the same remembered objects', async t => {
  const page = await open(t, 'living-storybook');
  await page.locator('#figure button').first().tap();
  await expect(page.locator('#object-text')).toContainText('grandmother');
  await expect(page.locator('#reader')).toHaveAttribute('data-paused', 'true');
  await page.keyboard.press('Escape');
  await expect(page.locator('#reader')).toHaveAttribute('data-paused','false');
  await page.focus('#inspect');
  await page.keyboard.press('Enter');
  await page.locator('#objects button').last().focus();
  await page.keyboard.press('Enter');
  await expect(page.locator('#object-text')).toContainText('payday');
  await expect.poll(() => bookmark(page).then(s => s.inspected)).toEqual(['bowl','timer']);
  await page.reload();
  await expect(page.locator('#inspect')).toHaveText('Objects · 2 / 3');
});

test('right-to-left reading, opaque text, captions and optional motion', async t => {
  const page = await open(t, 'motion-comic', data => { data.direction = 'rtl'; });
  await expect(page.locator('#captions')).toContainText('whistle');
  await expect(page.locator('#figure')).toHaveCSS('animation-name', 'none');
  await page.click('#settings');
  await page.check('#contrast');
  await page.uncheck('#caption-switch');
  await page.keyboard.press('Escape');
  await expect(page.locator('#reader')).toHaveAttribute('data-paused','false');
  await expect(page.locator('#captions')).toBeHidden();
  await expect(page.locator('#reader')).toHaveAttribute('data-contrast', 'true');
  for (let i=0; i<5 && await page.locator('#next').getAttribute('data-label') === 'More'; i++)
    await page.keyboard.press('ArrowLeft');
  await page.keyboard.press('ArrowLeft');
  await expect(page.locator('#reader')).toHaveAttribute('data-scene', 'print');
});

test('long manual passages step through the text and resume by stable paragraph', async t => {
  const page = await open(t, 'illustrated-story', data => {
    const scene = data.scenes[0];
    scene.text = Array.from({length:8}, (_, i) => 'Letter ' + (i + 1) + '. An overnight train, a quiet platform and a note.');
    scene.paragraphIds = scene.text.map((_, i) => 'letter-' + (i + 1));
  });
  await expect(page.locator('#next')).toHaveAccessibleName('More');
  await page.click('#next');
  await page.click('#next');
  await expect.poll(() => bookmark(page).then(s => s?.paragraphId)).toMatch(/^letter-[2-8]$/);
  const saved = await bookmark(page);
  await page.reload();
  await expect(page.locator('[data-anchor="' + saved.paragraphId + '"]')).toBeInViewport();
  await expect(page.locator('#reader')).toHaveAttribute('data-scene', 'platform');
});

test('silent autoplay follows cues and pauses the illustration when hidden by a dialog', async t => {
  const page = await open(t, 'cinematic-short', data => {
    Object.assign(data.scenes[0], { text:['First sentence.','Second sentence.'], paragraphIds:['p1','p2'], paragraphCueSeconds:[0,2], captions:['Rain','[2–3 s] Bell'] });
  }, 'no-preference');
  await page.clock.install();
  await page.click('#settings');
  await page.check('#autoplay');
  await page.keyboard.press('Escape');
  await expect(page.locator('#reader')).toHaveAttribute('data-paused','false');
  await page.clock.fastForward(2200);
  await expect(page.locator('#captions [aria-current=time]')).toContainText('Bell');
  await expect(page.locator('[data-anchor=p2]')).toHaveAttribute('aria-current','true');
  await page.click('#settings');
  await expect(page.locator('#figure')).toHaveCSS('animation-play-state','paused');
  await page.clock.fastForward(9000);
  await expect(page.locator('#reader')).toHaveAttribute('data-scene','square');
});


test('both branches play their own packaged narration offline', async t => {
  const folder = join(temp, 'branches');
  cpSync(join(sdk, 'templates/interactive-fiction'), folder, { recursive:true });
  const data = JSON.parse(readFileSync(join(folder, 'story.json'), 'utf8'));
  const example = join(sdk, '../../examples/web-story');
  const readings = JSON.parse(readFileSync(join(example, 'story.json'), 'utf8')).scenes;
  mkdirSync(join(folder, 'audio'));
  const paths = data.scenes[0].choices;
  paths.forEach(({ next }, i) => {
    const { audio, text, durationSeconds } = readings[i];
    cpSync(join(example, audio), join(folder, audio));
    Object.assign(data.scenes.find(s => s.id === next), { audio, text, durationSeconds, paragraphCueSeconds:[0] });
  });
  writeFileSync(join(folder, 'story.json'), JSON.stringify(data));
  const html = join(temp, 'branches.html');
  execFileSync('python3', ['-B', join(sdk, 'story.py'), 'standalone', folder, '--out', html]);
  for (const { label, next } of paths) {
    const page = await browser.newPage();
    t.after(() => page.close());
    await page.context().setOffline(true);
    await page.evaluate(() => {
      window.Audio = class extends Audio {
        constructor() {
          super();
          this.addEventListener('playing', () => window.heard = this);
        }
      };
    });
    await page.setContent(readFileSync(html, 'utf8'));
    await page.getByRole('button', { name:label }).click();
    await expect(page.locator('#reader')).toHaveAttribute('data-scene', next);
    await page.locator('#listen').click();
    await page.waitForFunction(() => window.heard?.currentTime > 0, undefined, { timeout:6000 });
    const file = data.scenes.find(scene => scene.id === next).audio;
    assert.ok(await page.evaluate(bytes => window.heard.src.endsWith(bytes), readFileSync(join(folder, file)).toString('base64')));
  }
});
