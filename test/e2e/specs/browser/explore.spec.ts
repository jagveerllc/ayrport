import { expect, test, type Page } from '@playwright/test';
import { launchOf, serveWorks, workPage } from '../../lib/ayr.ts';
import { anotherTab, config, signedIn } from '../../lib/browser-app.ts';

const cards = ['Firefly', 'Night flight', 'Go for gold'].map((title, i) => ({
  workId: 'orbit',
  mode: 'challenge',
  workTitle: 'Orbit',
  workSlug: 'orbit',
  maker: { handle: 'ada' },
  previewId: String(i),
  preview: 'round-' + i,
  title,
  objective: 'Collect the blue sparks before the lights go out.',
  seconds: 20,
  cover: null,
  counts: { plays: 25, likes: 12, comments: 0 },
  liked: null,
  completed: false,
  discussionEnabled: true,
}));

/** The name of the preview on the card. Its frame has that of the whole title. */
const name = (page: Page) => page.locator('app-feed-caption').getByRole('heading');
const originOf = (preview: string) => `https://g-l${preview}.works.example.test`;

/** A round that can be won and lost. Its body says how it is run: whether it stands still, sounds, and how often it began. */
const round = workPage(`
  localStorage.starts = Number(localStorage.starts ?? 0) + 1;
  document.body.dataset.starts = localStorage.starts;
  player.follow(({ paused, sound, audible }) => Object.assign(document.body.dataset, {
    play: paused ? 'paused' : 'playing', audio: !sound ? 'muted' : audible ? 'playing' : 'paused',
  }));
  player.follow(({ audible }) => console.log(audible && navigator.userActivation.hasBeenActive ? 'sounds' : 'silent'));
  document.body.dataset.delegated = document.featurePolicy?.allowsFeature('autoplay');
  for (const button of document.querySelectorAll('button')) button.onclick = () => player.finished(button.value);
  player.ready();`, `<style>
    body { display: flex; align-items: center; justify-content: center; touch-action: none }
    button { padding: 10px }
  </style>
  <button value="won">Win</button><button value="lost">Lose</button>`);

/** The starts that the page asks for, and the ones among them that were only made ready. */
function starts(page: Page) {
  const asked: string[] = [];
  const ahead: string[] = [];
  page.on('request', (request) => {
    if (!request.url().endsWith('/launch')) return;
    const { preview, ahead: early } = request.postDataJSON();
    asked.push(preview);
    if (early) ahead.push(preview);
  });
  return { asked, ahead };
}
/** The previews whose own page was loaded: whose code runs. */
function running(page: Page) {
  const pages: string[] = [];
  page.on('request', (request) => {
    const { hostname, pathname, searchParams } = new URL(request.url());
    if (hostname.endsWith('.works.example.test') && pathname === '/index.html') pages.push(searchParams.get('preview')!);
  });
  return pages;
}

const fixtures=[...cards,{...cards[0],previewId:'3',preview:'round-3',title:'Orbit again'}];
async function device(page:Page,connection:Record<string,unknown>={},memory=8){
  await page.addInitScript(([settings,deviceMemory])=>{
    Object.defineProperty(navigator,'connection',{value:Object.assign(new EventTarget(),settings)});
    Object.defineProperty(navigator,'deviceMemory',{value:deviceMemory});
    Object.defineProperty(navigator,'hardwareConcurrency',{value:8});
  },[connection,memory] as const);
}
/** The browser knows a new frame of another origin as a target for touches only once it has drawn it. */
const drawn = (page: Page) => page.evaluate(() =>
  new Promise<void>((resolve) => requestAnimationFrame(() => requestAnimationFrame(() => resolve()))));
// A ready work can still be behind a slide. Wait for actual gameplay hit testing
// before sending touches into the cross-origin document.
async function waitForWorkInput(page: Page) {
  await expect(page.locator('html')).not.toHaveAttribute('data-explore-slide');
  await expect.poll(() => page.getByTestId('preview-frame').evaluate(element => {
    const { x, y, width, height } = element.getBoundingClientRect();
    return document.elementFromPoint(x + width / 2, y + height / 2) === element;
  })).toBe(true);
  await drawn(page);
}

async function swipe(page:Page,dy:number,x=120,y=285) {
  await drawn(page);
  const session=await page.context().newCDPSession(page);
  for(const [type,touchPoints] of [
    ['touchStart',[{x,y}]],
    ['touchMove',[{x,y:y+dy}]],
    ['touchEnd',[]],
  ] as const) {
    // The finger rests before it lifts. After a flick the browser takes the next tap for the end of its movement.
    if(type==='touchEnd')await page.waitForTimeout(100);
    await session.send('Input.dispatchTouchEvent',{type,touchPoints:[...touchPoints]});
  }
  await session.detach();
}
/** On what the app has below the game. */
async function swipeBelow(page: Page, dy: number) {
  const { x, y } = (await page.getByRole('heading', { level: 2 }).boundingBox())!;
  await swipe(page, dy, x + 20, y + 10);
}
// The system's own share sheet, with what the page last gave it.
async function shareSheet(page: Page) {
  await page.evaluate(() => {
    Object.assign(navigator, {
      canShare: () => true,
      share: async (data: unknown) => { Object.assign(window, { shared: data }); },
    });
  });
}
const shared = (page: Page) => page.evaluate(() => (window as unknown as { shared: unknown }).shared);

test.use({ viewport: { width: 390, height: 844 }, hasTouch: true, isMobile: true });

test.beforeEach(async ({ page }) => {
  await serveWorks(page, 'https://*.works.example.test', round);
  await page.route('**/api/**', (route) => {
    const path = new URL(route.request().url()).pathname;
    if (path === '/api/config') return route.fulfill({ json: config() });
    if (path === '/api/explore') return route.fulfill({ json: { items: cards, nextCursor: null } });
    if (path === '/api/works/orbit/previews') return route.fulfill({ json: cards });
    if (path === '/api/works/orbit/launch') {
      const { preview: id, ahead } = route.request().postDataJSON();
      expect(route.request().postDataJSON()).toEqual({ preview: id, ...(ahead && { ahead: true }) });
      const { mode, title, seconds } = fixtures.find(({ preview }) => preview === id)!;
      return route.fulfill({ json: launchOf(originOf(id), { preview: { id, mode, title, seconds } }) });
    }
    if (path.endsWith('/shown')) return route.fulfill({ status: 204 });
    if (path === '/api/works/orbit/comments') return route.fulfill({ json: {
      items: [], nextCursor: null, comments: 0, enabled: true, canManage: false,
    } });
    return route.fulfill({ json: [] });
  });
});

test('a free preview of a paid title plays without offering a locked Like action', async ({ page }) => {
  await page.route('**/api/explore?*', route => route.fulfill({ json: {
    items: cards.map(card => ({ ...card, purchase: { url: '', offers: [] }, discussionEnabled: false })),
    nextCursor: null,
  } }));
  await page.goto('/explore');
  await expect(name(page)).toHaveText('Firefly');
  await expect(page.getByTestId('full-title')).toHaveAttribute('href', '/u/ada/orbit');
  await expect(page.getByTestId('explore-like')).toHaveCount(0);
});

test('a guest autoplays, comments, advances on a win and swipes from the controls', async ({ page }) => {
  const pages = running(page);
  const reported: string[] = [];
  page.on('request', (request) => {
    if (request.url().includes('/launches/')) reported.push(request.url());
  });
  await page.goto('/explore');
  const frame = page.getByTestId('preview-frame');
  const body = frame.contentFrame().locator('body');
  await expect(frame).toHaveCount(1);
  await expect(body).toHaveAttribute('data-play', 'playing');
  await expect(name(page)).toHaveText('Firefly');
  await expect(frame).toHaveAttribute('sandbox', 'allow-scripts allow-same-origin allow-forms allow-pointer-lock');
  await expect(frame).toHaveAttribute('allow', "autoplay *; fullscreen *; gamepad *; picture-in-picture 'none'");
  await expect(page.getByTestId('full-title')).toHaveAttribute('href', '/u/ada/orbit/open');
  await expect(page.getByTestId('explore-like')).toContainText('12');
  expect(pages).toEqual(['round-0']);

  await page.getByTestId('explore-comments').tap();
  await expect(page.getByRole('dialog')).toHaveAccessibleName('Comments on Orbit');
  await expect(body).toHaveAttribute('data-play', 'paused');
  await page.getByRole('button', { name: 'Close' }).tap();
  await expect(body).toHaveAttribute('data-play', 'playing');
  await waitForWorkInput(page);
  await frame.contentFrame().getByRole('button', { name: 'Win' }).tap();
  await expect(name(page)).toHaveText('Night flight');
  await expect(page.getByText(/^Won in [\d.]+s$/)).toBeVisible();
  // The time it took goes with the link: the work that was won, not the one that follows.
  await shareSheet(page);
  await page.getByTestId('challenge-friend').tap();
  expect(await shared(page)).toEqual({
    title: 'Firefly · Orbit',
    text: expect.stringMatching(/^I won “Firefly” in [\d.]+ seconds\. Can you beat that\?$/),
    url: expect.stringMatching(/\/explore\?work=orbit&preview=round-0&beat=[\d.]+$/),
  });
  await page.getByTestId('explore-prev').tap();
  await expect(name(page)).toHaveText('Firefly');
  await expect(body).toHaveAttribute('data-play','playing');
  // A win counts only for somebody who is signed in.
  expect(reported.filter((url) => url.endsWith('/won'))).toEqual([]);

  await waitForWorkInput(page);
  const rail = (await page.getByTestId('explore-like').boundingBox())!;
  await page.mouse.move(rail.x + 20, rail.y + 20);
  await page.mouse.down();
  await page.mouse.move(rail.x + 20, rail.y - 110, { steps: 5 });
  await page.mouse.up();
  await expect(name(page)).toHaveText('Night flight');
  await expect(body).toHaveAttribute('data-play', 'playing');
  await page.getByTestId('explore-next').tap();
  await expect(name(page)).toHaveText('Go for gold');
  await page.getByTestId('explore-prev').tap();
  await expect(name(page)).toHaveText('Night flight');
  await expect(body).toHaveAttribute('data-play', 'playing');
  await expect(page).toHaveURL(/work=orbit&preview=round-1$/);
  expect(page.url()).not.toContain('ticket');
  await page.reload();
  await expect(name(page)).toHaveText('Night flight');
  await expect(body).toHaveAttribute('data-play', 'playing');
});

test('a guest reports a title: signing in comes back to it, and a copyright notice needs no account', async ({ page }) => {
  await page.goto('/explore');
  await expect(name(page)).toHaveText('Firefly');
  await page.getByTestId('explore-comments').tap();
  await page.getByRole('button', { name: 'Report this artifact' }).tap();
  const report = page.getByRole('dialog', { name: 'Report this artifact' });
  await expect(report.getByRole('button', { name: 'Sign in to report' })).toBeFocused();
  await expect(report.getByRole('link', { name: 'Write the email' })).toHaveAttribute(
    'href', /^mailto:help@example\.test\?subject=Copyright%20notice&body=.*title%20orbit/);
  // Signing in returns to the page's address, so that names the work.
  await expect(page).toHaveURL(/\/explore\?work=orbit&preview=round-0$/);
  await page.keyboard.press('Escape');
  await expect(report).toBeHidden();
  await expect(page.getByRole('dialog', { name: 'Comments on Orbit' })).toBeVisible();
});

test('controls stay in view outside gameplay on phone, landscape and desktop', async ({ page }) => {
  await page.route('**/api/explore?limit=8', route =>
    route.fulfill({ json: { items: [], nextCursor: 'more' } }));
  await page.goto('/explore');
  const frame = page.getByTestId('preview-frame');
  await expect(frame).toBeVisible();
  for (const [width, height] of [[320, 568], [390, 844], [768, 1024], [844, 390], [1024, 768], [1280, 800]]) {
    await page.setViewportSize({ width, height });
    const phone = width < 640;
    const controls = page.getByTestId('explore-controls');
    // Upright, a phone and a tablet have the pages in a bar below. A phone on its side has them in a menu.
    const tabs = page.getByTestId('tab-bar');
    const below = width < 1024 && height > 560;
    // On a phone the feed has the rest of the window.
    await expect(page.getByRole('banner')).toHaveCount(phone ? 0 : 1);
    await expect(tabs).toBeVisible({ visible: below });
    await expect(page.getByTestId('app-menu')).toBeVisible({ visible: width === 844 });
    if (width === 844) {
      await expect(page.getByRole('link', { name: 'Discover', exact: true })).toHaveCount(0);
    } else {
      const pages = page.getByRole('navigation', { name: 'Main' });
      await expect(pages.getByRole('link', { name: 'Discover' })).toBeVisible();
      await expect(pages.getByRole('link', { name: 'Explore' })).toHaveAttribute('aria-current', 'page');
    }
    const header = phone ? 0 : (await page.getByRole('banner').boundingBox())!.height;
    const feed = (await page.getByTestId('explore-feed').boundingBox())!;
    expect(feed.y).toBe(header);
    expect(feed.y + feed.height).toBe(below ? (await tabs.boundingBox())!.y : height);
    await expect(controls).toBeInViewport({ ratio: 0.99 });
    await expect(frame).toBeInViewport({ ratio: 0.99 });
    await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth)).toBe(width);
    const play = (await frame.boundingBox())!;
    expect(play.height).toBeGreaterThan(height * 0.5);
    const buttons = await controls.getByRole('button').all();
    for (const button of buttons) {
      const rect = (await button.boundingBox())!;
      expect(rect.width).toBeGreaterThanOrEqual(width < 352 ? 40 : 44);
      expect(rect.height).toBeGreaterThanOrEqual(44);
      expect(rect.y >= play.y + play.height - 1 || rect.x >= play.x + play.width - 1).toBe(true);
    }
  }
});

test('with a keyboard the buttons are on the way out of a game, and Page Down goes on from the header', async ({ page }) => {
  await page.route('**/api/explore?*', (route) => route.fulfill({ json: {
    items: cards.map((card) => ({ ...card, language: 'de' })), nextCursor: null,
  } }));
  await page.setViewportSize({ width: 1280, height: 800 });
  await page.goto('/explore');
  const frame = page.getByTestId('preview-frame');
  const body = frame.contentFrame().locator('body');
  await expect(body).toHaveAttribute('data-play', 'playing');
  await expect(frame).toHaveAttribute('title', 'Orbit');
  await expect(frame).toHaveAttribute('lang', 'de');
  await expect(name(page)).toHaveAttribute('lang', 'de');
  await body.getByRole('button', { name: 'Win' }).focus();
  await page.keyboard.press('Shift+Tab');
  await expect(page.getByTestId('explore-next')).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(name(page)).toHaveText('Night flight');
  await page.locator('header a').first().focus();
  await page.keyboard.press('PageDown');
  await expect(name(page)).toHaveText('Go for gold');
  await page.keyboard.press('PageUp');
  await expect(name(page)).toHaveText('Night flight');
});

test('a game that keeps the keyboard waits when the person comes back from another tab', async ({ page }) => {
  await page.goto('/explore');
  const frame = page.getByTestId('preview-frame');
  const body = frame.contentFrame().locator('body');
  await expect(body).toHaveAttribute('data-play', 'playing');
  await body.getByRole('button', { name: 'Win' }).focus();
  await anotherTab(page, true);
  await anotherTab(page, false);
  const resume = page.getByTestId('work-paused').getByRole('button', { name: 'Resume' });
  await expect(resume).toBeFocused();
  await expect(body).toHaveAttribute('data-play', 'paused');
  await expect(page.getByTestId('explore-pause')).toHaveAccessibleName('Resume');
  await page.keyboard.press('Shift+Tab');
  await expect(page.getByTestId('explore-next')).toBeFocused();
  await resume.press('Enter');
  await expect(body).toHaveAttribute('data-play', 'playing');
  await expect(frame).toBeFocused();
});

test('a game waits while the menu is open', async ({ page }) => {
  await page.setViewportSize({ width: 844, height: 390 });
  await page.goto('/explore');
  const body = page.getByTestId('preview-frame').contentFrame().locator('body');
  await expect(body).toHaveAttribute('data-play', 'playing');
  await page.getByTestId('app-menu').tap();
  await expect(body).toHaveAttribute('data-play', 'paused');
  await page.getByTestId('app-menu').tap();
  await expect(body).toHaveAttribute('data-play', 'playing');
});

test('home opens the catalog without executing a game, and the bar below leads to Explore and back', async ({ page }) => {
  await device(page, { saveData: true });
  const feedRequests: string[] = [];
  page.on('request', request => {
    if (/^\/api\/explore$|\/launch$/.test(new URL(request.url()).pathname)) feedRequests.push(request.url());
  });
  await page.goto('/');
  await expect(page).toHaveURL('/artifacts');
  await expect(page.getByRole('searchbox')).toBeVisible();
  expect(feedRequests).toEqual([]);

  const header = page.getByRole('banner');
  const tabs = page.getByTestId('tab-bar');
  await expect(tabs.getByRole('link')).toHaveText(['Discover', 'Collections', 'Explore', 'Studio']);
  await expect(tabs.getByRole('link', { name: 'Discover' })).toHaveAttribute('aria-current', 'page');
  await expect(header.getByTestId('sign-in')).toBeVisible();
  await tabs.getByRole('link', { name: 'Explore' }).tap();
  await expect(page).toHaveURL(/\/explore(\?work=orbit&preview=round-0)?$/);
  await expect(page.getByTestId('preview-frame')).toBeVisible();
  await tabs.getByRole('link', { name: 'Discover' }).tap();
  await expect(page).toHaveURL('/artifacts');
  await expect(page.getByRole('searchbox')).toBeVisible();
  await expect(page.getByTestId('preview-frame')).toHaveCount(0);
  await page.goBack();
  await expect(page.getByTestId('preview-frame')).toBeVisible();
  // On its side a phone keeps the bar on top, whose menu has the same pages.
  await page.setViewportSize({ width: 844, height: 390 });
  await expect(tabs).toBeHidden();
  const menu = header.getByRole('navigation', { name: 'Main' });
  await header.getByTestId('app-menu').tap();
  await expect(menu.getByRole('link', { name: 'Explore' })).toHaveAttribute('aria-current', 'page');
  await header.getByRole('link', { name: 'Ayrport home' }).tap();
  await expect(page).toHaveURL('/artifacts');
});

for (const pending of ['none', 'feed', 'start']) {
  test('home hands off the first shuffle and its first preview with pending ' + pending, async ({ page }) => {
    await device(page);
    let unblock!: () => void;
    const gate = new Promise<void>(resolve => { unblock = resolve; });
    let feeds = 0;
    const { asked, ahead } = starts(page);
    const pages = running(page);
    const shown: string[] = [];
    page.on('request', request => { if (request.url().endsWith('/shown')) shown.push(request.url()); });
    await page.route('**/api/explore?*', async route => {
      feeds++;
      if (pending === 'feed') await gate;
      await route.fulfill({ json: { items: [cards[1], cards[0], cards[2]], nextCursor: null } });
    });
    await page.route('**/api/works/orbit/launch', async route => {
      if (pending === 'start') await gate;
      await route.fallback();
    });
    const warm = page.waitForRequest(pending === 'feed' ? '**/api/explore?*' : '**/api/works/orbit/launch');
    await page.goto('/');
    await expect(page.getByRole('searchbox')).toBeVisible();
    await warm;
    if (pending !== 'feed') {
      const isolated = page.getByTestId('preview-ahead');
      await expect(isolated).toHaveCount(1);
      // Rendered, or its process would hardly run, but neither seen nor within reach.
      await expect(isolated).toHaveCSS('opacity', '0');
      expect(await isolated.evaluate(frame => !!frame.closest('[inert]'))).toBe(true);
      await expect(isolated).toHaveAttribute('sandbox', 'allow-scripts allow-same-origin allow-forms allow-pointer-lock');
    }
    await expect(page.getByTestId('preview-frame')).toHaveCount(0);
    // Its address is open. Nothing of the work runs there, and nobody counts it yet.
    expect(pages).toEqual([]);
    expect(shown).toEqual([]);
    await page.getByRole('link', { name: 'Explore' }).tap();
    await expect(page).toHaveURL(/\/explore/);
    unblock();
    const frame = page.getByTestId('preview-frame');
    await expect(name(page)).toHaveText('Night flight');
    await expect(frame.contentFrame().locator('body')).toHaveAttribute('data-play', 'playing');
    expect(feeds).toBe(1);
    expect(asked.filter(id => id === 'round-1')).toHaveLength(1);
    expect(pages.filter(id => id === 'round-1')).toHaveLength(1);
    await expect.poll(() => shown.length).toBe(ahead.includes('round-1') ? 1 : 0);
    await page.getByTestId('explore-next').tap();
    await expect(name(page)).toHaveText('Firefly');
  });
}

test('without state-preserving moves home fetches only the shuffle, then starts on demand', async ({ page }) => {
  await device(page);
  await page.addInitScript(() => Object.defineProperty(Element.prototype, 'moveBefore', { value: undefined }));
  const requests: string[] = [];
  page.on('request', request => requests.push(new URL(request.url()).pathname));
  const first = page.waitForResponse('**/api/explore?*');
  await page.goto('/artifacts');
  await first;
  expect(requests.some(path => path.endsWith('/launch'))).toBe(false);
  await page.getByRole('link', { name: 'Explore' }).tap();
  await expect(page.getByTestId('preview-frame').contentFrame().locator('body')).toHaveAttribute('data-play', 'playing');
  expect(requests.filter(path => path === '/api/explore')).toHaveLength(1);
});

test('empty Explore links back to the catalog', async ({ page }) => {
  await page.route('**/api/explore?*', (route) => route.fulfill({ json: { items: [], nextCursor: null } }));
  await page.goto('/explore');
  await expect(page.getByRole('link', { name: 'Browse the catalog' })).toHaveAttribute('href', '/');
});

test('a game like follows the viewer between its previews without relaunching the active one', async ({ page }) => {
  await signedIn(page);
  await page.route('**/api/workspaces', route => route.fulfill({ json: [
    { id: '1', slug: 'home', name: 'A very long personal workspace', kind: 'Personal', role: 'Owner',
      externalId: 'ws_1', entitlements: { tier: 'pro', features: [], limits: {}, included: true } },
  ] }));
  const writes: string[] = [];
  const pages = running(page);
  await page.route('**/api/works/orbit/like', route => {
    const method = route.request().method();
    writes.push(method);
    const liked = method === 'PUT';
    return route.fulfill({ json: { liked, likes: liked ? 13 : 12 } });
  });
  await page.goto('/explore');
  const frame = page.getByTestId('preview-frame');
  await expect(frame).toBeVisible();
  const like = page.getByTestId('explore-like');
  await like.tap();
  await expect(like).toHaveAttribute('aria-pressed', 'true');
  await expect(like).toHaveText('13');
  expect(pages).toEqual(['round-0']);
  await like.focus();
  await page.keyboard.press('PageDown');
  await expect(name(page)).toHaveText('Night flight');
  await expect(like).toHaveAttribute('aria-pressed', 'true');
  await like.tap();
  await expect(like).toHaveText('12');
  await page.getByTestId('explore-prev').tap();
  await expect(name(page)).toHaveText('Firefly');
  await expect(like).toHaveAttribute('aria-pressed', 'false');
  expect(writes).toEqual(['PUT', 'DELETE']);
  // A long name leaves room for the rest of the bar.
  await page.goto('/w/home');
  await expect(page.getByTestId('workspace-switcher')).toBeInViewport({ ratio: 0.99 });
  await expect(page.getByRole('link', { name: /^Notifications/ })).toBeInViewport({ ratio: 0.99 });
  await expect(page.getByTestId('user-menu')).toBeInViewport({ ratio: 0.99 });
  // Where no workspace matters, its name isn't in the way.
  await page.goto('/artifacts');
  await expect(page.getByTestId('user-menu')).toBeVisible();
  await expect(page.getByTestId('workspace-switcher')).toBeHidden();
});

test('a game keeps every touch on it, a swipe below it leads on, and sound starts with a tap', async ({ page }) => {
  await device(page, { saveData: true });
  // Looking into the frame counts as a person's touch there, so the game says itself whether it sounds.
  const said: string[] = [];
  page.on('console', message => said.push(message.text()));
  await page.goto('/explore');
  const frame = page.getByTestId('preview-frame');
  const body = frame.contentFrame().locator('body');
  const sound = page.getByTestId('explore-sound');
  await waitForWorkInput(page);
  await expect.poll(() => said).toContain('silent');
  expect(said).not.toContain('sounds');
  await page.touchscreen.tap(100, 200);
  await expect.poll(() => said).toContain('sounds');
  await expect(body).toHaveAttribute('data-delegated', 'true');
  await expect(sound).toHaveAccessibleName('Mute');
  await swipe(page, -152);
  await expect(name(page)).toHaveText('Firefly');
  await expect(body).toHaveAttribute('data-play', 'playing');

  await swipeBelow(page, -152);
  await expect(name(page)).toHaveText('Night flight');
  await waitForWorkInput(page);
  await sound.tap();
  await expect(body).toHaveAttribute('data-audio', 'muted');
  await page.getByTestId('explore-prev').tap();
  await expect(name(page)).toHaveText('Firefly');
  await expect(body).toHaveAttribute('data-audio', 'muted');
  await page.reload();
  await expect(sound).toHaveAccessibleName('Turn sound on');
  // Who lost can try again, or go on.
  await waitForWorkInput(page);
  await body.getByRole('button', { name: 'Lose' }).tap();
  const lost = page.getByTestId('round-result');
  await expect(lost).toContainText('Round lost');
  await expect(lost.getByRole('button', { name: 'Try again' })).toBeVisible();
  await expect(name(page)).toHaveText('Firefly');
  await lost.getByRole('button', { name: 'Next' }).tap();
  await expect(name(page)).toHaveText('Night flight');
  await waitForWorkInput(page);
  await body.getByRole('button', { name: 'Win' }).tap();
  await expect(name(page)).toHaveText('Go for gold');
  await waitForWorkInput(page);
  await body.getByRole('button', { name: 'Win' }).tap();
  await expect(name(page)).toHaveText('Firefly');
  await page.getByTestId('explore-prev').tap();
  await expect(name(page)).toHaveText('Go for gold');
  await expect(body).toHaveAttribute('data-play', 'playing');
});

test('a preview that may not be loaded early starts with its card, and one without sound has no button for it', async ({ page }) => {
  // Even a device with room for it must not start these before somebody gets there.
  await device(page, { downlink: 12, rtt: 30 });
  const { asked } = starts(page);
  await page.route('**/api/explore?*', route => route.fulfill({ json: {
    items: cards.map(card => ({ ...card, mode: 'excerpt', warmupAllowed: false })), nextCursor: null,
  } }));
  await page.route('**/api/works/orbit/launch', route => {
    const { preview: id } = route.request().postDataJSON();
    return route.fulfill({ json: launchOf(originOf(id), {
      preview: { id, mode: 'excerpt', title: id, seconds: 20 }, contents: { display: { sound: 'none' } },
    }) });
  });
  await page.goto('/explore');
  await expect(name(page)).toHaveText('Firefly');
  await expect(page.getByTestId('explore-pause')).toBeEnabled();
  await expect(page.getByTestId('explore-sound')).toHaveCount(0);
  // The feed waits a moment before it loads ahead.
  await page.waitForTimeout(500);
  await expect(page.getByTestId('preview-ahead')).toHaveCount(0);
  expect(asked).toEqual(['round-0']);
  await page.getByTestId('explore-next').tap();
  await expect(name(page)).toHaveText('Night flight');
  await expect(page.getByTestId('explore-pause')).toBeEnabled();
  expect(asked).toEqual(['round-0', 'round-1']);
});

for (const [kind, settings, memory, ready] of [
  ['much memory', {}, 8, 'started'],
  ['less memory', {}, 4, 'let in'],
  ['a slow connection', { downlink: 0.7 }, 8, 'nothing'],
  ['data to save', { saveData: true }, 8, 'nothing'],
] as const) {
  test(`with ${kind} the next preview is ${ready} ahead, and starts once`, async ({ page }) => {
    await device(page, settings, memory);
    const { asked, ahead } = starts(page);
    const pages = running(page);
    const shown = page.waitForRequest('**/launches/launch-round-1/shown', { timeout: ready === 'nothing' ? 1 : 10_000 })
      .then(() => true, () => false);
    await page.route('**/api/explore?*', route => route.fulfill({ json: { items: fixtures, nextCursor: null } }));
    await page.goto('/explore');
    const frame = page.getByTestId('preview-frame');
    const body = frame.contentFrame().locator('body');
    await expect(body).toHaveAttribute('data-play', 'playing');
    await page.waitForTimeout(500);
    const next = page.getByTestId('preview-ahead');
    await expect(next).toHaveCount(ready === 'nothing' ? 0 : 1);
    if (ready === 'started') {
      // It waits at its first picture, out of sight and silent.
      await expect(next.contentFrame().locator('body')).toHaveAttribute('data-play', 'paused');
      await expect(next).toHaveCSS('opacity', '0');
    }
    expect(ahead).toEqual(ready === 'nothing' ? [] : ['round-1']);
    expect(pages).toEqual(ready === 'started' ? ['round-0', 'round-1'] : ['round-0']);
    await page.getByTestId('explore-next').tap();
    await expect(name(page)).toHaveText('Night flight');
    await expect(body).toHaveAttribute('data-play', 'playing');
    await expect(body).toHaveAttribute('data-starts', '1');
    expect(await shown).toBe(ready !== 'nothing');
    expect(asked.filter(id => id === 'round-1')).toHaveLength(1);
    await expect(frame).toHaveCount(1);
  });
}

test('the only challenge there is stays playable and can restart on the same start', async ({ page }) => {
  const { asked } = starts(page);
  await page.route('**/api/explore?*', route => route.fulfill({ json: { items: [cards[0]], nextCursor: null } }));
  await page.goto('/explore');
  const frame = page.getByTestId('preview-frame');
  const body = frame.contentFrame().locator('body');
  await expect(body).toHaveAttribute('data-play', 'playing');
  await expect(page.getByTestId('explore-next')).toBeDisabled();
  await body.getByRole('button', { name: 'Win' }).press('Enter');
  await page.getByRole('button', { name: 'Replay' }).tap();
  await expect(body).toHaveAttribute('data-starts', '2');
  await expect(body).toHaveAttribute('data-play', 'playing');
  await expect(frame).toHaveCount(1);
  expect(asked).toEqual(['round-0']);
});

// Freeze midway so both snapshots participate even on a busy renderer.
const holdSlide = (page: Page) => page.addStyleTag({ content: `
  ::view-transition-old(explore-deck), ::view-transition-new(explore-deck) {
    animation-play-state: paused !important;
    animation-delay: -80ms !important;
  }` });

test('going on overtakes a preview that is being made ready, and skipping it stops it', async ({ page }) => {
  await device(page);
  let release!: () => void;
  const gate = new Promise<void>(accept => { release = accept; });
  await page.route('**/api/works/orbit/launch', async route => {
    if (route.request().postDataJSON().preview === 'round-1') await gate;
    await route.fallback();
  });
  const pages = running(page);
  const started = page.waitForRequest(request => request.url().endsWith('/launch') &&
    request.postDataJSON().preview === 'round-1');
  await page.goto('/explore');
  await started;
  const hold = await holdSlide(page);
  await page.getByTestId('explore-next').tap();
  await expect(page.getByRole('heading', { name: 'Night flight' })).toBeVisible();
  await swipe(page, -175);
  const frame = page.getByTestId('preview-frame');
  await expect(name(page)).toHaveText('Go for gold');
  await hold.evaluate(node => { node.parentNode?.removeChild(node); });
  release();
  await expect(frame.contentFrame().locator('body')).toHaveAttribute('data-play', 'playing');
  expect(pages.filter(id => id !== 'round-2')).toEqual(['round-0']);
  await page.getByTestId('explore-prev').press('Enter');
  await expect(name(page)).toHaveText('Night flight');
  await expect(frame).toBeVisible();
});

test('a win of somebody who went on at once is still kept, on the card before', async ({ page }) => {
  await signedIn(page);
  await device(page, { saveData: true });
  const { mode, title, seconds } = cards[0]!;
  await page.route('**/api/works/orbit/launch', route => route.request().postDataJSON().preview === 'round-0'
    ? route.fulfill({ json: launchOf(originOf('round-0'), { canSave: true, preview: { id: 'round-0', mode, title, seconds } }) })
    : route.fallback());
  let writes = 0;
  let release!: () => void;
  const gate = new Promise<void>(accept => { release = accept; });
  await page.route('**/launches/launch-round-0/won', async route => {
    writes++;
    expect(route.request().postData()).toBeNull();
    await gate;
    await route.fulfill({ json: { previewId: '0', completed: true, firstWin: true } });
  });
  await page.goto('/explore');
  const frame = page.getByTestId('preview-frame');
  const body = frame.contentFrame().locator('body');
  await expect(body).toHaveAttribute('data-play', 'playing');
  await waitForWorkInput(page);
  await body.getByRole('button', { name: 'Win' }).tap();
  await expect.poll(() => writes).toBe(1);
  // The game shows its own end for a moment, and the feed waits for it.
  await expect(name(page)).toHaveText('Firefly');
  await page.getByTestId('explore-next').tap();
  await expect(name(page)).toHaveText('Night flight');
  release();
  await expect(page.getByText('Completed', { exact: true })).toHaveCount(0);
  await page.getByTestId('explore-prev').tap();
  await expect(page.getByText('Completed', { exact: true })).toBeVisible();
  expect(writes).toBe(1);
});

test('the next card comes by itself after a win, without a result over it', async ({ page }) => {
  await page.goto('/explore');
  const frame = page.getByTestId('preview-frame');
  const body = frame.contentFrame().locator('body');
  await expect(body).toHaveAttribute('data-play', 'playing');
  await waitForWorkInput(page);
  await body.getByRole('button', { name: 'Win' }).tap();
  await expect(name(page)).toHaveText('Night flight');
  await expect(body).toHaveAttribute('data-play', 'playing');
  await expect(page.getByTestId('round-result')).toHaveCount(0);
});

test('a friend’s time waits for an answer: lose, try again, win and send it back', async ({ page }) => {
  await page.goto('/explore?work=orbit&preview=round-1&beat=599');
  const frame = page.getByTestId('preview-frame');
  const body = frame.contentFrame().locator('body');
  const result = page.getByTestId('round-result');
  await expect(name(page)).toHaveText('Night flight');
  await expect(page.getByText('Beat 599 seconds')).toBeVisible();
  await expect(body).toHaveAttribute('data-play', 'playing');
  await waitForWorkInput(page);
  await body.getByRole('button', { name: 'Lose' }).tap();
  await expect(result).toContainText('Round lost');
  await expect(result).toContainText('The time to beat is 599 seconds.');
  await expect(result).toBeFocused();
  await expect(result.getByRole('button', { name: 'Challenge a friend' })).toHaveCount(0);
  await result.getByRole('button', { name: 'Try again' }).tap();
  await expect(body).toHaveAttribute('data-starts', '2');
  await expect(result).toHaveCount(0);
  // The result stays until the player goes on.
  await waitForWorkInput(page);
  await body.getByRole('button', { name: 'Win' }).tap();
  await expect(result).toContainText(/You won in [\d.]+ seconds/);
  await expect(result).toContainText('That beats 599 seconds.');
  await expect(name(page)).toHaveText('Night flight');
  await shareSheet(page);
  await result.getByRole('button', { name: 'Challenge a friend' }).tap();
  expect(await shared(page)).toMatchObject({
    url: expect.stringMatching(/\/explore\?work=orbit&preview=round-1&beat=[\d.]+$/),
  });
  await result.getByRole('button', { name: 'Next' }).tap();
  await expect(name(page)).not.toHaveText('Night flight');
  await expect(result).toHaveCount(0);
  await expect(page).not.toHaveURL(/beat=/);
});

test('today’s challenge starts from the catalog and its days in a row are kept in the browser', async ({ page }) => {
  await page.addInitScript(() => localStorage.setItem('ayrport.explore.daily',
    localStorage.getItem('ayrport.explore.daily') ?? '{"day":"2026-12-21","days":4}'));
  await page.route('**/api/explore/daily', route => route.fulfill({
    json: { day: '2026-12-22', challenge: cards[2] },
  }));
  await page.goto('/artifacts');
  const panel = page.getByTestId('daily-challenge');
  await expect(panel).toContainText('Today’s challenge, 4 days in a row');
  await panel.tap();
  await expect(page).toHaveURL('/explore?daily=1');
  const frame = page.getByTestId('preview-frame');
  const body = frame.contentFrame().locator('body');
  await expect(name(page)).toHaveText('Go for gold');
  await expect(body).toHaveAttribute('data-play', 'playing');
  await waitForWorkInput(page);
  await body.getByRole('button', { name: 'Win' }).tap();
  await expect(page.getByTestId('round-result')).toContainText('5 days in a row');
  await page.goto('/artifacts');
  await expect(panel).toContainText('Today’s challenge, Won, 5 days in a row');
});

test('swipes slide the outgoing and incoming cards in opposite travel directions on back', async ({ page }) => {
  await device(page, { saveData: true });
  await page.goto('/explore');
  const frame = page.getByTestId('preview-frame');
  await expect(frame).toBeVisible();
  for (const direction of [1, -1]) {
    const hold = await holdSlide(page);
    await swipeBelow(page, -148 * direction);
    await expect(name(page)).toHaveText(direction === 1 ? 'Night flight' : 'Firefly');
    const offsets = () => page.evaluate(() => ['old', 'new'].map(which => {
      const style = getComputedStyle(document.documentElement, '::view-transition-' + which + '(explore-deck)');
      return new DOMMatrix(style.transform === 'none' ? '' : style.transform).m42;
    }));
    await expect.poll(async () => (await offsets())[0] * direction).toBeLessThan(-50);
    expect((await offsets())[1] * direction).toBeGreaterThan(50);
    await expect(frame).toHaveCount(1);
    await hold.evaluate(node => { node.parentNode?.removeChild(node); });
    await expect(page.locator('html')).not.toHaveAttribute('data-explore-slide');
    await expect(frame).toBeVisible();
  }
});

test('reduced motion skips the slide, including when auto-advancing', async ({ page }) => {
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await page.addInitScript(() => {
    document.startViewTransition = () => { throw new Error('unexpected motion'); };
  });
  await page.goto('/explore');
  const frame = page.getByTestId('preview-frame');
  await waitForWorkInput(page);
  await frame.contentFrame().getByRole('button', { name: 'Win' }).tap();
  await expect(name(page)).toHaveText('Night flight');
  await page.getByTestId('explore-prev').tap();
  await expect(name(page)).toHaveText('Firefly');
});

test('poster fallback never runs a second game or blocks rapid navigation', async ({ page }) => {
  await page.addInitScript(() => Object.defineProperty(document, 'startViewTransition', { value: undefined }));
  await page.goto('/explore');
  const frame = page.getByTestId('preview-frame');
  await expect(frame).toBeVisible();
  // At once: a key that comes just as the next work takes the keyboard focus can reach neither of them.
  await page.getByTestId('explore-next').evaluate((next: HTMLElement) => {
    next.click();
    next.dispatchEvent(new KeyboardEvent('keydown', { key: 'PageDown', bubbles: true }));
  });
  await expect(name(page)).toHaveText('Go for gold');
  await expect(page.locator('iframe:not([hidden])')).toHaveCount(1);
  await page.keyboard.press('PageUp');
  await expect(name(page)).toHaveText('Night flight');
  await expect(frame).toBeVisible();
});
