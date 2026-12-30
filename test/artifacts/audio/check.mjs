// Run with node test/artifacts/audio/check.mjs after installing test/e2e dependencies.
import { fileURLToPath } from 'node:url';
import { createRequire } from 'node:module';
import { readFile } from 'node:fs/promises';
const { chromium, expect } = createRequire(new URL('../../e2e/package.json', import.meta.url))('@playwright/test');
const browser = await chromium.launch({ executablePath: process.env.BROWSER_EXECUTABLE || undefined });

try {
  const page = await browser.newPage({ viewport: { width: 360, height: 768 }, reducedMotion: 'reduce' });
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  await page.route('**/*', route => {
    const path = new URL(route.request().url()).pathname.slice(1);
    if (!['index.html', 'garden.css', 'score.js', 'audio.js', 'garden.js'].includes(path)) return route.abort();
    return route.fulfill({path: fileURLToPath(new URL('../../../examples/artifacts/pulse-garden/' + path, import.meta.url))});
  });
  await page.goto('https://player.invalid/index.html');
  const result = await page.evaluate(async () => {
    const buffer = await render('mix');
    const mix = buffer.getChannelData(0);
    const low = (await render('roots')).getChannelData(0);
    const high = (await render('petals')).getChannelData(0);
    const tone = await new OfflineAudioContext(1, frames, rate)
      .decodeAudioData(await wav(buffer).arrayBuffer());
    const withClip = (await render('mix', tone)).getChannelData(0);
    const clip = (await render('clip', tone)).getChannelData(0);
    let peak = 0;
    let diff = 0;
    let aligned = true;
    for (let i = 0; i < frames; i++) {
      diff = Math.max(diff, Math.abs(withClip[i] - clip[i] - high[i] - low[i]));
      peak = Math.max(peak, Math.abs(withClip[i]));
    }
    for (let n = 0; n < 16; n++) {
      const from = Math.round(n * step * rate);
      const to = Math.round((n + 1) * step * rate);
      for (const [i, samples] of [low, high].entries()) {
        const onset = samples.subarray(from, to).findIndex(s => Math.abs(s) > 0.001);
        aligned &&= tracks[i].notes[n] ? onset >= 0 && onset < rate * 0.002 : onset === -1;
      }
    }
    return { diff, peak, aligned, frames: tone.length, width: document.body.scrollWidth };
  });
  expect(result.width).toBeLessThanOrEqual(360);
  expect(result.diff).toBeLessThan(0.00001);
  expect(result.peak).toBeGreaterThan(0.1);
  expect(result.peak).toBeLessThan(1);
  expect(result.aligned).toBeTruthy();
  expect(result.frames).toEqual(196000);
  await page.getByLabel('Lock bar 1').check();
  await expect(page.locator('#roots button').first()).toBeDisabled();
  const note = page.locator('#roots button').nth(8);
  await note.click();
  await expect(note).toHaveText('E3');
  await page.locator('summary').click();
  const [download] = await Promise.all([page.waitForEvent('download'), page.locator('#export').click()]);
  const bytes = await readFile(await download.path());
  expect(bytes.length).toBe(44 + 2 * result.frames);
  const notes = await page.evaluate(() => tracks);
  await page.locator('#clip').setInputFiles({ name: 'loop.wav', mimeType: 'audio/wav', buffer: bytes });
  await expect(page.locator('#status')).toContainText('Added loop.wav');
  expect(await page.evaluate(() => tracks)).toEqual(notes);
  await page.locator('#play').click();
  await expect(page.locator('#position')).not.toHaveText('01 / 16');
  expect(await page.evaluate(() => !!player && player.loop)).toBeTruthy();
  await expect(page.locator('#flower')).toHaveAttribute('transform', 'rotate(0)');
  await page.locator('#play').click();
  await expect(page.locator('#position')).toHaveText('01 / 16');
  expect(await page.evaluate(() => player)).toBeNull();
  await page.locator('#clear').click();
  await expect(page.locator('#clear')).toBeDisabled();
  expect(errors).toEqual([]);
  console.log(result);
  if (process.argv[2]) {
    await page.reload();
    const { compare } = await import('./compare.mjs');
    await compare(page, process.argv[2]);
  }
} finally {
  await browser.close();
}
