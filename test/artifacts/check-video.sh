#!/usr/bin/env bash
# Generate a small synthetic clip. Run the offline packer, check its bytes and
# prove seeking in a browser with no codec or media fetched from the Internet.
set -euo pipefail
cd "$(dirname "$0")/../.."
output=$(mktemp -d)
trap 'rm -rf "$output"' EXIT
ffmpeg -nostdin -loglevel error -f lavfi -i testsrc2=size=1920x1080:rate=10 -t 2 \
  -threads 2 -c:v libvpx -deadline realtime -cpu-used 8 "$output/check.webm"
printf 'WEBVTT\n\n00:00:00.500 --> 00:00:01.750\nColour bars move across the frame.\n' >"$output/cues.vtt"
ffmpeg -nostdin -loglevel error -i "$output/check.webm" -frames:v 1 -threads 1 -vf scale=480:-1 "$output/still.png"
python3 -I tools/artifacts/artifact.py pack "$output/check.webm" --captions "$output/cues.vtt" \
  --poster "$output/still.png" --out "$output/release.zip"
python3 -I -m zipfile -e "$output/release.zip" "$output/player"
cmp "$output/check.webm" "$output/player/media.webm"
cd test/e2e
node --input-type=module - "$output/player" <<'JS'
import { chromium, expect } from '@playwright/test';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';

const browser = await chromium.launch({ executablePath: process.env.BROWSER_EXECUTABLE || undefined });
try {
  const page = await browser.newPage({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true });
  await page.route('**/*', route => {
    const file = new URL(route.request().url()).pathname.slice(1);
    if (!['index.html', 'media.webm', 'poster.png', 'captions.vtt'].includes(file)) return route.abort();
    const path = join(process.argv[2], file);
    const range = route.request().headers()['range']?.match(/^bytes=(\d+)-(\d*)$/);
    if (file === 'captions.vtt') return route.fulfill({ path, contentType: 'text/vtt' });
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
  await expect(video).toHaveAttribute('poster', 'poster.png');
  await expect.poll(() => video.evaluate(el => el.textTracks[0]?.activeCues?.[0]?.text))
    .toBe('Colour bars move across the frame.');
  expect(await video.evaluate(el => el.muted && el.controls && el.playsInline)).toBe(true);
} finally {
  await browser.close();
}
JS
