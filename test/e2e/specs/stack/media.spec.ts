// Ready images appear immediately on published games. A moderator who hides the game hides them too.
// Who may see a game's media under each audience is in audiences.spec.ts.
import { expect, test } from '@playwright/test';
import { decide } from '../../lib/accounts.ts';
import { Api, type StudioGame, type StudioMedia } from '../../lib/api.ts';
import { APP, RUN } from '../../lib/env.ts';
import { markedZip, publishingWorkspace, publishPublic, readyGame } from '../../lib/games.ts';
import { logo, png, screenshot } from '../../lib/images.ts';
import { spend } from '../../lib/pace.ts';
import { signIn } from '../../lib/session.ts';

test.describe.configure({ mode: 'serial' });

const publisher = new Api('publisher');
const player = new Api('player');
const anonymous = new Api();
let workspaceSlug = '';
let game: StudioGame;
let shot: StudioMedia;
let added: StudioMedia;

/** A media byte route's status and caching headers. */
async function bytes(api: Api, path: string) {
  const r = await api.call('GET', path);
  return {
    status: r.status,
    type: r.headers.get('content-type'),
    cache: r.headers.get('cache-control'),
    corp: r.headers.get('cross-origin-resource-policy'),
    etag: r.headers.get('etag'),
  };
}
const playerPath = (mediaId: string, rendition = 'thumb') => `/games/${game.id}/media/${mediaId}/${rendition}`;
const studioPath = (mediaId: string, rendition = 'full') => `/workspaces/${game.workspaceId}/games/${game.id}/media/${mediaId}/${rendition}`;

test.beforeAll(async () => {
  const workspaceId = await publishingWorkspace(publisher);
  workspaceSlug = (await publisher.personal()).slug;
  game = await readyGame(publisher, workspaceId, 'media');
});

test('the publisher adds a logo and a screenshot in the studio, and the private preview shows them', async ({ browser }) => {
  const { context, page } = await signIn(browser, 'publisher', { path: `/w/${workspaceSlug}/games/${game.id}` });
  const editor = page.locator('section', { has: page.getByRole('heading', { name: 'Logo and gallery' }) });
  const images = editor.getByRole('list', { name: 'Artifact images' }).getByRole('listitem');
  for (const [kind, file, alt] of [
    ['logo', logo(), 'An orange planet'],
    ['screenshot', screenshot(), 'A rocket over a blue sky'],
  ] as const) {
    await editor.locator('#media-kind').selectOption(kind);
    await editor.locator('#media-file').setInputFiles({ name: `${kind}.png`, mimeType: 'image/png', buffer: file });
    await editor.locator('#media-alt').fill(alt);
    await spend('media');
    await editor.getByTestId('media-upload').click();
    await expect(images.filter({ hasText: alt }).getByTestId('media-status')).toHaveText('Ready', { timeout: 60_000 });
  }
  const items = (await publisher.studioMedia(game.workspaceId, game.id)).items;
  expect(items.map((i) => [i.kind, i.status])).toEqual([
    ['logo', 'Ready'],
    ['screenshot', 'Ready'],
  ]);
  shot = items[1]!;
  expect(shot.image!.renditions['full']).toMatchObject({ width: 640, height: 360 });
  expect(shot.image!.renditions['thumb']).toMatchObject({ width: 480, height: 270 });
  expect(items[0]!.image!.renditions['full']).toMatchObject({ width: 256, height: 256 });

  // The private preview's page fetches the images with the publisher's token.
  await page.goto(`${APP}/artifacts/${game.id}?preview=true`);
  const picture = page.getByRole('img', { name: 'A rocket over a blue sky' }).first();
  await expect(picture).toBeVisible();
  await expect.poll(() => picture.evaluate((el) => (el as HTMLImageElement).naturalWidth)).toBeGreaterThan(0);
  expect(await picture.getAttribute('src')).toMatch(/^blob:/);
  const studio = await bytes(publisher, studioPath(shot.id));
  expect(studio).toMatchObject({ status: 200, type: 'image/webp', cache: 'private, no-store', corp: 'same-origin', etag: expect.stringMatching(/^"[0-9a-f]{64}"$/) });
  expect((await bytes(anonymous, playerPath(shot.id))).status, 'a private draft’s images are never anonymous').toBe(404);
  expect((await bytes(player, studioPath(shot.id))).status).toBe(404);
  // HEAD has the same access as GET.
  expect((await anonymous.call('HEAD', playerPath(shot.id))).status).toBe(404);
  expect((await player.call('HEAD', studioPath(shot.id))).status).toBe(404);
  expect((await publisher.call('HEAD', studioPath(shot.id))).status).toBe(200);
  await context.close();
});

test('new gallery images and edits appear on a live public game as soon as they are ready', async () => {
  game = await publishPublic(publisher, game);
  const listed = await anonymous.details(game.id);
  expect(listed.json.media.gallery.map((m) => [m.id, m.public])).toEqual([[shot.id, true]]);
  expect(listed.json.media.logo?.altText).toBe('An orange planet');
  const open = await bytes(anonymous, playerPath(shot.id));
  expect(open).toMatchObject({ status: 200, type: 'image/webp', cache: expect.stringMatching(/^public, max-age=(29\d|300)$/), corp: null });
  // A validator answers 304 after the same access check.
  expect((await anonymous.call('GET', playerPath(shot.id), undefined, { 'If-None-Match': open.etag! })).status).toBe(304);
  // HEAD answers as GET, with the length and without the bytes.
  const get = await anonymous.call('GET', playerPath(shot.id));
  const head = await anonymous.call('HEAD', playerPath(shot.id));
  expect(head.status).toBe(200);
  expect(head.text).toBe('');
  for (const header of ['content-type', 'cache-control', 'etag', 'x-content-type-options', 'content-length'])
    expect(head.headers.get(header), header).toBe(get.headers.get(header));
  expect((await anonymous.call('HEAD', playerPath(shot.id), undefined, { 'If-None-Match': open.etag! })).status).toBe(304);

  // An upload the processor refuses (a PNG whose image data isn't a deflate stream) changes nothing players see.
  const broken = await publisher.media(game.workspaceId, game.id, { file: png(640, 360, { pixels: false }), kind: 'screenshot', altText: 'Broken' });
  expect([broken.status, broken.errorCode]).toEqual(['Failed', 'invalid-image']);
  expect((await publisher.game(game.workspaceId, game.id)).isPublished).toBe(true);
  expect((await anonymous.details(game.id)).status).toBe(200);

  const revision = (await publisher.game(game.workspaceId, game.id)).metadataRevision;
  added = await publisher.media(game.workspaceId, game.id, { file: screenshot([200, 40, 90]), kind: 'illustration', altText: 'A red nebula', caption: 'Out there.' });
  expect(added.status).toBe('Ready');
  game = await publisher.game(game.workspaceId, game.id);
  expect([game.isPublished, game.metadataRevision]).toEqual([true, revision + 1]);
  const live = await anonymous.details(game.id);
  expect(live.status).toBe(200);
  expect(live.json.media.gallery.map((m) => m.id)).toEqual([shot.id, added.id]);
  expect((await bytes(anonymous, playerPath(added.id))).status).toBe(200);
  expect((await bytes(anonymous, playerPath(shot.id))).status).toBe(200);
  expect((await publisher.details(game.id, true)).json.media.gallery.map((m) => m.id)).toEqual([shot.id, added.id]);

  await publisher.call('PATCH', `/workspaces/${game.workspaceId}/games/${game.id}/media/${added.id}`, { altText: 'A red nebula, far away', caption: 'Out there.' });
  const updated = await anonymous.details(game.id);
  expect(updated.json.media.gallery.map((m) => [m.altText, m.caption])).toEqual([
    ['A rocket over a blue sky', null],
    ['A red nebula, far away', 'Out there.'],
  ]);
  expect(await bytes(anonymous, playerPath(added.id, 'preview'))).toMatchObject({ status: 200, cache: expect.stringMatching(/^public, max-age=(29\d|300)$/) });
});

test('an operator puts the game at the top of the catalog and takes it out', async ({ browser }) => {
  // What an earlier run left there would take turns with it.
  const operator = new Api('demo');
  for (const old of (await anonymous.get<{ items: { id: string }[] }>('/games?featured=true')).items)
    await operator.call('DELETE', `/games/${old.id}/featured`);

  const { context, page } = await signIn(browser, 'demo', { path: `/artifacts/${game.id}` });
  const featured = page.getByTestId('featured').getByRole('link', { name: game.title }).first();
  await page.getByRole('button', { name: 'Feature on the first page' }).click();
  await expect(page.getByRole('button', { name: 'Remove from the first page' })).toBeVisible();
  await page.goto(APP);
  await expect(featured).toBeVisible();

  await page.goto(`${APP}/artifacts/${game.id}`);
  await page.getByRole('button', { name: 'Remove from the first page' }).click();
  await expect(page.getByRole('button', { name: 'Feature on the first page' })).toBeVisible();
  await context.close();
  expect((await player.call('PUT', `/games/${game.id}/featured`)).status, 'nobody else may choose').toBe(404);
});

test('a hidden game’s images are hidden from players and its publisher', async () => {
  const status = async () => (await bytes(anonymous, playerPath(shot.id))).status;
  await decide(game.id, true);
  await expect.poll(status, { timeout: 45_000, intervals: [1000] }).toBe(404);
  expect((await bytes(player, playerPath(shot.id))).status).toBe(404);
  expect((await bytes(publisher, studioPath(shot.id))).status).toBe(404);
  expect((await bytes(publisher, `/games/${game.id}/media/${shot.id}/full?preview=true`)).status).toBe(404);
  expect((await publisher.studioMedia(game.workspaceId, game.id)).items.every((i) => i.image === null)).toBe(true);
  const upload = await publisher.addMedia(game.workspaceId, game.id, { file: screenshot([10, 200, 10]), kind: 'screenshot', altText: 'Green' });
  expect([upload.status, upload.json.code]).toEqual([409, 'title-hidden']);

  // The game comes back as its publisher left it, which is public.
  await decide(game.id, false);
  await expect.poll(status, { timeout: 45_000, intervals: [1000] }).toBe(200);
  expect((await bytes(publisher, studioPath(shot.id))).status).toBe(200);
});

test('anything but one plain still PNG, JPEG or WebP or a safe drawing is refused, and refused uploads leave nothing behind', async ({ browser }) => {
  const before = (await publisher.studioMedia(game.workspaceId, game.id)).items.length;
  const shotPng = screenshot([90, 90, 90]);
  const drawing = (extra: string) => Buffer.from(`<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 640 360"><rect width="640" height="360" fill="#123456"/>${extra}</svg>`);
  const cases: [string, Parameters<Api['addMedia']>[2], number, string][] = [
    ['HTML named .png', { file: Buffer.from('<!doctype html><script>alert(1)</script>'), kind: 'screenshot', altText: 'x' }, 422, 'invalid-image'],
    ['an SVG with a script', { file: drawing('<script>alert(1)</script>'), name: 'x.svg', type: 'image/svg+xml', kind: 'screenshot', altText: 'x' }, 422, 'invalid-image'],
    ['an SVG with a linked picture', { file: drawing('<image href="https://example.com/x.png" width="9" height="9"/>'), name: 'x.svg', type: 'image/svg+xml', kind: 'screenshot', altText: 'x' }, 422, 'invalid-image'],
    ['an SVG as the logo', { file: drawing(''), name: 'x.svg', type: 'image/svg+xml', kind: 'logo', altText: 'x' }, 415, 'unsupported-image'],
    ['GIF', { file: Buffer.from('GIF89a\x80\x02\x68\x01\x00\x00\x00;', 'latin1'), name: 'x.gif', type: 'image/gif', kind: 'screenshot', altText: 'x' }, 415, 'unsupported-image'],
    ['a ZIP after the image (polyglot)', { file: Buffer.concat([shotPng, markedZip(`polyglot-${RUN}`)]), kind: 'screenshot', altText: 'x' }, 422, 'invalid-image'],
    ['markup in a metadata chunk (polyglot)', { file: png(640, 360, { text: '<html><script>alert(1)</script></html>' }), kind: 'screenshot', altText: 'x' }, 422, 'invalid-image'],
    ['a truncated image', { file: shotPng.subarray(0, shotPng.length - 20), kind: 'screenshot', altText: 'x' }, 422, 'invalid-image'],
    ['a gallery image too small', { file: png(200, 100), kind: 'screenshot', altText: 'x' }, 422, 'image-dimensions'],
    ['a logo too small', { file: png(64, 64), kind: 'logo', altText: 'x' }, 422, 'image-dimensions'],
    ['no alt text', { file: shotPng, kind: 'screenshot' }, 400, 'invalid-request'],
    ['an unknown kind', { file: shotPng, kind: 'banner' as 'logo', altText: 'x' }, 400, 'invalid-request'],
  ];
  for (const [what, image, status, code] of cases) {
    const r = await publisher.addMedia(game.workspaceId, game.id, image);
    expect([r.status, r.json?.code], what).toEqual([status, code]);
  }
  const crossSite = await publisher.addMedia(game.workspaceId, game.id, { file: shotPng, kind: 'screenshot', altText: 'x' }, { 'Sec-Fetch-Site': 'cross-site' });
  expect([crossSite.status, crossSite.json.code]).toEqual([403, 'cross-site-request']);
  expect((await new Api('stranger').addMedia(game.workspaceId, game.id, { file: shotPng, kind: 'screenshot', altText: 'x' })).status).toBe(404);
  expect((await publisher.studioMedia(game.workspaceId, game.id)).items).toHaveLength(before);

  // The studio says why.
  const { context, page } = await signIn(browser, 'publisher', { path: `/w/${workspaceSlug}/games/${game.id}` });
  const editor = page.locator('section', { has: page.getByRole('heading', { name: 'Logo and gallery' }) });
  await editor.locator('#media-file').setInputFiles({ name: 'page.png', mimeType: 'image/png', buffer: Buffer.from('<!doctype html><p>not an image</p>') });
  await editor.locator('#media-alt').fill('Not an image');
  await spend('media');
  await editor.getByTestId('media-upload').click();
  await expect(editor.getByRole('alert')).toBeVisible();
  expect((await publisher.studioMedia(game.workspaceId, game.id)).items).toHaveLength(before);
  await context.close();
});
