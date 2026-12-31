// Publishing requires a validated release and the creator's explicit choice. New uploads stay private until activated.
import { createServer } from 'node:http';
import type { AddressInfo } from 'node:net';
import { expect, test } from '@playwright/test';
import { Api } from '../../lib/api.ts';
import { gameFile, openSession } from '../../lib/delivery.ts';
import { APP, RUN } from '../../lib/env.ts';
import { markedZip, publishingWorkspace, sampleZipPath, unique } from '../../lib/games.ts';
import { oldLinks } from '../../lib/old-links.ts';
import { spend } from '../../lib/pace.ts';
import { GAME_FRAME, catchRocket, play, serviceStatus } from '../../lib/player.ts';
import { signIn, visitor } from '../../lib/session.ts';

test.describe.configure({ mode: 'serial' });

const publisher = new Api('publisher');
const player = new Api('player');
const anonymous = new Api();
const title = `Rocket Run ${RUN}`;
let workspaceId = '';
let workspaceSlug = '';
let gameId = '';
let firstRelease = '';

test.beforeAll(async () => {
  workspaceId = await publishingWorkspace(publisher);
  workspaceSlug = (await publisher.personal()).slug;
});

test('the publisher creates a game, uploads the sample until it is Ready and previews it privately', async ({ browser }) => {
  const { context, page } = await signIn(browser, 'publisher', { path: '/studio' });
  await expect(page).toHaveURL(new RegExp(`/w/${workspaceSlug}$`));
  await page.locator('#game-title').fill(title);
  await page.getByRole('button', { name: 'Create draft' }).click();
  // A new draft opens at once, with what is left to do and the upload in front.
  await expect(page.getByRole('heading', { name: title, level: 1 })).toBeVisible();
  await expect(page.getByTestId('publish-steps').getByRole('listitem')).toHaveCount(4);
  gameId = page.url().split('/games/')[1]!;
  await expect(page.getByTestId('title-status')).toHaveText('Draft');

  await page.locator('#game-zip').setInputFiles(sampleZipPath());
  await spend('upload');
  await page.getByRole('button', { name: 'Upload version' }).click();
  await expect(page.getByText('Your version is ready.')).toBeVisible( { timeout: 90_000 });
  firstRelease = (await publisher.game(workspaceId, gameId)).activeReleaseId!;
  expect(firstRelease, 'the first validated release of an unpublished game becomes active').toBeTruthy();

  // Nobody else can see the draft, and only its editors can preview it.
  expect((await player.details(gameId)).status).toBe(404);
  expect((await anonymous.details(gameId)).status).toBe(404);
  expect((await player.launch(gameId, true)).status).toBe(404);
  expect((await player.call('GET', `/workspaces/${workspaceId}/games/${gameId}`)).status).toBe(404);

  // The page shows the release the worker activated as soon as the upload is ready, without a refresh.
  await expect(page.getByText('· Goes live when you publish')).toBeVisible();
  await spend('launch', 2);
  await page.getByRole('link', { name: 'Open private preview' }).click();
  // The active release needs no release in the link, so the player shows no "release players may not have" note.
  await expect(page).toHaveURL(new RegExp(`/artifacts/${gameId}/open\\?preview=true$`));
  await expect(page.getByTestId('preview-release')).toHaveCount(0);
  const frame = page.frameLocator(GAME_FRAME);
  await catchRocket(frame, 3);
  await context.close();
});

test('the creator publishes a validated build directly for everyone', async ({ browser }) => {
  const { context, page } = await signIn(browser, 'publisher', { path: `/w/${workspaceSlug}/games/${gameId}` });
  await page.getByRole('button', { name: /Set the price and who can open it/ }).click();
  await expect(page.locator('#audience')).toBeFocused();
  await expect(page.locator('#who')).toHaveValue('Public');
  // Publishing saves what is typed in the details too.
  await page.getByLabel('Description').fill('Catch the rocket ten times.');
  await expect(page.getByRole('button', { name: 'Publish artifact' })).toBeEnabled();
  expect((await anonymous.details(gameId)).status).toBe(404);
  await page.getByRole('button', { name: 'Publish artifact' }).click();
  await expect(page.getByTestId('title-status')).toHaveText('Published');
  await expect(page.getByRole('button', { name: 'Take artifact offline' })).toBeVisible();
  await context.close();
});

test('the catalog lists the game, and the player and an anonymous visitor play it', async ({ browser }) => {
  const guest = await visitor(browser, '/artifacts');
  await guest.page.getByRole('link', { name: title, exact: true }).click();
  await expect(guest.page.getByRole('heading', { name: title })).toBeVisible();
  await spend('launch', 2);
  await guest.page.getByRole('link', { name: 'Play', exact: true }).click();
  const guestFrame = guest.page.frameLocator(GAME_FRAME);
  await catchRocket(guestFrame, 2);
  await expect(guest.page.getByText('Your progress stays on this device. Sign in to keep it in your account.')).toBeVisible();
  await expect(serviceStatus(guestFrame)).toHaveText('Sign in to Ayrport to use game services.');
  await guest.context.close();

  const { context, page } = await signIn(browser, 'player');
  await page.goto(`${APP}/artifacts`);
  await expect(page.getByRole('link', { name: title, exact: true })).toBeVisible();
  const frame = await play(page, gameId);
  await catchRocket(frame, 1);
  await expect(serviceStatus(frame)).toContainText('Ayrport connected.');
  await context.close();
});

test('a link to the public game shows what it is, and search engines find it', async ({ request }) => {
  const page = await (await request.get(`${APP}/artifacts/${gameId}`)).text();
  expect(page).toContain(`<title>${title} · Ayrport</title>`);
  expect(page).toContain(`<link rel="canonical" href="${APP}/artifacts/${gameId}">`);
  expect(page).toContain('<meta property="og:description"');
  expect(page).toContain('<script type="application/ld+json">');
  expect(page).toContain('<main class="public-title-preview">');
  expect(page).toContain(`<h1 dir="auto">${title}</h1>`);
  const alias = await request.get(`${APP}/artifacts/rocket-run--${gameId}?utm_source=guide`, { maxRedirects: 0 });
  expect(alias.status()).toBe(308);
  expect(new URL(alias.headers()['location']!, APP).href).toBe(`${APP}/artifacts/${gameId}?utm_source=guide`);
  expect(page).not.toContain('content="noindex');
  // The app's own head is for every other page, a title that isn't public included.
  for (const path of ['/', '/artifacts', `/artifacts/${crypto.randomUUID()}`]) {
    const fallback = await (await request.get(APP + path)).text();
    expect(fallback).toContain('<title>Games, stories and music in your browser | Ayrport</title>');
    expect(fallback).toContain('content="noindex, follow"');
    expect(fallback).not.toContain('<main class="public-title-preview">');
  }
  expect(await (await request.get(`${APP}/robots.txt`)).text()).toContain(`Sitemap: ${APP}/sitemap.xml`);
  expect((await request.get(`${APP}/sitemap.xml`)).headers()['content-type']).toContain('application/xml');
});

test('an old address leads to the titles that are like it, for whoever doesn’t run the app too', async ({ request }) => {
  for (const [to, addresses] of Object.entries(oldLinks))
    for (const from of addresses) {
      const answer = await request.get(APP + from, { maxRedirects: 0 });
      expect([answer.status(), new URL(answer.headers()['location'] ?? '', APP).href], from).toEqual([308, APP + to]);
    }
});

test('another site can frame the card of the public game, which opens it here, and nothing else', async ({ page, context }) => {
  // A server of its own: the browser keeps a page that a route makes up away from local addresses.
  const blog = createServer((_, response) =>
    response.setHeader('Content-Type', 'text/html').end(
      [`/api/pages/titles/${gameId}/card`, `/artifacts/${gameId}`].map((path) => `<iframe src="${APP}${path}"></iframe>`).join('')
    )
  );
  await new Promise<void>((ready) => blog.listen(0, '127.0.0.1', ready));
  await page.goto(`http://127.0.0.1:${(blog.address() as AddressInfo).port}`);
  const shown = page.frameLocator('iframe').first();
  await expect(shown.getByRole('heading', { name: title })).toBeVisible();
  await expect.poll(() => page.frames().at(-1)!.url()).toContain('chrome-error:');
  const opened = context.waitForEvent('page');
  await shown.getByRole('link', { name: 'Play on Ayrport' }).click();
  await expect(await opened).toHaveURL(`${APP}/artifacts/${gameId}`);
  blog.close();
});

test('the creator publishes a newer version without interrupting existing sessions', async ({ browser }) => {
  const upload = await publisher.upload(workspaceId, gameId, markedZip(`second-${RUN}`));
  expect(upload.status).toBe('Ready');
  const second = upload.releaseId!;
  // Uploading alone does not replace what players receive.
  expect((await publisher.game(workspaceId, gameId)).activeReleaseId).toBe(firstRelease);
  expect((await publisher.releases(workspaceId, gameId)).some((r) => r.id === second)).toBe(true);
  const old = await openSession(anonymous, gameId);
  const served = await gameFile(old.host, '/index.html', { cookie: old.cookie });
  expect(served.status).toBe(200);
  expect(served.text).not.toContain('data-build=');
  expect((await anonymous.catalog()).map((g) => g.id)).toContain(gameId);

  // The game's page in the studio says that it waits, and puts it live in one step.
  const { context, page } = await signIn(browser, 'publisher', { path: `/w/${workspaceSlug}/games/${gameId}` });
  const waiting = page.getByTestId('newer-version');
  await expect(waiting).toContainText('Visitors still get the one you published.');
  await waiting.getByRole('button', { name: 'Publish this version' }).click();
  await expect(page.getByText('This version is live.')).toBeVisible();
  await expect(waiting).toHaveCount(0);
  await context.close();
  expect(await publisher.game(workspaceId, gameId)).toMatchObject({ isPublished: true, activeReleaseId: second });

  // A session keeps the release it launched, so a game in progress isn't broken; new launches run the new one.
  const kept = await gameFile(old.host, '/index.html', { cookie: old.cookie });
  expect(kept.status).toBe(200);
  expect(kept.text).not.toContain('data-build=');
  const fresh = await openSession(anonymous, gameId);
  expect((await gameFile(fresh.host, '/index.html', { cookie: fresh.cookie })).text).toContain(`data-build="second-${RUN}"`);
  const guest = await visitor(browser);
  const frame = await play(guest.page, gameId);
  await expect(frame.locator('main')).toHaveAttribute('data-build', `second-${RUN}`);
  await guest.context.close();
});

test.describe('the studio after a first upload', () => {
  test('shows the validated release as active and offers its private preview without a refresh', async ({ browser }) => {
    const game = await publisher.createGame(workspaceId, unique('first-upload'), `First upload ${RUN}`);
    const { context, page } = await signIn(browser, 'publisher', { path: `/w/${workspaceSlug}/games/${game.id}` });
    await page.locator('#game-zip').setInputFiles(sampleZipPath());
    await spend('upload');
    await page.getByRole('button', { name: 'Upload version' }).click();
    await expect(page.getByText('Your version is ready.')).toBeVisible( { timeout: 90_000 });
    expect((await publisher.game(workspaceId, game.id)).activeReleaseId).toBeTruthy();
    try {
      await expect(page.getByRole('link', { name: 'Open private preview' })).toBeVisible({ timeout: 5_000 });
      await expect(page.getByText('· Goes live when you publish')).toBeVisible({ timeout: 1_000 });
    } finally {
      await context.close();
    }
  });
});
