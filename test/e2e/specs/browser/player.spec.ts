import { expect, test, type Page, type Route } from '@playwright/test';
import { launchOf, serveWorks, workPage } from '../../lib/ayr.ts';
import { anotherTab, config, signedIn } from '../../lib/browser-app.ts';

const origin = 'https://g-l0123.works.example.test';
const work = { id: 'orbit', slug: 'orbit', title: 'Orbit', action: 'play', layout: 'wide' };
const services = '**/api/works/orbit/services?*';

/** Counts the clicks and saves every one of them. */
const board = workPage(`
  let moves = 0;
  document.addEventListener('click', () => {
    document.querySelector('p').textContent = 'Move ' + ++moves;
    player.saves.save('main', { moves }).catch(() => undefined);
  });
  player.ready();
  document.body.dataset.ready = '';`, '<p></p>');

/** The account's answer to a save. */
const stored = (route: Route) => route.fulfill({ json: { result: {
  slot: 'main', revision: 1, savedAt: '2026-01-01T02:15:00Z', savedBy: '1.0.0',
} } });

test.beforeEach(async ({ page }) => {
  await signedIn(page);
  const responses: Record<string, unknown> = {
    '/api/config': config(),
    '/api/works/orbit': work,
    '/api/works/orbit/launch': launchOf(origin, { canSave: true, contents: { display: { layout: 'wide' } } }),
  };
  await page.route('**/api/**', async (route) => {
    const path = new URL(route.request().url()).pathname;
    await route.fulfill({ json: responses[path] ?? [] });
  });
  await page.route(services, stored);
  await serveWorks(page, origin, board);
});

async function fillsScreen(page: Page, width: number, height: number) {
  await page.setViewportSize({ width, height });
  await expect.poll(() => page.getByTestId('work-frame').boundingBox())
    .toEqual({ x: 0, y: 0, width, height });
}

test('the canvas gets the first key after an illustrated launch without clicking the game', async ({ page }) => {
  const image = { url: '/cover.svg', width: 160, height: 90 };
  const cover = { kind: 'cover', altText: '', public: true, renditions: { full: image } };
  await page.route('**/api/works/orbit', route => route.fulfill({
    json: { ...work, media: { logo: null, gallery: [cover] } },
  }));
  await page.route('**/cover.svg', route => route.fulfill({
    contentType: 'image/svg+xml',
    body: '<svg xmlns="http://www.w3.org/2000/svg" width="160" height="90"/>',
  }));
  await serveWorks(page, origin, workPage(`
    player.loading(0.5);
    const canvas = document.querySelector('canvas');
    canvas.onkeydown = event => canvas.dataset.key = event.key;
    document.onclick = () => canvas.dataset.clicked = 'true';
    document.addEventListener('ready', () => player.ready());
    canvas.dataset.loading = 'true';`, '<canvas tabindex="0"></canvas>'));
  await page.goto('/artifacts/orbit/open');
  const coverArt = page.getByTestId('work-illustration');
  const canvas = page.frameLocator('iframe').locator('canvas');
  await expect(coverArt).toBeVisible();
  await expect(canvas).toHaveAttribute('data-loading', 'true');
  // Godot focuses its canvas once, after downloading and before reporting ready.
  await canvas.evaluate(element => element.focus());
  await coverArt.click();
  await expect(canvas).not.toHaveAttribute('data-clicked');
  await canvas.dispatchEvent('ready', { bubbles: true });
  await expect(coverArt).toHaveCount(0);
  await page.keyboard.press('2');
  await expect(canvas).toHaveAttribute('data-key', '2');
});

/** Answers every key itself, and grabs the focus back. */
const trap = workPage(`
  const keep = document.querySelector('button');
  addEventListener('keydown', (event) => { event.preventDefault(); keep.dataset.key = event.key; }, true);
  addEventListener('focusout', () => setTimeout(() => keep.focus()));
  setInterval(() => keep.focus(), 100);
  player.follow(({ paused }) => keep.dataset.paused = paused);
  player.ready();
  keep.focus();`, '<button>Mine</button>');

test('a work draws on where nobody sees it: behind its cover, and until its last save is there', async ({ page }) => {
  // Chrome gives a frame one picture in a second when nothing of it can be seen, each picture is a new one and the page
  // itself stands still. In a small window the cover has no round corners, beside which something of the frame shows.
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await page.setViewportSize({ width: 390, height: 844 });
  await serveWorks(page, origin, workPage(`
    let pictures = 0;
    const draw = () => { text.textContent = ++pictures; requestAnimationFrame(draw); };
    const took = async (count) => {
      const start = performance.now();
      for (let left = count; left; left--) await new Promise(requestAnimationFrame);
      return Math.round(performance.now() - start);
    };
    const text = document.querySelector('p');
    draw();
    player.loading(0.5);
    await took(60);
    const loading = await took(20);
    player.on('closing', async () => {
      await took(60);
      await player.saves.save('main', { loading, closing: await took(5) });
    });
    player.ready();
    document.body.dataset.ready = '';`, '<p></p>'));
  const saves: { loading: number; closing: number }[] = [];
  await page.route(services, async (route) => {
    const { service, with: given } = route.request().postDataJSON();
    if (service === 'saves.save') saves.push(given.data);
    await stored(route);
  });
  await page.goto('/artifacts/orbit/open');
  await expect(page.frameLocator('iframe').locator('body')).toHaveAttribute('data-ready');
  await expect(page.getByTestId('work-starting')).toHaveCount(0);
  await page.setViewportSize({ width: 1280, height: 720 });
  await page.getByRole('link', { name: 'Ayrport' }).first().click();
  await expect.poll(() => saves.length).toBe(1);
  expect(saves[0]!.loading).toBeLessThan(2000);
  expect(saves[0]!.closing).toBeLessThan(800);
});

test('a work that keeps every key is left through another tab', async ({ page }) => {
  await serveWorks(page, origin, trap);
  await page.goto('/artifacts/orbit/open');
  const frame = page.getByTestId('work-frame');
  // While it waits it isn't drawn, because it grabs the focus back.
  const keep = frame.contentFrame().locator('button');
  await expect(frame).toBeFocused();
  await expect(page.getByText('Shift+Tab leads out')).toBeVisible();
  await page.keyboard.press('Shift+Tab');
  await expect(keep).toHaveAttribute('data-key', 'Tab');
  await expect(frame).toBeFocused();

  await anotherTab(page, true);
  await expect(keep).toHaveAttribute('data-paused', 'true');
  await anotherTab(page, false);
  const resume = page.getByRole('button', { name: 'Resume' });
  await expect(frame).toBeHidden();
  await expect(resume).toBeFocused();
  await page.keyboard.press('Shift+Tab');
  await expect(frame).not.toBeFocused();
  await expect(resume).not.toBeFocused();
  await resume.press('Enter');
  await expect(keep).toHaveAttribute('data-paused', 'false');
  await expect(frame).toBeFocused();
  await page.keyboard.press('2');
  await expect(keep).toHaveAttribute('data-key', '2');
});

test('a work is told whether the person prefers light or dark', async ({ page }) => {
  await serveWorks(page, origin, workPage(`
    const light = matchMedia('(prefers-color-scheme: light)');
    const say = () => document.body.dataset.scheme = light.matches ? 'light' : 'dark';
    light.onchange = say;
    say();
    player.ready();`));
  await page.goto('/artifacts/orbit/open');
  const frame = page.getByTestId('work-frame');
  // Playwright's own setting reaches a frame whatever the page says about it. What the page says is this.
  await expect(frame).toHaveCSS('color-scheme', 'light dark');
  await expect(frame.contentFrame().locator('body')).toHaveAttribute('data-scheme', 'light');
});

test('a game gets sound, the full screen and gamepads, and no window that would outlive it', async ({ page }) => {
  await serveWorks(page, origin, workPage(`
    const rights = ['autoplay', 'fullscreen', 'gamepad', 'picture-in-picture', 'camera', 'microphone', 'geolocation'];
    document.body.dataset.rights = rights.filter((right) => document.featurePolicy.allowsFeature(right)).join();
    player.ready();`));
  await page.goto('/artifacts/orbit/open');
  await expect(page.frameLocator('iframe').locator('body')).toHaveAttribute('data-rights', 'autoplay,fullscreen,gamepad');
});

test.describe('touch player', () => {
  test.use({ viewport: { width: 390, height: 844 }, hasTouch: true, isMobile: true });

  test('rotates and shows controls without moving the game or losing a turn', async ({ page }) => {
    await page.goto('/artifacts/orbit/open');
    const tab = page.getByRole('button', { name: /Ayrport controls/ });
    await expect(tab).toBeVisible();
    for (const [width, height] of [[844, 390], [320, 568], [740, 360], [390, 844]]) {
      await fillsScreen(page, width, height);
    }
    // Even beside the tab the centre of a right-edge chess square is tappable.
    const bounds = (await tab.boundingBox())!;
    const board = page.frameLocator('iframe').locator('body');
    await expect(board).toHaveAttribute('data-ready', '');
    await page.touchscreen.tap(390 - 24, bounds.y + bounds.height / 2);
    await expect(board).toHaveText('Move 1');
    await expect(tab).toHaveAccessibleName(/Saved to your account/);
    await tab.tap();
    await expect(page.getByTestId('save-status')).toContainText('Saved to your account');
    await expect(page.getByRole('link', { name: 'All artifacts' })).toBeVisible();
    await fillsScreen(page, 390, 844);
    await page.getByRole('button', { name: 'Move tab left' }).tap();
    await expect.poll(async () => (await tab.boundingBox())?.x).toBe(0);
    await tab.tap();
    await page.keyboard.press('Escape');
    await expect(page.getByRole('dialog')).toHaveCount(0);
    await tab.tap();
    await page.getByRole('button', { name: 'Use original 16:9 frame' }).tap();
    await expect(tab).toHaveCount(0);
    await page.getByRole('button', { name: 'Fill the player' }).tap();
    await fillsScreen(page, 390, 844);
    await expect(board).toHaveText('Move 1');
  });

  test('can return a landscape touch tablet to Fill without rotating', async ({ page }) => {
    await page.setViewportSize({ width: 1024, height: 768 });
    await page.goto('/artifacts/orbit/open');
    const tab = page.getByRole('button', { name: /Ayrport controls/ });
    await tab.tap();
    await page.getByRole('button', { name: 'Use original 16:9 frame' }).tap();
    await expect(tab).toHaveCount(0);
    const fill = page.getByRole('button', { name: 'Fill the player' });
    await expect(fill).toBeVisible();
    await fill.tap();
    await fillsScreen(page, 1024, 768);
    await expect(tab).toBeVisible();
  });

  test('keeps the safe viewport available in fallback fullscreen and warns on failed saves', async ({ page }) => {
    await page.addInitScript(() => {
      Object.defineProperty(Element.prototype, 'requestFullscreen', { value: undefined });
    });
    await page.route(services, route => route.fulfill({ status: 503, json: {} }));
    const cdp = await page.context().newCDPSession(page);
    await cdp.send('Emulation.setSafeAreaInsetsOverride', { insets: { top: 47, bottom: 34 } });
    await page.goto('/artifacts/orbit/open');
    const tab = page.getByRole('button', { name: /Ayrport controls/ });
    await expect(tab).toBeVisible();
    const frame = page.getByTestId('work-frame');
    await expect.poll(() => frame.boundingBox()).toEqual({ x: 0, y: 47, width: 390, height: 763 });
    await tab.tap();
    await page.getByRole('button', { name: 'Fullscreen', exact: true }).tap();
    await page.setViewportSize({ width: 844, height: 390 });
    await cdp.send('Emulation.setSafeAreaInsetsOverride', { insets: { left: 47, right: 47, bottom: 21 } });
    await expect.poll(() => frame.boundingBox()).toEqual({ x: 47, y: 0, width: 750, height: 369 });
    // The work is drawn by a process of its own: a tap is lost until it has drawn the new size.
    await expect.poll(() => page.frameLocator('iframe').locator('body').evaluate(() => new Promise(drawn =>
      requestAnimationFrame(() => requestAnimationFrame(() => drawn(innerWidth)))))).toBe(750);
    await page.touchscreen.tap(320, 150);
    await expect(tab).toHaveAccessibleName(/Not saved/);
    await tab.tap();
    await expect(page.getByTestId('save-status')).toHaveText('Not saved');
    await page.getByRole('button', { name: 'Exit fullscreen' }).tap();
    await tab.tap();
    await page.getByRole('link', { name: 'All artifacts' }).tap();
    await page.getByRole('button', { name: 'Stay' }).tap();
    await page.getByRole('button', { name: 'Close' }).tap();
    await expect(page.frameLocator('iframe').locator('body')).toHaveText('Move 1');
  });
});

test('a desktop frame returns to its original size after a small window', async ({ page }) => {
  await page.goto('/artifacts/orbit/open');
  const frame = page.getByTestId('work-frame');
  await expect(frame).toBeVisible();
  const initial = await frame.boundingBox();
  expect(initial!.width / initial!.height).toBeCloseTo(16 / 9, 1);
  await fillsScreen(page, 390, 844);
  await page.setViewportSize({ width: 1280, height: 720 });
  await expect.poll(() => frame.boundingBox()).toEqual(initial);
});

test('the whole title is readable at every size, and a save never moves the game', async ({ page }) => {
  const title = 'Wick Against the Rain';
  await page.route('**/api/works/orbit', route => route.fulfill({ json: { ...work, title } }));
  let saved = () => {};
  await page.route(services, async (route) => {
    await new Promise<void>(resolve => { saved = resolve; });
    await stored(route);
  });
  await page.goto('/artifacts/orbit/open');
  const heading = page.getByRole('heading', { name: title });
  const status = page.getByTestId('save-status');
  const frame = page.getByTestId('work-frame');
  await expect(status).toBeVisible();
  for (const [width, height] of [[1920, 970], [1440, 790], [1280, 720], [1366, 625], [1280, 590], [800, 900]]) {
    await page.setViewportSize({ width, height });
    // One line of it, with nothing cut off and nothing over it.
    await expect.poll(() => heading.evaluate((name) => {
      const box = name.getBoundingClientRect();
      const letters = document.createRange();
      letters.selectNodeContents(name.querySelector('bdi')!);
      return {
        cut: name.scrollWidth > name.clientWidth,
        lines: letters.getClientRects().length,
        covered: [...document.querySelectorAll('.player-heading :is(a, button, .player-save)')].filter((other) => {
          const o = other.getBoundingClientRect();
          return o.left < box.right && o.right > box.left && o.top < box.bottom - 1 && o.bottom > box.top + 1;
        }).length,
      };
    }), `${width}x${height}`).toEqual({ cut: false, lines: 1, covered: 0 });
    const place = await frame.boundingBox();
    expect(place!.y + place!.height, `${width}x${height}`).toBeLessThanOrEqual(height);
    await page.frameLocator('iframe').locator('body').click();
    await expect(status).toHaveText(/Saving/);
    expect(await frame.boundingBox()).toEqual(place);
    saved();
    await expect(status).toContainText('Saved to your account');
    expect(await frame.boundingBox()).toEqual(place);
  }
});

test.describe('the name on a phone', () => {
  test.use({ viewport: { width: 320, height: 568 }, hasTouch: true, isMobile: true });

  test('is whole in the controls and above the original frame', async ({ page }) => {
    const title = 'Wick Against the Rain';
    await page.route('**/api/works/orbit', route => route.fulfill({ json: { ...work, title } }));
    await page.goto('/artifacts/orbit/open');
    const heading = page.getByRole('heading', { name: title });
    const whole = () => heading.evaluate(name => name.clientWidth > 0 && name.scrollWidth <= name.clientWidth);
    await page.getByRole('button', { name: /Ayrport controls/ }).tap();
    await expect.poll(whole).toBe(true);
    await page.getByRole('button', { name: 'Use original 16:9 frame' }).tap();
    await expect(page.getByRole('dialog')).toHaveCount(0);
    for (const [width, height] of [[320, 568], [390, 844], [844, 390], [768, 1024]]) {
      await page.setViewportSize({ width, height });
      await expect.poll(whole, `${width}x${height}`).toBe(true);
      expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(width);
    }
  });
});
