// SPDX-License-Identifier: Apache-2.0
// Exercise the reader in isolation. No fonts, artwork, MP3s or host required.
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { after, before, test } from 'node:test';
import { fileURLToPath } from 'node:url';

const require = createRequire(new URL('../../../test/e2e/package.json', import.meta.url));
const { chromium, expect } = require('@playwright/test');
const reader = fileURLToPath(new URL('reader.js', import.meta.url));

let browser;
before(async () => {
  browser = await chromium.launch({ executablePath: process.env.BROWSER_EXECUTABLE });
});
after(async () => { await browser?.close(); });

async function openReader(t, options = {}) {
  const page = await browser.newPage({ reducedMotion: 'reduce' });
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  t.after(async () => {
    await page.close();
    assert.deepEqual(errors, []);
  });
  await page.setContent('<main id="reader"></main><script type="application/json" id="story-data"></script>');
  await page.evaluate(({ sound, bookmark, fail }) => {
    const story = {
      id: 'test', title: 'A small book', language: 'en', start: 'one',
      scenes: [
        { id: 'one', title: 'First', description: 'One', text: ['<img alt="literal">'], next: 'two' },
        { id: 'two', title: 'Last', description: 'Two', text: ['End.'] },
      ].map(scene => ({ ...scene, durationSeconds: 10, audio: sound ? scene.id + '.mp3' : undefined })),
    };
    document.getElementById('story-data').textContent = JSON.stringify(story);
    window.writes = [];
    window.AyrportStories = {
      open: async (_, { onStatus, onCommand }) => {
        window.command = onCommand;
        const session = {
          mode: 'full', bookmark, state: 'device', ready() {}, started() {},
          save(progress) {
            window.writes.push(progress);
            session.state = fail ? 'failed' : 'device';
            onStatus({ state: session.state, bookmark: fail ? null : progress });
          },
          retry() {
            fail = false;
            session.save(window.writes.at(-1));
          },
        };
        return session;
      },
    };
    if (sound) window.StoryAudio = {
      mount({ onEnded }) {
        window.endVoice = onEnded;
        window.plays = [];
        return {
          play(scene, offset, speed) {
            window.speed = speed;
            window.plays.push([scene.id, offset]);
            if (sound === 'defer' && window.plays.length === 1) {
              return new Promise((_, reject) => { window.interrupt = reject; });
            }
          },
          getTime: () => 6, setRate(rate) { window.speed = rate; }, stop() {}, pause() {}, destroy() {},
        };
      },
    };
  }, options);
  await page.addScriptTag({ path: reader });
  await expect(page.locator('#reader')).toHaveAttribute('data-scene', options.bookmark?.sceneId ?? 'one');
  return page;
}

test('plain text without art or voice still queues the latest failed save for Retry', async t => {
  const page = await openReader(t, { fail: true });
  await expect(page.locator('#listen')).toBeHidden();
  await expect(page.locator('#passage')).toHaveText('<img alt="literal">');
  await expect(page.locator('img')).toHaveCount(0);
  await page.click('#next');
  await expect(page.locator('#save')).toHaveText('Not saved');
  await page.click('#previous');
  await page.click('#retry');
  await expect(page.locator('#save')).toHaveText('On this device');
  assert.deepEqual(await page.evaluate(() => writes.map(p => p.sceneId)), ['two', 'one', 'one']);
});

test('rejecting a superseded voice request cannot stop the next scene', async t => {
  const page = await openReader(t, { sound: 'defer' });
  await page.click('#listen');
  await page.click('#next');
  await page.evaluate(() => interrupt(new Error('Aborted playback')));
  await expect(page.locator('#listen')).toHaveAttribute('aria-pressed', 'true');
  await expect(page.locator('#notice')).toBeHidden();
  assert.deepEqual(await page.evaluate(() => plays), [['one', 0], ['two', 0]]);
});

test('changing speed keeps the current voice time, pause state and rate across chapters', async t => {
  const page = await openReader(t, { sound: true });
  await page.click('#listen');
  await page.evaluate(() => command({type:'speed', rate:1.5}));
  assert.deepEqual(await page.evaluate(() => [plays, speed]), [[['one', 0], ['one', 6]], 1.5]);
  await page.evaluate(() => {
    command({type:'pause'});
    command({type:'speed', rate:0.75});
  });
  await expect(page.locator('#reader')).toHaveAttribute('data-paused', 'true');
  assert.equal(await page.evaluate(() => plays.length), 2);
  await page.evaluate(() => command({type:'resume'}));
  assert.deepEqual(await page.evaluate(() => [plays.at(-1), speed]), [['one', 6], 0.75]);
  await page.click('#next');
  assert.deepEqual(await page.evaluate(() => [plays.at(-1), speed]), [['two', 0], 0.75]);
});

test('standalone speed controls silent auto-advance without counting time spent paused', async t => {
  const page = await openReader(t);
  await page.clock.install({time: new Date('2026-01-01T00:00:00Z')});
  await page.clock.pauseAt(new Date('2026-01-01T00:00:01Z'));
  await page.click('#settings');
  await page.check('#autoplay');
  await page.getByLabel('Playback speed').selectOption('2');
  await page.click('#options .close');
  await expect(page.locator('#reader')).toHaveAttribute('data-paused', 'false');
  await page.clock.runFor(4000);
  await page.evaluate(() => command({type:'pause'}));
  await page.clock.runFor(15000);
  await page.evaluate(() => command({type:'resume'}));
  await page.clock.runFor(900);
  await expect(page.locator('#reader')).toHaveAttribute('data-scene', 'one');
  await page.clock.runFor(200);
  await expect(page.locator('#reader')).toHaveAttribute('data-scene', 'two');
});

for (const autoplay of [true, false]) {
  test('resumed finale resets the voice cursor and waits for Replay, autoplay ' + autoplay, async t => {
    const page = await openReader(t, { sound: true, bookmark: { sceneId: 'two', offsetSeconds: 4 } });
    if (autoplay) {
      await page.click('#settings');
      await page.check('#autoplay');
      await page.keyboard.press('Escape');
      await expect(page.locator('#reader')).toHaveAttribute('data-paused', 'false');
    }
    assert.deepEqual(await page.evaluate(() => plays), []);
    await page.click('#listen');
    assert.deepEqual(await page.evaluate(() => plays), [['two', 4]]);
    await page.evaluate(() => endVoice());
    await expect(page.locator('#autoplay')).not.toBeChecked();
    await expect(page.locator('#listen')).toHaveAccessibleName('Listen again');
    await expect(page.locator('#next')).toHaveAccessibleName('Replay');
    assert.deepEqual(await page.evaluate(() => writes.at(-1)), {
      sceneId: 'two', completed: true, offsetSeconds: 0, revealed: false,
      chapterId: 'two', paragraphId: undefined, history: [], choiceIds: [], inspected: [],
    });
    await page.click('#next');
    await expect(page.locator('#reader')).toHaveAttribute('data-scene', 'one');
  });
}
