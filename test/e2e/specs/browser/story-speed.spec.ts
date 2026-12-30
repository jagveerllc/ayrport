import { readFileSync } from 'node:fs';
import { expect, test, type Page } from '@playwright/test';
import { config, workBy } from '../../lib/browser-app.ts';

const sdk = (path: string) => readFileSync(new URL('../../../../sdk/' + path, import.meta.url), 'utf8');
const origin = 'https://story.example.test';
const title = { id: 'book', kind: 'story', title: 'Crossings', work: workBy('Ada', { minutes: 9, narrated: true }) };
const scene = { id: 'one', title: 'Dawn', text: ['A crossing.'], audio: 'voice.mp3', durationSeconds: 60 };
const book = { id: 'book', title: title.title, language: 'en', start: 'one', scenes: [scene] };

// Use the same bridge and reader as the packaged story. Attach its audio element for assertions.
const reader = `<main id="reader"></main>
  <script id="story-data" type="application/json">${JSON.stringify(book)}</script>
  <script>
    const params = new URLSearchParams(location.hash.slice(1));
    params.delete('ticket');
    history.replaceState(null, '', '#' + params);
    window.Audio = class extends Audio { constructor() { super(); document.body.append(this); } };
  </script>
  <script>${sdk('javascript/ayrport.v2.js')}</script>
  <script>${sdk('stories/bridge/bridge.js')}</script>
  <script>${sdk('stories/reader/narration.js')}</script>
  <script>${sdk('stories/reader/reader.js')}</script>`;

async function setup(page: Page) {
  await page.route('**/api/**', route => {
    const path = new URL(route.request().url()).pathname;
    if (path === '/api/config') return route.fulfill({ json: config({ kinds: ['story'] }) });
    if (path === '/api/stories/book') return route.fulfill({ json: title });
    if (path === '/api/stories/book/launch') return route.fulfill({ json: {
      embedUrl: origin + '/index.html#ticket=example',
      contentOrigin: origin, bridgeNonce: 'nonce_0123456789abc', canSave: false,
    } });
    return route.fulfill({ json: [] });
  });
  await page.route(origin + '/index.html', route => route.fulfill({ contentType: 'text/html', body: reader }));
  await page.route(origin + '/voice.mp3', route => route.fulfill({
    contentType: 'audio/mpeg',
    body: readFileSync(new URL('../../../../examples/web-story/audio/logbook.mp3', import.meta.url)),
  }));
}

test('the speed control reaches a separate story frame, respects pause and persists across launches', async ({ page }) => {
  await setup(page);
  await page.setViewportSize({ width: 320, height: 568 });
  await page.goto('/stories/book/read');
  const speed = page.getByRole('combobox', { name: 'Playback speed' });
  await expect(speed).toHaveValue('1');
  await expect(page.getByRole('button', { name: 'Hide reader controls' })).toBeInViewport({ ratio: 1 });
  expect(await page.locator('header.toolbar').evaluate(bar => bar.clientHeight)).toBeLessThanOrEqual(52);
  const caption = page.getByText('Speed', { exact: true });
  await expect(caption).toBeHidden();
  await page.setViewportSize({ width: 1000, height: 700 });
  await expect(caption).toBeVisible();
  await page.setViewportSize({ width: 320, height: 568 });
  const frame = page.getByTestId('story-frame').contentFrame();
  const audio = frame.locator('audio');
  await frame.getByRole('button', { name: 'Listen' }).click();
  await expect(audio).toHaveJSProperty('paused', false);
  await speed.selectOption('1.5');
  await expect(audio).toHaveJSProperty('playbackRate', 1.5);
  await expect(audio).toHaveJSProperty('preservesPitch', true);
  await page.getByRole('button', { name: 'Pause' }).click();
  await expect(audio).toHaveJSProperty('paused', true);
  await speed.selectOption('0.75');
  await expect(frame.locator('#speed')).toHaveValue('0.75');
  await expect(audio).toHaveJSProperty('paused', true);
  await page.getByRole('button', { name: 'Resume reading' }).click();
  await expect(audio).toHaveJSProperty('playbackRate', 0.75);
  await expect(audio).toHaveJSProperty('paused', false);
  await page.reload();
  await expect(speed).toHaveValue('0.75');
  await expect(frame.locator('#speed')).toHaveValue('0.75');
});

test('a blocked browser preference does not prevent changing speed', async ({ page }) => {
  await setup(page);
  await page.addInitScript(() => {
    for (const method of ['getItem', 'setItem'] as const) {
      const original = Storage.prototype[method];
      Storage.prototype[method] = function (this: Storage, key: string, value?: string) {
        if (key.endsWith('.preferences')) throw new DOMException('Blocked', 'SecurityError');
        return Reflect.apply(original, this, [key, value]);
      };
    }
  });
  await page.goto('/stories/book/read');
  const speed = page.getByRole('combobox', { name: 'Playback speed' });
  await expect(speed).toHaveValue('1');
  await speed.selectOption('2');
  await expect(page.getByTestId('story-frame').contentFrame().locator('#speed')).toHaveValue('2');
});
