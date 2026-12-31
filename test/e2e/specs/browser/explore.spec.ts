import { expect, test, type Page } from '@playwright/test';
import { config, signedIn } from '../../lib/browser-app.ts';

const cards = ['Firefly', 'Night flight', 'Go for gold'].map((title, i) => ({
  gameId: 'orbit',
  kind: 'game',
  mode: 'challenge',
  entry:'project',
  gameTitle: 'Orbit',
  gameletId: String(i),
  revisionId: 'revision-' + i,
  title,
  objective: 'Collect the blue sparks before the lights go out.',
  durationSeconds: 20,
  cover: null,
  counts: { plays: 25, likes: 12, comments: 0 },
  liked: null,
  completed: false,
  discussionEnabled: true,
}));

// Separate cross-origin ticket pages. Only the inert bootstrap can transfer the
// package. Publisher code starts after the verified host promotes that exact frame.
const envelope = `
  const p=new URLSearchParams(location.hash.slice(1));
  const origin=p.get('ayrport_origin');
  const nonce=p.get('ayrport_nonce');
  function emit(event,payload={},transfer=[]) {
    parent.postMessage({type:'ayrport.gamelet.v1',event,nonce,payload},origin,transfer);
  }
  function listen(fn) {
    addEventListener('message',({source,origin:sender,data})=>{
      if (source===parent&&sender===origin&&data.nonce===nonce&&data.type==='ayrport.gamelet.v1')fn(data);
    });
  }
`;
const bootstrap = `<script>
  ${envelope}
  const start=()=>location.replace('/game.html#'+p.toString());
  if(p.get('ayrport_prefetch')==='1'){
    fetch('/index.pck').then(response=>response.arrayBuffer()).then(bytes=>{
      listen(data=>{if(data.event==='activate')start()});
      p.set('ayrport_package','1');
      emit('warmed',{bytes},[bytes]);
    });
  } else start();
</script>`;
const gamelet = `
  <style>body{display:flex;align-items:center;justify-content:center;background:#114251;color:white;margin:0;touch-action:none}button{padding:10px}</style>
  <body>
  <button onclick="emit('completed',{outcome:'won'});emit('next')">Win</button>
  <button onclick="emit('completed',{outcome:'lost'})">Lose</button>
  <button onclick="emit('completed',{outcome:'timeout'})">Time</button>
  <script>
    ${envelope}
    let initialized=false, muted=false, unlocked=false, start;
    const audio=()=>{
      const state=muted?'muted':unlocked?'playing':'blocked';
      document.body.dataset.audio=state;
      emit('audioState',{state});
    };
    let resolvePackage;
    const pack=p.get('ayrport_package')?
      new Promise(resolve=>{resolvePackage=resolve;emit('package')}):
      fetch('/index.pck').then(r=>r.arrayBuffer());
    listen(async(data)=>{
      if(data.event==='package')resolvePackage(data.payload.bytes);
      if(data.event==='initialize'&&data.payload.autoplay&&!initialized) {
        initialized=true;
        muted=data.payload.muted;
        emit('loading',{fraction:.37});
        const dataBytes=await pack;
        if(new TextDecoder().decode(dataBytes)!=='asset')return emit('error');
        document.body.dataset.play=data.payload.paused?'paused':'playing';
        document.body.dataset.delegated=String(document.featurePolicy.allowsFeature('autoplay'));
        emit('ready',{audio:true});
        emit('started');
        audio();
      }
      if(data.event==='mute'){muted=data.payload.muted;audio()}
      if(data.event==='stay')document.body.dataset.navigation='stayed';
      if(data.event==='pause')document.body.dataset.play='paused';
      if(data.event==='resume')document.body.dataset.play='playing';
      if(data.event==='restart')document.body.dataset.restarted='yes';
    });
    // The live game forwards page keys after the host hands over keyboard focus.
    addEventListener('keydown', e => {
      if (e.key === 'PageUp' || e.key === 'PageDown') {
        e.preventDefault();
        emit(e.key === 'PageUp' ? 'previous' : 'next');
      }
    });
    addEventListener('reward',()=>emit('result',{outcome:'won'}));
    addEventListener('pointerdown',e=>{if(!e.isTrusted)return;start=e;unlocked=true;audio()});
    addEventListener('pointerup',e=>{
      const dy=e.clientY-start.clientY;
      if(Math.abs(dy)>90&&Math.abs(dy)>Math.abs(e.clientX-start.clientX)*1.5){
        emit(dy<0?'next':'previous');
      }
    });
  </script>
`;

const fixtures=[...cards,{...cards[0],gameletId:'3',title:'Orbit again',revisionId:'revision-3'}];
async function device(page:Page,connection:Record<string,unknown>={},memory=8){
  await page.addInitScript(([settings,deviceMemory])=>{
    Object.defineProperty(navigator,'connection',{value:Object.assign(new EventTarget(),settings)});
    Object.defineProperty(navigator,'deviceMemory',{value:deviceMemory});
    Object.defineProperty(navigator,'hardwareConcurrency',{value:8});
  },[connection,memory] as const);
}
// A ready game can still be behind a slide. Wait for actual gameplay hit testing
// before sending touches into the cross-origin document.
async function waitForGameInput(page: Page) {
  await expect(page.locator('html')).not.toHaveAttribute('data-explore-slide');
  await expect.poll(() => page.getByTestId('gamelet-frame').evaluate(element => {
    const { x, y, width, height } = element.getBoundingClientRect();
    return document.elementFromPoint(x + width / 2, y + height / 2) === element;
  })).toBe(true);
}

async function swipe(page:Page,dy:number,dx=0) {
  // Wait for the cross-origin compositor to expose its new input target.
  await page.evaluate(()=>new Promise<void>(resolve=>requestAnimationFrame(()=>requestAnimationFrame(()=>resolve()))));
  const session=await page.context().newCDPSession(page);
  const x=120,y=285;
  for(const [type,touchPoints] of [
    ['touchStart',[{x,y}]],
    ['touchMove',[{x:x+dx,y:y+dy}]],
    ['touchEnd',[]],
  ] as const) {
    await session.send('Input.dispatchTouchEvent',{type,touchPoints:[...touchPoints]});
  }
  await session.detach();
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
  await page.route('https://*.example.test/**', route=>{
    const path=new URL(route.request().url()).pathname;
    if(path==='/index.pck')return route.fulfill({contentType:'application/octet-stream',body:'asset'});
    return route.fulfill({contentType:'text/html',body:path==='/game.html'?gamelet:bootstrap});
  });
  await page.route('**/api/**', (route) => {
    const path = new URL(route.request().url()).pathname;
    if (path === '/api/config') return route.fulfill({ json: config() });
    if (path === '/api/explore') return route.fulfill({ json: { items: cards, nextCursor: null } });
    if (path === '/api/games/orbit/gamelets') return route.fulfill({ json: cards });
    if (path.endsWith('/launch')) {
      const id = path.split('/').at(-2);
      expect(route.request().postDataJSON()).toEqual({ revisionId: 'revision-' + id, preview: false });
      return route.fulfill({ json: {
        launchId: 'test-' + id, mode: 'challenge',
        entry:'project', packageBytes:5,expiresAt:new Date(Date.now()+60000).toISOString(),
        contentOrigin: 'https://frame-'+id+'.example.test',
        embedUrl: 'https://frame-'+id+'.example.test/__gamelet#ticket=test',
        bridgeNonce: 'test_nonce_0123456789',
        canSave: false,
      } });
    }
    if (path === '/api/games/orbit/comments') return route.fulfill({ json: {
      items: [], nextCursor: null, comments: 0, enabled: true, canManage: false,
    } });
    return route.fulfill({ json: [] });
  });
});

test('a free gamelet on a paid title plays without offering a locked Like action', async ({ page }) => {
  await page.route('**/api/explore?*', route => route.fulfill({ json: {
    items: cards.map(card => ({ ...card, purchase: { url: '', offers: [] }, discussionEnabled: false })),
    nextCursor: null,
  } }));
  await page.goto('/explore');
  await expect(page.getByTestId('gamelet-frame')).toHaveAttribute('title', 'Firefly');
  await expect(page.getByTestId('full-title')).toHaveAttribute('href', '/artifacts/orbit');
  await expect(page.getByTestId('explore-like')).toHaveCount(0);
});

test('a guest autoplays, comments, advances on a win and swipes from the controls', async ({ page }) => {
  const launches: string[] = [];
  const saves: string[] = [];
  page.on('request', (request) => {
    if (request.url().endsWith('/game.html')) launches.push(request.url());
    if (request.url().endsWith('/complete')) saves.push(request.url());
  });
  await page.goto('/explore');
  const frame = page.getByTestId('gamelet-frame');
  const body = frame.contentFrame().locator('body');
  await expect(frame).toHaveCount(1);
  await expect(body).toHaveAttribute('data-play', 'playing');
  await expect(frame).toHaveAttribute('title', 'Firefly');
  await expect(frame).toHaveAttribute('sandbox', 'allow-scripts allow-same-origin');
  await expect(page.getByTestId('full-title')).toHaveAttribute('href', '/artifacts/orbit/open');
  await expect(page.getByTestId('explore-like')).toContainText('12');
  expect(launches).toHaveLength(1);

  await page.getByTestId('explore-comments').tap();
  await expect(page.getByRole('dialog')).toHaveAccessibleName('Comments on Orbit');
  await expect(body).toHaveAttribute('data-play', 'paused');
  await page.getByRole('button', { name: 'Close' }).tap();
  await expect(body).toHaveAttribute('data-play', 'playing');
  await frame.contentFrame().getByRole('button', { name: 'Win' }).tap();
  await expect(frame).toHaveAttribute('title','Night flight');
  await expect(page.getByText(/^Won in [\d.]+s$/)).toBeVisible();
  // The time it took goes with the link: the game that was won, not the one that follows.
  await shareSheet(page);
  await page.getByTestId('challenge-friend').tap();
  expect(await shared(page)).toEqual({
    title: 'Firefly · Orbit',
    text: expect.stringMatching(/^I won “Firefly” in [\d.]+ seconds\. Can you beat that\?$/),
    url: expect.stringMatching(/\/explore\?game=orbit&gamelet=0&beat=[\d.]+$/),
  });
  await page.getByTestId('explore-prev').tap();
  await expect(frame).toHaveAttribute('title','Firefly');
  await expect(body).toHaveAttribute('data-play','playing');
  expect(saves).toEqual([]);

  const rail = (await page.getByTestId('explore-like').boundingBox())!;
  await page.mouse.move(rail.x + 20, rail.y + 20);
  await page.mouse.down();
  await page.mouse.move(rail.x + 20, rail.y - 110, { steps: 5 });
  await page.mouse.up();
  await expect(frame).toHaveAttribute('title', 'Night flight');
  await expect(body).toHaveAttribute('data-play', 'playing');
  await page.getByTestId('explore-next').tap();
  await expect(frame).toHaveAttribute('title', 'Go for gold');
  await page.getByTestId('explore-prev').tap();
  await expect(frame).toHaveAttribute('title', 'Night flight');
  await expect(body).toHaveAttribute('data-play', 'playing');
  await expect(page).toHaveURL(/game=orbit&gamelet=1$/);
  expect(page.url()).not.toContain('ticket');
  await page.reload();
  await expect(frame).toHaveAttribute('title', 'Night flight');
  await expect(body).toHaveAttribute('data-play', 'playing');
});

test('a guest reports a title: signing in comes back to it, and a copyright notice needs no account', async ({ page }) => {
  await page.goto('/explore');
  await expect(page.getByTestId('gamelet-frame')).toHaveAttribute('title', 'Firefly');
  await page.getByTestId('explore-comments').tap();
  await page.getByRole('button', { name: 'Report this artifact' }).tap();
  const report = page.getByRole('dialog', { name: 'Report this artifact' });
  await expect(report.getByRole('button', { name: 'Sign in to report' })).toBeFocused();
  await expect(report.getByRole('link', { name: 'Write the email' })).toHaveAttribute(
    'href', /^mailto:help@example\.test\?subject=Copyright%20notice&body=.*title%20orbit/);
  // Signing in returns to the page's address, so that names the game.
  await expect(page).toHaveURL(/\/explore\?game=orbit&gamelet=0$/);
  await page.keyboard.press('Escape');
  await expect(report).toBeHidden();
  await expect(page.getByRole('dialog', { name: 'Comments on Orbit' })).toBeVisible();
});

test('controls stay in view outside gameplay on phone, landscape and desktop', async ({ page }) => {
  await page.route('**/api/explore?limit=8', route =>
    route.fulfill({ json: { items: [], nextCursor: 'more' } }));
  await page.goto('/explore');
  const frame = page.getByTestId('gamelet-frame');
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

test('a game waits while the menu is open', async ({ page }) => {
  await page.setViewportSize({ width: 844, height: 390 });
  await page.goto('/explore');
  const body = page.getByTestId('gamelet-frame').contentFrame().locator('body');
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
  await expect(page).toHaveURL(/\/explore(\?game=orbit&gamelet=0)?$/);
  await expect(page.getByTestId('gamelet-frame')).toBeVisible();
  await tabs.getByRole('link', { name: 'Discover' }).tap();
  await expect(page).toHaveURL('/artifacts');
  await expect(page.getByRole('searchbox')).toBeVisible();
  await expect(page.getByTestId('gamelet-frame')).toHaveCount(0);
  await page.goBack();
  await expect(page.getByTestId('gamelet-frame')).toBeVisible();
  // On its side a phone keeps the bar on top, whose menu has the same pages.
  await page.setViewportSize({ width: 844, height: 390 });
  await expect(tabs).toBeHidden();
  const menu = header.getByRole('navigation', { name: 'Main' });
  await header.getByTestId('app-menu').tap();
  await expect(menu.getByRole('link', { name: 'Explore' })).toHaveAttribute('aria-current', 'page');
  await header.getByRole('link', { name: 'Ayrport home' }).tap();
  await expect(page).toHaveURL('/artifacts');
});

for (const pending of ['none', 'feed', 'package']) {
  test('home hands off the first shuffle and package with pending ' + pending, async ({ page }) => {
    await device(page);
    let unblock!: () => void;
    const gate = new Promise<void>(resolve => { unblock = resolve; });
    let feeds = 0;
    const assets: string[] = [];
    page.on('request', request => assets.push(new URL(request.url()).pathname));
    await page.route('**/api/explore?*', async route => {
      feeds++;
      if (pending === 'feed') await gate;
      await route.fulfill({ json: { items: [cards[1], cards[0], cards[2]], nextCursor: null } });
    });
    await page.route('https://frame-1.example.test/index.pck', async route => {
      if (pending === 'package') await gate;
      await route.fulfill({ contentType: 'application/octet-stream', body: 'asset' });
    });
    const warm = page.waitForRequest(pending === 'feed' ? '**/api/explore?*' : '**/index.pck');
    await page.goto('/');
    await expect(page.getByRole('searchbox')).toBeVisible();
    await warm;
    if (pending !== 'feed') {
      const isolated = page.getByTestId('gamelet-preload');
      await expect(isolated).toHaveCount(1);
      // Rendered, or its process would hardly run, but neither seen nor within reach.
      await expect(isolated).toHaveCSS('opacity', '0');
      expect(await isolated.evaluate(frame => !!frame.closest('[inert]'))).toBe(true);
      await expect(isolated).toHaveAttribute('sandbox', 'allow-scripts allow-same-origin');
    }
    await expect(page.getByTestId('gamelet-frame')).toHaveCount(0);
    expect(assets).not.toContain('/game.html');
    expect(assets.some(url => url.endsWith('/complete'))).toBe(false);
    await page.getByRole('link', { name: 'Explore' }).tap();
    await expect(page).toHaveURL(/\/explore/);
    unblock();
    const frame = page.getByTestId('gamelet-frame');
    await expect(frame).toHaveAttribute('title', 'Night flight');
    await expect(frame.contentFrame().locator('body')).toHaveAttribute('data-play', 'playing');
    expect(feeds).toBe(1);
    expect(assets.filter(url => url.endsWith('/gamelets/1/launch'))).toHaveLength(1);
    expect(assets.filter(url => url === '/game.html')).toHaveLength(1);
    expect(assets.filter(url => url === '/index.pck')).toHaveLength(1);
    await page.getByTestId('explore-next').tap();
    await expect(frame).toHaveAttribute('title', 'Firefly');
  });
}

test('without state-preserving moves home fetches only the shuffle, then launches on demand', async ({ page }) => {
  await device(page);
  await page.addInitScript(() => Object.defineProperty(Element.prototype, 'moveBefore', { value: undefined }));
  const requests: string[] = [];
  page.on('request', request => requests.push(new URL(request.url()).pathname));
  const first = page.waitForResponse('**/api/explore?*');
  await page.goto('/artifacts');
  await first;
  expect(requests.some(path => path.endsWith('/launch'))).toBe(false);
  await page.getByRole('link', { name: 'Explore' }).tap();
  await expect(page.getByTestId('gamelet-frame').contentFrame().locator('body')).toHaveAttribute('data-play', 'playing');
  expect(requests.filter(path => path === '/api/explore')).toHaveLength(1);
});

test('empty Explore links back to the catalog', async ({ page }) => {
  await page.route('**/api/explore?*', (route) => route.fulfill({ json: { items: [], nextCursor: null } }));
  await page.goto('/explore');
  await expect(page.getByRole('link', { name: 'Browse the catalog' })).toHaveAttribute('href', '/');
});

test('a game like follows the viewer between its gamelets without relaunching the active one', async ({ page }) => {
  await signedIn(page);
  await page.route('**/api/workspaces', route => route.fulfill({ json: [
    { id: '1', slug: 'home', name: 'A very long personal workspace', kind: 'Personal', role: 'Owner',
      externalId: 'ws_1', entitlements: { tier: 'pro', features: [], limits: {}, included: true } },
  ] }));
  const writes: string[] = [];
  let launches = 0;
  page.on('request', request => {
    if (request.url().endsWith('/game.html')) launches++;
  });
  await page.route('**/api/games/orbit/like', route => {
    const method = route.request().method();
    writes.push(method);
    const liked = method === 'PUT';
    return route.fulfill({ json: { liked, likes: liked ? 13 : 12 } });
  });
  await page.goto('/explore');
  const frame = page.getByTestId('gamelet-frame');
  await expect(frame).toBeVisible();
  const like = page.getByTestId('explore-like');
  await like.tap();
  await expect(like).toHaveAttribute('aria-pressed', 'true');
  await expect(like).toHaveText('13');
  expect(launches).toBe(1);
  await like.focus();
  await page.keyboard.press('PageDown');
  await expect(frame).toHaveAttribute('title', 'Night flight');
  await expect(like).toHaveAttribute('aria-pressed', 'true');
  await like.tap();
  await expect(like).toHaveText('12');
  await page.getByTestId('explore-prev').tap();
  await expect(frame).toHaveAttribute('title', 'Firefly');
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

test('a deliberate swipe on the game advances once, unlocks audio and supports back across a shuffle',async({page})=>{
  await device(page,{saveData:true});
  await page.goto('/explore');
  const frame=page.getByTestId('gamelet-frame');
  const body=frame.contentFrame().locator('body');
  const sound=page.getByTestId('explore-sound');
  await expect(body).toHaveAttribute('data-audio','blocked');
  await expect(body).toHaveAttribute('data-delegated','true');
  await expect(page.getByText('Tap game for sound')).toBeVisible();
  await waitForGameInput(page);
  await page.touchscreen.tap(100,200);
  await expect(body).toHaveAttribute('data-audio','playing');
  await expect(sound).toHaveAccessibleName('Mute');
  await swipe(page,148);
  await expect(body).toHaveAttribute('data-navigation','stayed');
  await expect(body).toHaveAttribute('data-play','playing');
  await swipe(page,30,150);
  await expect(frame).toHaveAttribute('title','Firefly');
  await swipe(page,-152);
  await expect(frame).toHaveAttribute('title','Night flight');
  await expect(body).toHaveAttribute('data-audio','blocked');
  await waitForGameInput(page);
  await page.touchscreen.tap(100,200);
  await expect(body).toHaveAttribute('data-audio','playing');
  await sound.tap();
  await expect(body).toHaveAttribute('data-audio','muted');
  await swipe(page,152);
  await expect(frame).toHaveAttribute('title','Firefly');
  await expect(body).toHaveAttribute('data-audio','muted');
  await page.reload();
  await expect(sound).toHaveAccessibleName('Turn sound on');
  await body.getByRole('button',{name:'Lose'}).tap();
  await expect(frame).toHaveAttribute('title','Night flight');
  await waitForGameInput(page);
  await body.getByRole('button',{name:'Time'}).tap();
  await expect(frame).toHaveAttribute('title','Go for gold');
  await waitForGameInput(page);
  await body.getByRole('button',{name:'Win'}).tap();
  await expect(frame).toHaveAttribute('title','Firefly');
  await page.getByTestId('explore-prev').tap();
  await expect(frame).toHaveAttribute('title','Go for gold');
  await expect(body).toHaveAttribute('data-play','playing');
});

test('isolated web previews launch only when their card is visible', async ({ page }) => {
  // Even a device with room to prefetch must not run an upcoming web document.
  await device(page, { downlink: 12, rtt: 30 });
  const previews = cards.map((card, i) => ({
    ...card, mode: ['view', 'clip', 'continue'][i], slug: 'slot-' + i, warmupAllowed: true,
  }));
  const launches: string[] = [];
  await page.route('**/api/explore?*', route => route.fulfill({ json: { items: previews, nextCursor: null } }));
  await page.route('**/api/games/orbit/gamelets/*/launch', route => {
    const id = new URL(route.request().url()).pathname.split('/').at(-2)!;
    const card = previews[Number(id)];
    expect(route.request().postDataJSON()).toEqual({ revisionId: card.revisionId, preview: false });
    launches.push(id);
    const contentOrigin = `https://frame-${id}.example.test`;
    return route.fulfill({ json: {
      launchId: 'launch-' + id, entry: 'project', mode: card.mode, slug: card.slug, releaseId: 'orbit-release',
      contentOrigin, embedUrl: contentOrigin + '/__gamelet#ticket=test', bridgeNonce: 'test_nonce_0123456789',
      expiresAt: new Date(Date.now() + 60000).toISOString(), canSave: false,
    } });
  });
  await page.route('https://*.example.test/__gamelet*', route => route.fulfill({
    contentType: 'text/html', body: `<script>${envelope} emit('ready', { audio: false });</script>`,
  }));
  await page.goto('/explore');
  const frame = page.getByTestId('gamelet-frame');
  await expect(frame).toHaveAttribute('title', 'Firefly');
  await expect(frame).toHaveAttribute('allow', "autoplay 'none'");
  await expect(page.getByTestId('explore-pause')).toBeEnabled();
  // Let the feed's delayed warmup run before checking for speculative launches.
  await page.waitForTimeout(500);
  await expect(page.getByTestId('gamelet-preload')).toHaveCount(0);
  expect(launches).toEqual(['0']);
  await page.getByTestId('explore-next').tap();
  await expect(frame).toHaveAttribute('title', 'Night flight');
  await expect(page.getByTestId('explore-pause')).toBeEnabled();
  expect(launches).toEqual(['0', '1']);
});

for(const [name,settings,memory,count] of [
  ['normal',{},8,2],
  ['headroom',{downlink:12,rtt:30},8,3],
  ['slow',{effectiveType:'3g'},8,1],
  ['less memory',{},4,2],
  ['save data',{saveData:true},8,0],
] as const){
  test('project prefetch with '+name+' plays one game and reuses each package',async({page})=>{
    await device(page,settings,memory);
    const ahead=memory===8&&count>0;
    const packages:string[]=[];
    const documents:string[]=[];
    const launches:string[]=[];
    page.on('request',r=>{
      if(r.url().endsWith('/index.pck'))packages.push(r.url());
      if(r.url().endsWith('/game.html'))documents.push(r.url());
      if(r.url().endsWith('/launch'))launches.push(r.url());
    });
    await page.route('**/api/explore?*',route=>route.fulfill({json:{items:fixtures,nextCursor:null}}));
    await page.goto('/explore');
    const frame=page.getByTestId('gamelet-frame');
    await expect(frame).toBeVisible();
    await page.waitForTimeout(500);
    await expect.poll(()=>packages.length).toBe(1+count);
    expect(documents).toHaveLength(ahead?2:1);
    const preloads=page.getByTestId('gamelet-preload');
    await expect(preloads).toHaveCount(count);
    if(ahead){
      // The next game waits at its first picture, out of sight. The one after it is only a package.
      await expect(preloads.first()).toBeHidden();
      await expect(preloads.first().contentFrame().locator('body')).toHaveAttribute('data-play','paused');
    }
    expect(launches).toHaveLength(1+count);
    await page.getByTestId('explore-next').tap();
    await expect(frame).toHaveAttribute('title','Night flight');
    await expect(frame.contentFrame().locator('body')).toHaveAttribute('data-play','playing');
    expect(packages.filter(url=>url.includes('frame-1.'))).toHaveLength(1);
    expect(launches.filter(url=>url.includes('gamelets/1/'))).toHaveLength(1);
    expect(documents.filter(url=>url.includes('frame-1.'))).toHaveLength(1);
    await expect(frame).toHaveCount(1);
  });
}

test('the only eligible challenge stays playable and can restart',async({page})=>{
  await page.route('**/api/explore?*',route=>route.fulfill({json:{items:[cards[0]],nextCursor:null}}));
  await page.goto('/explore');
  const frame=page.getByTestId('gamelet-frame');
  const body=frame.contentFrame().locator('body');
  await expect(body).toHaveAttribute('data-play','playing');
  await expect(frame).toBeVisible();
  await swipe(page,-176);
  await expect(body).toHaveAttribute('data-navigation','stayed');
  await expect(page.getByTestId('explore-next')).toBeDisabled();
  await body.getByRole('button',{name:'Win'}).press('Enter');
  await page.getByRole('button',{name:'Replay'}).tap();
  await expect(body).toHaveAttribute('data-restarted','yes');
});

// Freeze midway so both snapshots participate even on a busy renderer.
const holdSlide = (page: Page) => page.addStyleTag({ content: `
  ::view-transition-old(explore-deck), ::view-transition-new(explore-deck) {
    animation-play-state: paused !important;
    animation-delay: -80ms !important;
  }` });

test('activation can overtake an in-flight package and skipping during load cancels the stale frame',async({page})=>{
  await device(page);
  let release!:()=>void;
  const gate=new Promise<void>(accept=>{release=accept});
  await page.route('https://frame-1.example.test/index.pck',async route=>{
    await gate;
    await route.fulfill({body:'asset',contentType:'application/octet-stream'});
  });
  const gameDocuments:string[]=[];
  page.on('request',req=>{if(req.url().endsWith('/game.html'))gameDocuments.push(req.url())});
  const started=page.waitForRequest('https://frame-1.example.test/index.pck');
  await page.goto('/explore');
  await started;
  const hold = await holdSlide(page);
  await page.getByTestId('explore-next').tap();
  await expect(page.getByRole('heading',{name:'Night flight'})).toBeVisible();
  await swipe(page,-175);
  const frame=page.getByTestId('gamelet-frame');
  await expect(frame).toHaveAttribute('title','Go for gold');
  await hold.evaluate(node => { node.parentNode?.removeChild(node); });
  release();
  await expect(frame.contentFrame().locator('body')).toHaveAttribute('data-play','playing');
  expect(gameDocuments).toEqual(['https://frame-0.example.test/game.html','https://frame-2.example.test/game.html']);
  await page.getByTestId('explore-prev').press('Enter');
  await expect(frame).toHaveAttribute('title','Night flight');
  await expect(frame).toBeVisible();
});

test('skipping the reward keeps its signed-in win acknowledgment on the previous card',async({page})=>{
  await signedIn(page);
  await device(page,{saveData:true});
  await page.route('**/api/games/orbit/gamelets/0/launch',route=>route.fulfill({json:{
    launchId:'winning',entry:'project',mode:'challenge',packageBytes:5,canSave:true,
    contentOrigin:'https://frame-0.example.test',embedUrl:'https://frame-0.example.test/__gamelet#ticket=test',
    bridgeNonce:'test_nonce_0123456789',
  }}));
  const writes:unknown[]=[];
  let release!:()=>void;
  const gate=new Promise<void>(accept=>{release=accept});
  await page.route('**/launches/winning/complete',async route=>{
    writes.push(route.request().postDataJSON());
    await gate;
    await route.fulfill({json:{gameId:'orbit',gameletId:'0',completed:true,firstWin:true,achievementId:'pilot'}});
  });
  await page.goto('/explore');
  const frame=page.getByTestId('gamelet-frame');
  const body = frame.contentFrame().locator('body');
  await expect(body).toHaveAttribute('data-play', 'playing');
  await body.evaluate(() => window.dispatchEvent(new Event('reward')));
  await expect.poll(() => writes.length).toBe(1);
  await expect(frame).toHaveAttribute('title', 'Firefly');
  await expect(body).toHaveAttribute('data-play', 'playing');
  await page.getByTestId('explore-next').tap();
  await expect(frame).toHaveAttribute('title','Night flight');
  release();
  await expect(page.getByText('Achievement unlocked!')).toBeVisible();
  expect(writes).toEqual([{outcome:'won'}]);
  await expect(page.getByText('Completed',{exact:true})).toHaveCount(0);
  await page.getByTestId('explore-prev').tap();
  await expect(page.getByText('Completed',{exact:true})).toBeVisible();
});

test('a game can show its own reward before automatic advance without repeating it on the next card', async ({ page }) => {
  await page.goto('/explore');
  const frame = page.getByTestId('gamelet-frame');
  const body = frame.contentFrame().locator('body');
  await expect(body).toHaveAttribute('data-play', 'playing');
  await body.evaluate(() => window.dispatchEvent(new Event('reward')));
  await expect(frame).toHaveAttribute('title', 'Firefly');
  await body.getByRole('button', { name: 'Win' }).tap();
  await expect(frame).toHaveAttribute('title', 'Night flight');
  await expect(body).toHaveAttribute('data-play', 'playing');
  await expect(page.getByTestId('round-result')).toHaveCount(0);
});

test('a friend’s time waits for an answer: lose, try again, win and send it back', async ({ page }) => {
  await page.goto('/explore?game=orbit&gamelet=1&beat=599');
  const frame = page.getByTestId('gamelet-frame');
  const body = frame.contentFrame().locator('body');
  const result = page.getByTestId('round-result');
  await expect(frame).toHaveAttribute('title', 'Night flight');
  await expect(page.getByText('Beat 599 seconds')).toBeVisible();
  await expect(body).toHaveAttribute('data-play', 'playing');
  await body.getByRole('button', { name: 'Lose' }).tap();
  await expect(result).toContainText('Round lost');
  await expect(result).toContainText('The time to beat is 599 seconds.');
  await expect(result).toBeFocused();
  await expect(result.getByRole('button', { name: 'Challenge a friend' })).toHaveCount(0);
  await result.getByRole('button', { name: 'Try again' }).tap();
  await expect(body).toHaveAttribute('data-restarted', 'yes');
  await expect(result).toHaveCount(0);
  // The game asks for the next one with its win. The result stays until the player goes on.
  await body.getByRole('button', { name: 'Win' }).tap();
  await expect(result).toContainText(/You won in [\d.]+ seconds/);
  await expect(result).toContainText('That beats 599 seconds.');
  await expect(frame).toHaveAttribute('title', 'Night flight');
  await shareSheet(page);
  await result.getByRole('button', { name: 'Challenge a friend' }).tap();
  expect(await shared(page)).toMatchObject({
    url: expect.stringMatching(/\/explore\?game=orbit&gamelet=1&beat=[\d.]+$/),
  });
  await result.getByRole('button', { name: 'Next' }).tap();
  await expect(frame).not.toHaveAttribute('title', 'Night flight');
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
  const frame = page.getByTestId('gamelet-frame');
  const body = frame.contentFrame().locator('body');
  await expect(frame).toHaveAttribute('title', 'Go for gold');
  await expect(body).toHaveAttribute('data-play', 'playing');
  await body.getByRole('button', { name: 'Win' }).tap();
  await expect(page.getByTestId('round-result')).toContainText('5 days in a row');
  await page.goto('/artifacts');
  await expect(panel).toContainText('Today’s challenge, Won, 5 days in a row');
});

test('swipes slide the outgoing and incoming cards in opposite travel directions on back', async ({ page }) => {
  await device(page, { saveData: true });
  await page.goto('/explore');
  const frame = page.getByTestId('gamelet-frame');
  await expect(frame).toBeVisible();
  for (const direction of [1, -1]) {
    const hold = await holdSlide(page);
    await swipe(page, -148 * direction);
    await expect(frame).toHaveAttribute('title', direction === 1 ? 'Night flight' : 'Firefly');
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
  const frame = page.getByTestId('gamelet-frame');
  await frame.contentFrame().getByRole('button', { name: 'Win' }).tap();
  await expect(frame).toHaveAttribute('title', 'Night flight');
  await page.getByTestId('explore-prev').tap();
  await expect(frame).toHaveAttribute('title', 'Firefly');
});

test('poster fallback never runs a second game or blocks rapid navigation', async ({ page }) => {
  await page.addInitScript(() => Object.defineProperty(document, 'startViewTransition', { value: undefined }));
  await page.goto('/explore');
  const frame = page.getByTestId('gamelet-frame');
  await expect(frame).toBeVisible();
  // At once: a key that comes just as the next game takes the keyboard focus can reach neither of them.
  await page.getByTestId('explore-next').evaluate((next: HTMLElement) => {
    next.click();
    next.dispatchEvent(new KeyboardEvent('keydown', { key: 'PageDown', bubbles: true }));
  });
  await expect(frame).toHaveAttribute('title', 'Go for gold');
  await expect(page.locator('iframe:not([hidden])')).toHaveCount(1);
  await page.keyboard.press('PageUp');
  await expect(frame).toHaveAttribute('title', 'Night flight');
  await expect(frame).toBeVisible();
});
