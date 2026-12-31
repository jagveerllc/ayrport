// Create two single-file works and play the resulting archives offline in Chromium.
import { execFileSync } from 'node:child_process';
import { mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

const { chromium, expect } = createRequire(new URL('../e2e/package.json', import.meta.url))('@playwright/test');
const cli = fileURLToPath(new URL('../../tools/artifacts/artifact.py', import.meta.url));
const poem = `At dusk the ferry cuts the moon
in half & takes the western shore.
By the time I reach the dock
the water’s stitched it whole.`;
const description = 'A pale moon and its broken reflection on a blue lake';

async function packageWork(folder, filename, source, label) {
  const input = join(folder, filename);
  const archive = input + '.zip';
  const player = input + '.player';
  await writeFile(input, source);
  execFileSync('python3', ['-I', cli, 'pack', input, '--label', label, '--out', archive]);
  const report = JSON.parse(execFileSync('python3', ['-I', cli, 'check', archive]));
  expect(report.schemaVersion).toBe(3);
  execFileSync('python3', ['-I', '-m', 'zipfile', '-e', archive, player]);
  return player;
}

const browser = await chromium.launch({ executablePath: process.env.BROWSER_EXECUTABLE || undefined });
const folder = await mkdtemp(join(tmpdir(), 'ayrport-creation-'));
try {
  const page = await browser.newPage({ viewport: { width: 360, height: 720 } });
  const png = await page.evaluate(() => {
    const canvas = document.createElement('canvas');
    canvas.width = 640;
    canvas.height = 480;
    const ctx = canvas.getContext('2d');
    ctx.fillStyle = '#212344';
    ctx.fillRect(0, 0, 640, 480);
    ctx.fillStyle = '#12527a';
    ctx.fillRect(0, 210, 640, 270);
    ctx.fillStyle = '#fff2bc';
    ctx.beginPath();
    ctx.arc(400, 124, 57, 0, 2 * Math.PI);
    ctx.fill();
    for (let i = 0; i < 26; i++) {
      const width = 87 - i * 3;
      ctx.fillRect(400 - width / 2 + 19 * Math.sin(i * 5), 218 + 10 * i, width, 3);
    }
    return canvas.toDataURL().split(',')[1];
  });
  const pixels = Buffer.from(png, 'base64');
  const still = await packageWork(folder, 'moon.png', pixels, description);
  const verse = await packageWork(folder, 'dock.txt', poem, 'Last crossing');
  expect(await readFile(join(still, 'media.png'))).toEqual(pixels);
  await page.route('**/*', route => {
    const url = new URL(route.request().url());
    const files = new Map([
      ['/still/', join(still, 'index.html')],
      ['/still/media.png', join(still, 'media.png')],
      ['/verse/', join(verse, 'index.html')],
    ]);
    const path = files.get(url.pathname);
    return url.host === 'player.invalid' && path ? route.fulfill({ path }) : route.abort();
  });
  await page.goto('https://player.invalid/still/');
  const image = page.getByRole('img', { name: description, exact: true });
  await expect(image).toHaveJSProperty('naturalWidth', 640);
  await expect(image).toBeInViewport({ ratio: 1 });
  await page.goto('https://player.invalid/verse/');
  const article = page.getByRole('article');
  await expect(article).toBeVisible();
  expect(await article.innerText()).toEqual(poem);
  console.log('Schema 3 still and poem opened offline at 360×720 with intact bytes, alt text and line breaks.');
} finally {
  await browser.close();
  await rm(folder, { recursive: true, force: true });
}
