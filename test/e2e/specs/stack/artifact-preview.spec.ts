import { expect, test } from '@playwright/test';
import { Api } from '../../lib/api.ts';
import { APP } from '../../lib/env.ts';
import { publishPublic, publishingWorkspace, unique } from '../../lib/works.ts';
import { zip } from '../../lib/zip.ts';

test('Explore grants only the approved preview, stops it in the background and opens its full title', async ({page}) => {
  const maker = new Api('publisher');
  const visitor = new Api();
  const workspace = await publishingWorkspace(maker);
  const title = await maker.createWork(workspace, unique('pier'), 'A walk along the pier');
  const category = 'pier-' + title.id.slice(0, 8);
  const manifest = {
    schemaVersion: 3, runtime: 'web', entrypoint: 'index.html', action: 'read',
    categories: ['illustration', category], routes: ['sunset'],
    previews: [{slug:'walk',mode:'continue',title:'The first steps',durationSeconds:15,routeId:'sunset'}]
  };
  const bytes = zip([
    { name:'index.html', data:'<h1>The full story</h1>' },
    { name:'private.txt', data:'Full work' },
    { name:'ayrport-game.json', data:JSON.stringify(manifest) },
    { name:'previews/walk/index.html', data:'<h1>First steps</h1><script src="walk.js"></script>' },
    { name:'previews/walk/walk.js', data:'document.querySelector("h1").textContent += " at dusk";' }
  ]);
  const upload = await maker.upload(workspace,title.id,bytes,{'Ayrport-Release-Schema':'3'});
  expect(upload.status, upload.errorCode ?? '').toBe('Ready');
  await maker.activate(workspace,title.id,upload.releaseId!);
  const path = '/workspaces/' + workspace + '/works/' + title.id + '/previews';
  const draft = await maker.post<{id:string;stateToken:string;revisions:{id:string}[]}>(path, {
    entry:'project', slug:'walk', releaseId:upload.releaseId
  });
  const revisionId = draft.revisions[0]!.id;
  const find = () => visitor.get<{items:{id:string}[]}>('/works?category=' + category);
  expect((await find()).items).toHaveLength(0);
  await publishPublic(maker, await maker.work(workspace,title.id));
  expect(await visitor.get('/works/' + title.id + '/previews')).toEqual([]);
  const live = await maker.put<{stateToken:string}>(path + '/' + draft.id + '/publication',{stateToken:draft.stateToken,revisionId});
  expect((await find()).items).toMatchObject([{id:title.id, artifact:{action:'read',categories:manifest.categories}}]);
  const items = await visitor.get('/works/' + title.id + '/previews');
  expect(items).toMatchObject([{revisionId, mode:'continue', routeId:'sunset'}]);
  await page.goto(APP + '/explore?work=' + title.id + '&preview=' + draft.id);
  const frame = page.locator('app-preview-frame iframe');
  const heading = frame.contentFrame().getByRole('heading');
  await expect(heading).toHaveText('First steps at dusk',{timeout:30000});
  const first = await heading.evaluate(() => location.origin);
  expect(await heading.evaluate(async () => Promise.all(['/private.txt','/ayrport-game.json','/previews/walk/index.html'].map(async p => (await fetch(p)).status)))).toEqual([404,404,404]);
  await page.getByTestId('explore-pause').click();
  await expect(frame).toHaveCount(0);
  await page.getByTestId('explore-pause').click();
  await expect(heading).toHaveText('First steps at dusk');
  expect(await heading.evaluate(() => location.origin)).not.toBe(first);
  expect((await visitor.call('POST','/works/' + title.id + '/launch?slot=' + draft.id + '&revision=' + title.id)).status).toBe(404);
  const open = page.getByTestId('full-title');
  await expect(open).toHaveAttribute('href', '/artifacts/' + title.id + '/open?slot=' + draft.id + '&revision=' + revisionId);
  await open.click();
  await expect(frame).toHaveCount(0);
  const full = page.locator('iframe').contentFrame().getByRole('heading', {name:'The full story'});
  await expect(full).toBeVisible();
  expect(await full.evaluate(async () => Promise.all([
    fetch('/ayrport-game.json', {method:'HEAD'}),
    fetch('/previews/walk/index.html', {headers:{Range:'bytes=0-5'}}),
    fetch('/private.txt'),
  ].map(async response => (await response).status)))).toEqual([404,404,200]);
  expect(await full.evaluate(() => location.hash)).toContain('ayrport_route=sunset');
  await maker.put(path + '/' + draft.id + '/publication', {stateToken:live.stateToken, revisionId:null});
  expect(await visitor.get('/works/' + title.id + '/previews')).toEqual([]);
  expect((await visitor.call('POST','/works/' + title.id + '/launch?slot=' + draft.id + '&revision=' + revisionId)).status).toBe(404);
});
