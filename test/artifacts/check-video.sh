#!/usr/bin/env bash
# Generate a small synthetic clip. Run the offline packer, check its bytes and
# prove seeking in a browser with no codec or media fetched from the Internet.
set -euo pipefail
cd "$(dirname "$0")/../.."
output=$(mktemp -d)
trap 'rm -rf "$output"' EXIT
ffmpeg -nostdin -loglevel error -f lavfi -i testsrc2=size=1920x1080:rate=10 -t 2 \
  -threads 2 -c:v libvpx -deadline realtime -cpu-used 8 "$output/check.webm"
python3 -I tools/artifacts/artifact.py pack "$output/check.webm" --out "$output/release.zip"
python3 -I -m zipfile -e "$output/release.zip" "$output/player"
cmp "$output/check.webm" "$output/player/media.webm"
cd test/e2e
node --input-type=module - "$output/player" <<'JS'
import { chromium, expect } from '@playwright/test';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';

const browser = await chromium.launch({ executablePath: process.env.BROWSER_EXECUTABLE || undefined });
try {
  const page = await browser.newPage();
  await page.route('**/*', route => {
    const file = new URL(route.request().url()).pathname.slice(1);
    if (!['index.html', 'media.webm'].includes(file)) return route.abort();
    const path = join(process.argv[2], file);
    const range = route.request().headers()['range']?.match(/^bytes=(\d+)-(\d*)$/);
    if (!range || file !== 'media.webm') return route.fulfill({ path });
    const bytes = readFileSync(path);
    const start = Number(range[1]);
    const end = Math.min(Number(range[2] || bytes.length - 1), bytes.length - 1);
    return route.fulfill({
      status: 206, contentType: 'video/webm', body: bytes.subarray(start, end + 1),
      headers: {'Accept-Ranges': 'bytes', 'Content-Range': `bytes ${start}-${end}/${bytes.length}`},
    });
  });
  await page.goto('https://player.invalid/index.html');
  const video = page.locator('video');
  await expect(video).toHaveJSProperty('videoWidth', 1920, {timeout: 20000});
  await video.evaluate(async el => {
    el.muted = true;
    await el.play();
    el.pause();
    el.currentTime = 1;
  });
  await expect(video).toHaveJSProperty('seeking', false);
  await expect(video).toHaveJSProperty('currentTime', 1);
} finally {
  await browser.close();
}
JS
