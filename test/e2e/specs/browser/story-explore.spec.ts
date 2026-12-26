import { readFileSync } from 'node:fs';
import { expect, test, type Page } from '@playwright/test';
import { config } from '../../lib/browser-app.ts';

const sample = {
  kind: 'story',
  entry: 'excerpt',
  gameId: 'book',
  gameTitle: 'Crossings',
  gameletId: 'bridge',
  slug: 'span',
  revisionId: 'version',
  title: 'The crossing',
  durationSeconds: 25,
  cover: null,
  counts: { likes: 3, comments: 2 },
  discussionEnabled: true,
};
const second = { ...sample, gameletId: 'river', title: 'The river' };
const story = {
  id: 'book',
  kind: 'story',
  title: 'Crossings',
  story: {
    author: 'Mia',
    accessibility: [],
  },
};
const game = {
  ...sample,
  kind: 'game',
  entry: 'html',
  gameId: 'puzzle',
  gameletId: 'one',
  objective: 'Catch a star',
};
const bridge = readFileSync(new URL('../../../../sdk/stories/bridge/bridge.js', import.meta.url), 'utf8');

// Exercise a real, separate frame with the packaged SDK. No publisher code runs while queued.
const ticket = `<script>
  const params = new URLSearchParams(location.hash.slice(1));
  location.replace('/index.html#'+new URLSearchParams({
    ayrport_excerpt:'span',excerpt_origin:params.get('ayrport_origin'),excerpt_nonce:params.get('ayrport_nonce')
  }));
</script>`;
const reader = `<button>Finish</button>
  <script>${bridge}</script><script>
    const body=document.body;
    const sample={slug:'span',scenes:['bridge'],routeId:'river'};
    AyrportStories.open({id:'book',scenes:[{id:'bridge'},{id:'river'}],excerpts:[sample]},{
      onCommand(command) {
        body.dataset.play=command.paused?'paused':'playing';
        body.dataset.muted=String(command.muted);
        if(command.type==='restart')body.dataset.replay='yes';
      }
    }).then(session=>{
      session.ready();session.started();
      body.dataset.play=session.paused?'paused':'playing';
      document.querySelector('button').onclick=()=>session.finished();
    });
  </script>`;
const gamelet = `<button>Complete</button><script>
  const p=new URLSearchParams(location.hash.slice(1));
  const emit=event=>parent.postMessage({type:'ayrport.gamelet.v1',nonce:p.get('ayrport_nonce'),event,payload:{outcome:'won'}},p.get('ayrport_origin'));
  addEventListener('message',event=>{if(event.data?.event==='initialize')emit('ready')});
  document.querySelector('button').onclick=()=>emit('completed');
</script>`;

async function setup(page: Page) {
  const requests: string[] = [];
  await page.route('https://*.example.test/**', (route) => {
    const path = new URL(route.request().url()).pathname;
    return route.fulfill({
      contentType: 'text/html',
      body: path === '/game' ? gamelet : path === '/index.html' ? reader : ticket,
    });
  });
  await page.route('**/api/**', (route) => {
    const url = new URL(route.request().url());
    const path = url.pathname;
    requests.push(path + url.search);
    const respond = (json: unknown) => route.fulfill({ json });
    if (path === '/api/config')
      return respond(config({ kinds: ['game', 'story'], storyExcerpts: true }));
    if (path === '/api/explore') {
      const kinds = url.searchParams.get('kinds'),
        cursor = url.searchParams.get('cursor');
      if (!kinds) return respond({ items: [game, sample, second], nextCursor: null });
      if (kinds === 'story') {
        if (!cursor) return respond({ items: [], nextCursor: 'stories-1' });
        if (cursor === 'stories-1') return respond({ items: [], nextCursor: 'stories-2' });
        if (cursor === 'stories-2') return respond({ items: [sample, second, sample], nextCursor: null });
      }
      return route.fulfill({ status: 400 });
    }
    if (path === '/api/stories/book/excerpts') return respond([sample, second]);
    if (path === '/api/stories/book') return respond(story);
    if (path.endsWith('/comments'))
      return respond({
        items: [],
        nextCursor: null,
        enabled: true,
        comments: 2,
      });
    if (path === '/api/stories/book/launch') return route.fulfill({ status: 404 });
    if (path.endsWith('/launch')) {
      const sampleRequest = path.startsWith('/api/stories/book/excerpts/');
      const origin = 'https://content.example.test';
      return respond({
        entry: sampleRequest ? 'excerpt' : 'html',
        slug: 'span',
        launchId: 'id',
        contentOrigin: origin,
        canSave: false,
        bridgeNonce: 'nonce_0123456789abc',
        embedUrl: origin + (sampleRequest ? '/ticket' : '/game') + '#ticket=short-lived',
      });
    }
    return respond([]);
  });
  return requests;
}

test.use({
  viewport: { width: 390, height: 844 },
  hasTouch: true,
  isMobile: true,
  reducedMotion: 'reduce',
});

test('holds the sample on finish, pauses on comments, replays and only continues via the reviewed release', async ({
  page,
}) => {
  const requests = await setup(page);
  await page.goto('/explore');
  const gameFrame = page.getByTestId('gamelet-frame');
  await expect(gameFrame).toBeVisible();
  expect(requests.filter((path) => path.includes('excerpts/'))).toEqual([]);
  await gameFrame.contentFrame().getByRole('button').click();
  const frame = page.getByTestId('excerpt-frame');
  const body = frame.contentFrame().locator('body');
  await expect(frame).toHaveAttribute('title', 'The crossing');
  await expect(gameFrame).toHaveCount(0);
  await expect(body).toHaveAttribute('data-play', 'playing');
  await expect(page).toHaveURL(/story=book&excerpt=bridge$/);
  await page.getByTestId('explore-comments').tap();
  await expect(body).toHaveAttribute('data-play', 'paused');
  await page.getByRole('button', { name: 'Close' }).tap();
  await expect(body).toHaveAttribute('data-play', 'playing');
  await page.getByTestId('explore-sound').tap();
  await expect(body).toHaveAttribute('data-muted', 'true');
  await frame.contentFrame().getByRole('button').click();
  await expect(page.getByText('End of excerpt')).toBeVisible();
  await expect(body).toHaveAttribute('data-play', 'paused');
  await page.getByRole('button', { name: 'Replay' }).tap();
  await expect(body).toHaveAttribute('data-replay', 'yes');
  await expect(body).toHaveAttribute('data-play', 'playing');
  expect(requests.filter((path) => path.includes('excerpts/'))).toEqual([
    '/api/stories/book/excerpts/bridge/launch',
  ]);
  expect(requests.filter((path) => /complete|saves|progress/.test(path))).toEqual([]);
  await page.getByTestId('full-title').tap();
  await expect(page).toHaveURL(/stories\/book\/read\?excerpt=bridge&revision=version$/);
  await expect.poll(() => requests).toContain('/api/stories/book/launch?excerpt=bridge&revision=version');
  await page.goBack();
  await expect(frame).toHaveAttribute('title', 'The crossing');
});

test('shows only the types that the person left on, follows empty pages and starts over at the end', async ({ page }) => {
  const requests = await setup(page);
  await page.goto('/settings/explore');
  await page.getByRole('switch', { name: 'Games' }).tap();
  await expect(page.getByRole('switch', { name: 'Games' })).not.toBeChecked();
  // The last one stays on.
  await page.getByRole('switch', { name: 'Stories' }).tap({ force: true });
  await expect(page.getByRole('switch', { name: 'Stories' })).toBeChecked();
  await page.goto('/explore');
  const frame = page.getByTestId('excerpt-frame');
  await expect(frame).toHaveAttribute('title', 'The crossing');
  await expect(page).toHaveURL(/explore\?story=book&excerpt=bridge$/);
  await page.getByRole('button', { name: 'Next' }).tap();
  await expect(frame).toHaveAttribute('title', 'The river');
  await expect.poll(() => requests.filter((path) => path.includes('/api/explore'))).toEqual([
    '/api/explore?limit=8&kinds=story',
    '/api/explore?limit=8&kinds=story&cursor=stories-1',
    '/api/explore?limit=8&kinds=story&cursor=stories-2',
    // At the end a new shuffle begins.
    '/api/explore?limit=8&kinds=story',
    '/api/explore?limit=8&kinds=story&cursor=stories-1',
    '/api/explore?limit=8&kinds=story&cursor=stories-2',
  ]);
  await page.getByRole('button', { name: 'Next' }).tap();
  await expect(frame).toHaveAttribute('title', 'The crossing');
});

test('a stale sample link falls back to Explore without opening the requested publication', async ({
  page,
}) => {
  const requests = await setup(page);
  await page.goto('/explore?story=book&excerpt=withdrawn');
  await expect(page.getByTestId('gamelet-frame')).toBeVisible();
  await expect(page).toHaveURL(/explore\?game=puzzle&gamelet=one$/);
  expect(requests.filter((path) => path.includes('withdrawn'))).toEqual([]);
});
