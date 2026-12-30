import { readFileSync } from 'node:fs';
import { expect, test } from '@playwright/test';
import { config, signedIn, workBy } from '../../lib/browser-app.ts';

const poem = {
  id: '5c112edc-367e-4129-b3ee-b04f9ff88fbf', title: 'Low water', kind: 'poem',
  author: 'Jo', tags: [], language: 'en', description: 'A quiet morning.', excerpt: 'The waves',
};
/** What only the answer about one title has. */
const made = {work:workBy('Jo'),contentNotes:''};

test.use({viewport:{width:390,height:844},hasTouch:true,isMobile:true});

test('a journal offers text, optional credits and private bookmarks without game routes', async ({page}) => {
  await signedIn(page);
  let saved = false;
  const kinds = ['poem'];
  const opens: unknown[] = [];
  await page.route('**/api/**', async route => {
    const req = route.request();
    const path = new URL(req.url()).pathname;
    if (path === '/api/config') return route.fulfill({json:config({kinds})});
    if (path === '/api/works') return route.fulfill({json:{items:[poem],nextCursor:null}});
    if (path === '/api/bookmarks') return route.fulfill({json:saved ? [poem] : []});
    if (path === '/api/bookmarks/'+poem.id) {
      saved = req.method() === 'PUT';
      return route.fulfill({status:204});
    }
    if (path === '/api/works/'+poem.id+'/opens') {
      opens.push(req.postDataJSON());
      return route.fulfill({status:204});
    }
    if (path === '/api/works/'+poem.id) return route.fulfill({json:{
      ...poem,images:[],...made,edition:{direction:'auto',text:'  The waves\n\n  <em>turn</em>'}
    }});
    return route.fulfill({json:[]});
  });
  await page.goto('/');
  await expect(page.getByRole('link',{name:'Low water'})).toBeVisible();
  await expect(page.getByText('Games',{exact:true})).toHaveCount(0);
  await expect(page.getByText('Jo',{exact:true})).toHaveCount(0);
  await page.getByRole('button',{name:'Filters'}).tap();
  await page.getByRole('button',{name:'Show credits'}).tap();
  await expect(page.getByText('Jo',{exact:true})).toBeVisible();
  await page.getByRole('button',{name:'Save Low water'}).tap();
  await expect(page.getByRole('button',{name:'Remove bookmark for Low water'})).toBeVisible();
  await page.getByRole('link',{name:'Low water'}).tap();
  await expect(page).toHaveTitle('Low water · Ayrport');
  // What a reader sees and copies has the poem's own spaces and lines, and none of the template's.
  const copied = await page.locator('.poem').evaluate((poem) => {
    getSelection()!.selectAllChildren(poem);
    return getSelection()!.toString();
  });
  expect(copied.trimEnd()).toBe('  The waves\n\n  <em>turn</em>');
  await expect(page.locator('.poem em')).toHaveCount(0);
  const size = () => page.locator('.poem').evaluate(poem => parseFloat(getComputedStyle(poem).fontSize));
  const before = await size();
  await page.getByRole('button',{name:'Larger text'}).tap();
  await expect.poll(size).toBeGreaterThan(before);
  // Its creator's statistics count it once it was open for a moment.
  await expect.poll(() => opens).toEqual([{source:'here',device:'phone'}]);
  await page.goto('/saved');
  await expect(page.getByRole('link',{name:/Low water/})).toBeVisible();
  await page.goto('/games');
  await expect(page.getByText('Page not found',{exact:true})).toBeVisible();
});

test('a long word in the name of a title stays whole on a phone', async ({page}) => {
  const title = 'Counterclockwise';
  await page.route('**/api/**', async route => {
    const path = new URL(route.request().url()).pathname;
    if (path === '/api/config') return route.fulfill({json:config({kinds:['poem']})});
    if (path === '/api/works/'+poem.id) return route.fulfill({json:{
      ...poem,title,images:[],...made,edition:{direction:'auto',text:'The waves'}
    }});
    return route.fulfill({json:[]});
  });
  await page.goto('/poetry/'+poem.id);
  const heading = page.getByRole('heading', {name:title,level:1});
  const lines = () => heading.evaluate(({firstChild}) => {
    const range = document.createRange();
    range.selectNodeContents(firstChild!);
    return range.getClientRects().length;
  });
  await expect(heading).toBeVisible();
  await expect.poll(lines).toBe(1);
  await page.setViewportSize({width:320,height:700});
  await expect.poll(lines).toBe(1);
});

test('the bar of a visitor has the way to what they saved, and fits a small phone in every language', async ({browser}) => {
  for (const locale of ['en-US','de-DE','es-ES','fr-FR']) {
    const context = await browser.newContext({locale,viewport:{width:320,height:600}});
    const page = await context.newPage();
    await page.route('**/api/**', route => route.fulfill({
      json: new URL(route.request().url()).pathname === '/api/config' ? config({kinds:['poem']}) : []
    }));
    await page.goto('/collections');
    const bar = page.getByRole('banner');
    const brand = bar.getByRole('link',{name:'Ayrport'});
    await expect(brand).toBeVisible();
    expect(await page.evaluate(() => document.documentElement.scrollWidth), locale).toBe(320);
    await bar.getByTestId('to-saved').click();
    await expect(page).toHaveURL('/saved');
    // The name is there once it fits.
    await page.setViewportSize({width:430,height:600});
    expect((await brand.boundingBox())!.width, locale).toBeGreaterThan(110);
    await context.close();
  }
});

test('mobile discovery keeps filters while sorting and choosing a surprise', async ({page}) => {
  await signedIn(page);
  const kinds = ['poem'];
  await page.route('**/api/**', async route => {
    const url = new URL(route.request().url());
    if (url.pathname === '/api/config') return route.fulfill({json:config({kinds})});
    if (url.pathname === '/api/works') return route.fulfill({json:{items:[poem],nextCursor:null}});
    if (url.pathname === '/api/works/'+poem.id) return route.fulfill({json:{
      ...poem,images:[],...made,edition:{direction:'auto',text:'The waves'}
    }});
    return route.fulfill({json:[]});
  });
  await page.goto('/poetry?q=water&language=en');
  const menu = page.getByRole('navigation', {name:'Sort works'});
  await expect(menu.getByRole('link', {name:'Newest'})).toHaveAttribute('aria-current', 'page');
  await menu.getByRole('link', {name:'Undiscovered'}).tap();
  await expect(page).toHaveURL(/sort=undiscovered/);
  await menu.getByRole('link', {name:'Popular'}).tap();
  await expect(menu.getByRole('link', {name:'Popular'})).toHaveAttribute('aria-current', 'page');
  await expect(page.getByRole('link',{name:poem.title})).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  const surprise = page.waitForRequest(req => new URL(req.url()).searchParams.get('sort') === 'surprise');
  await page.getByRole('button', {name:'Surprise me'}).tap();
  const query = new URL((await surprise).url()).searchParams;
  expect(Object.fromEntries(query)).toEqual({kind:'poem',q:'water',language:'en',sort:'surprise'});
  await expect(page.locator('.poem')).toHaveText('The waves');
  await expect(page).toHaveURL('/poetry/'+poem.id);
});

test('a list searches while somebody types and after the search is cleared', async ({page}) => {
  await page.route('**/api/**', async route => {
    const url = new URL(route.request().url());
    if (url.pathname === '/api/config') return route.fulfill({json:config({kinds:['poem']})});
    if (url.pathname !== '/api/works') return route.fulfill({json:[]});
    const q = url.searchParams.get('q') ?? '';
    const found = ['Low water','High tide'].filter(title => title.toLowerCase().includes(q.toLowerCase()));
    return route.fulfill({json:{items:found.map((title, id) => ({...poem,id:title + id,title})),nextCursor:null}});
  });
  await page.goto('/poetry?q=Low+water&language=en');
  const box = page.getByRole('searchbox', {name:'Search works'});
  const low = page.getByRole('link', {name:'Low water'});
  const high = page.getByRole('link', {name:'High tide'});
  await expect(low).toBeVisible();
  await expect(high).toHaveCount(0);
  // The browser's own button in the box, which shows once the box is in use.
  await box.tap();
  const {width, height} = (await box.boundingBox())!;
  await box.tap({position:{x:width - 25,y:height / 2}});
  await expect(box).toHaveValue('');
  await expect(high).toBeVisible();
  await expect(page).toHaveURL('/poetry?language=en');
  // A pause after a space keeps the space.
  await page.keyboard.type('high ');
  await expect(page).toHaveURL('/poetry?language=en&q=high');
  await expect(low).toHaveCount(0);
  await page.keyboard.type('tide');
  await expect(page).toHaveURL('/poetry?language=en&q=high%20tide');
  await expect(box).toHaveValue('high tide');
  await expect(box).toBeFocused();
  await expect(high).toBeVisible();
});

test('Home has a row for poems beside the games and stories, and its search finds them', async ({page}) => {
  const kinds = ['game','story','poem'];
  await page.route('**/api/**', async route => {
    const url = new URL(route.request().url());
    if (url.pathname === '/api/config') return route.fulfill({json:config({kinds})});
    if (url.pathname === '/api/works') return route.fulfill({json:{items:[poem],nextCursor:null}});
    if (url.pathname === '/api/explore/daily') return route.fulfill({json:{day:'2026-12-22',challenge:null}});
    if (url.pathname === '/api/jams') return route.fulfill({json:{items:[],canManage:false}});
    if (/^\/api\/(games|stories|explore)$/.test(url.pathname)) return route.fulfill({json:{items:[],nextCursor:null}});
    return route.fulfill({json:[]});
  });
  await page.goto('/');
  await expect(page).toHaveTitle('Home · Ayrport');
  const shelf = page.getByRole('region', {name:'Poetry'});
  await expect(shelf.getByRole('link', {name:/Low water/})).toHaveAttribute('href', '/poetry/'+poem.id);
  const box = page.getByRole('searchbox', {name:'Search all titles'});
  await expect(box).toBeHidden(); // On a phone the bar on top has it.
  await page.setViewportSize({width:844,height:700});
  await box.fill('water ');
  await expect(page).toHaveURL('/?q=water');
  await expect(box).toHaveValue('water ');
  await expect(shelf.getByRole('link', {name:'See all Poetry'})).toHaveAttribute('href', '/poetry?q=water');
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  await page.setViewportSize({width:390,height:844});
  await expect(box).toHaveValue('water '); // What was searched for stays in reach.
  await page.getByRole('navigation', {name:'Main'}).getByRole('link', {name:'Home'}).tap();
  await page.getByRole('button', {name:'Search'}).tap();
  await expect(page).toHaveURL('/works');
  await expect(page.getByRole('searchbox', {name:'Search works'})).toBeFocused();
  await expect(page.getByRole('button', {name:'Surprise me'})).toBeVisible();
});

test('music plays on from page to page until its player is closed', async ({page}) => {
  const track = {...poem, title:'Low tide', kind:'track', excerpt:undefined, audioUrl:'/api/works/'+poem.id+'/audio', images:[],
    ...made,edition:{waveform:[],durationSeconds:90}};
  const opens: unknown[] = [];
  await page.route('**/api/**', route => {
    const path = new URL(route.request().url()).pathname;
    if (path.endsWith('/opens')) {
      opens.push(route.request().postDataJSON());
      return route.fulfill({status:204});
    }
    if (path === '/api/config') return route.fulfill({json:config({kinds:['track']})});
    if (path === '/api/works') return route.fulfill({json:{items:[track],nextCursor:null}});
    if (path === '/api/works/'+poem.id) return route.fulfill({json:track});
    if (path.endsWith('/audio')) return route.fulfill({contentType:'audio/mpeg',
      body:readFileSync(new URL('../../../../examples/web-story/audio/logbook.mp3', import.meta.url))});
    return route.fulfill({json:[]});
  });
  await page.goto('/music');
  await page.getByRole('link',{name:'Low tide'}).first().tap();
  await expect(page.getByRole('button',{name:'Play',exact:true})).toBeVisible();
  expect(opens).toEqual([]);
  await page.getByRole('button',{name:'Play',exact:true}).tap();
  const player = page.getByRole('complementary',{name:'Music player'});
  // Its own page has the controls, and every other one the player.
  await expect(page.getByRole('button',{name:'Pause',exact:true})).toBeVisible();
  await expect.poll(() => opens).toEqual([{source:'here',device:'phone'}]);
  await expect(player).toHaveCount(0);
  await page.goBack();
  await expect(page).toHaveURL('/music');
  await expect(player.getByRole('button',{name:'Pause'})).toBeVisible();
  const close = player.getByRole('button',{name:'Close the player'});
  await expect(close).toBeInViewport({ratio:1});
  expect((await close.boundingBox())!.width).toBeGreaterThanOrEqual(44);
  await close.tap();
  await expect(player).toHaveCount(0);
  await expect(page.locator('#main-content')).toBeFocused();
  // The same for somebody who came straight to the track.
  await page.goto('/music/'+poem.id);
  await page.getByRole('button',{name:'Play',exact:true}).tap();
  await expect(page.getByRole('button',{name:'Pause',exact:true})).toBeVisible();
  await expect(player).toHaveCount(0);
});
