// Publishing requires a validated release and the creator's explicit choice. New uploads stay private until activated.
import { createServer } from 'node:http';
import type { AddressInfo } from 'node:net';
import { expect, test } from '@playwright/test';
import { Api } from '../../lib/api.ts';
import { workFile, openSession } from '../../lib/delivery.ts';
import { APP, RUN } from '../../lib/env.ts';
import { markedZip, publishingWorkspace, sampleZipPath } from '../../lib/works.ts';
import { oldLinks } from '../../lib/old-links.ts';
import { spend } from '../../lib/pace.ts';
import { WORK_FRAME, catchRocket, play, serviceStatus } from '../../lib/player.ts';
import { signIn, visitor } from '../../lib/session.ts';

test.describe.configure({ mode: 'serial' });

const publisher = new Api('publisher');
const player = new Api('player');
const anonymous = new Api();
const title = `Rocket Run ${RUN}`;
let workspaceId = '';
let workspaceSlug = '';
let workId = '';
let firstRelease = '';

test.beforeAll(async () => {
  workspaceId = await publishingWorkspace(publisher);
  workspaceSlug = (await publisher.personal()).slug;
});

test('the publisher creates a game, uploads the sample until it is Ready and previews it privately', async ({ browser }) => {
  const { context, page } = await signIn(browser, 'publisher', { path: '/studio', fresh: true });
  await expect(page).toHaveURL(new RegExp(`/w/${workspaceSlug}$`));
  await page.getByRole('button', { name: 'Upload ZIP' }).click();
  await page.getByLabel('Web release ZIP').setInputFiles(sampleZipPath());
  await page.locator('#work-title').fill(title);
  await page.getByRole('button', { name: 'Create draft' }).click();
  // A new draft opens at once, with what is left to do and the file that waits to be sent.
  await expect(page.getByRole('heading', { name: title, level: 1 })).toBeVisible();
  await expect(page.getByTestId('publish-steps').getByRole('listitem')).toHaveCount(4);
  workId = new URL(page.url()).pathname.split('/works/')[1]!;
  await expect(page.getByTestId('title-status')).toHaveText('Draft');

  await spend('upload');
  await page.getByRole('button', { name: 'Upload version' }).click();
  await expect(page.getByText('Your version is ready.')).toBeVisible( { timeout: 90_000 });
  // A version is only offered: nothing is active before somebody publishes it.
  expect((await publisher.work(workspaceId, workId)).activeReleaseId).toBeNull();
  const releases = await publisher.releases(workspaceId, workId);
  expect(releases).toHaveLength(1);
  firstRelease = releases[0]!.id;

  // Nobody else can see the draft, and only its editors can preview it.
  expect((await player.details(workId)).status).toBe(404);
  expect((await anonymous.details(workId)).status).toBe(404);
  expect((await player.launch(workId, true)).status).toBe(404);
  expect((await player.call('GET', `/workspaces/${workspaceId}/works/${workId}`)).status).toBe(404);

  // The page chooses the version as soon as it is ready, without a refresh.
  await expect(page.getByText('· Goes live when you publish')).toBeVisible();
  await spend('launch', 2);
  await page.getByRole('link', { name: 'Open private preview' }).click();
  await expect(page).toHaveURL(new RegExp(`/artifacts/${workId}/open\\?preview=true&release=${firstRelease}$`));
  await expect(page.getByTestId('preview-release')).toBeVisible();
  const frame = page.frameLocator(WORK_FRAME);
  await catchRocket(frame, 3);
  await context.close();
});

test('the creator publishes a validated build directly for everyone', async ({ browser }) => {
  const { context, page } = await signIn(browser, 'publisher', { path: `/w/${workspaceSlug}/works/${workId}` });
  await page.getByRole('button', { name: /Set the price and who can open it/ }).click();
  await expect(page.locator('#audience')).toBeFocused();
  await expect(page.locator('#who')).toHaveValue('Public');
  // Publishing saves what is typed in the details too.
  await page.getByLabel('Description').fill('Catch the rocket ten times.');
  await expect(page.getByRole('button', { name: 'Publish artifact' })).toBeEnabled();
  expect((await anonymous.details(workId)).status).toBe(404);
  await page.getByRole('button', { name: 'Publish artifact' }).click();
  await expect(page.getByTestId('title-status')).toHaveText('Published');
  await expect(page.getByRole('button', { name: 'Take artifact offline' })).toBeVisible();
  expect((await publisher.work(workspaceId, workId)).activeReleaseId).toBe(firstRelease);
  await context.close();
});

test('the catalog lists the game, and the player and an anonymous visitor play it', async ({ browser }) => {
  const guest = await visitor(browser, '/artifacts');
  await guest.page.getByRole('link', { name: title, exact: true }).click();
  await expect(guest.page.getByRole('heading', { name: title })).toBeVisible();
  await spend('launch', 2);
  await guest.page.getByRole('link', { name: 'Play', exact: true }).click();
  const guestFrame = guest.page.frameLocator(WORK_FRAME);
  await catchRocket(guestFrame, 2);
  await expect(guest.page.getByText('Your progress stays on this device. Sign in to keep it in your account.')).toBeVisible();
  await expect(serviceStatus(guestFrame)).toHaveText('Sign in to Ayrport to use game services.');
  await guest.context.close();

  const { context, page } = await signIn(browser, 'player');
  await page.goto(`${APP}/artifacts`);
  await expect(page.getByRole('link', { name: title, exact: true })).toBeVisible();
  const frame = await play(page, workId);
  await catchRocket(frame, 1);
  await expect(serviceStatus(frame)).toContainText('Ayrport connected.');
  await context.close();
});

test('a link to the public game shows what it is, and search engines find it', async ({ request }) => {
  const page = await (await request.get(`${APP}/artifacts/${workId}`)).text();
  expect(page).toContain(`<title>${title} · Ayrport</title>`);
  expect(page).toContain(`<link rel="canonical" href="${APP}/artifacts/${workId}">`);
  expect(page).toContain('<meta property="og:description"');
  expect(page).toContain('<script type="application/ld+json">');
  expect(page).toContain('<main class="public-title-preview">');
  expect(page).toContain(`<h1 dir="auto">${title}</h1>`);
  const alias = await request.get(`${APP}/artifacts/rocket-run--${workId}?utm_source=guide`, { maxRedirects: 0 });
  expect(alias.status()).toBe(308);
  expect(new URL(alias.headers()['location']!, APP).href).toBe(`${APP}/artifacts/${workId}?utm_source=guide`);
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
      expect([answer.status(), new URL(answer.headers()['location'] ?? '', APP).href], from).toEqual([302, APP + to]);
    }
});

test('another site can frame the card of the public game, which opens it here, and nothing else', async ({ page, context }) => {
  // A server of its own: the browser keeps a page that a route makes up away from local addresses.
  const blog = createServer((_, response) =>
    response.setHeader('Content-Type', 'text/html').end(
      [`/api/pages/titles/${workId}/card`, `/artifacts/${workId}`].map((path) => `<iframe src="${APP}${path}"></iframe>`).join('')
    )
  );
  await new Promise<void>((ready) => blog.listen(0, '127.0.0.1', ready));
  await page.goto(`http://127.0.0.1:${(blog.address() as AddressInfo).port}`);
  const shown = page.frameLocator('iframe').first();
  await expect(shown.getByRole('heading', { name: title })).toBeVisible();
  await expect.poll(() => page.frames().at(-1)!.url()).toContain('chrome-error:');
  const opened = context.waitForEvent('page');
  await shown.getByRole('link', { name: 'Play on Ayrport' }).click();
  await expect(await opened).toHaveURL(`${APP}/artifacts/${workId}`);
  blog.close();
});

test('the creator publishes a newer version without interrupting existing sessions', async ({ browser }) => {
  const upload = await publisher.upload(workspaceId, workId, markedZip(`second-${RUN}`));
  expect(upload.status).toBe('Ready');
  const second = upload.releaseId!;
  // Uploading alone does not replace what players receive.
  expect((await publisher.work(workspaceId, workId)).activeReleaseId).toBe(firstRelease);
  expect((await publisher.releases(workspaceId, workId)).some((r) => r.id === second)).toBe(true);
  const old = await openSession(anonymous, workId);
  const served = await workFile(old.host, '/index.html', { cookie: old.cookie });
  expect(served.status).toBe(200);
  expect(served.text).not.toContain('data-build=');
  expect((await anonymous.catalog()).map((g) => g.id)).toContain(workId);

  // The work's page in the studio says that it waits, and puts it live in one step.
  const { context, page } = await signIn(browser, 'publisher', { path: `/w/${workspaceSlug}/works/${workId}` });
  const waiting = page.getByTestId('newer-version');
  await expect(waiting).toContainText('Visitors still get the one you published.');
  await waiting.getByRole('button', { name: 'Publish this version' }).click();
  await expect(page.getByText('This version is live.')).toBeVisible();
  await expect(waiting).toHaveCount(0);
  await context.close();
  expect(await publisher.work(workspaceId, workId)).toMatchObject({ isPublished: true, activeReleaseId: second });

  // A session keeps the release it launched, so a work in progress isn't broken; new launches run the new one.
  const kept = await workFile(old.host, '/index.html', { cookie: old.cookie });
  expect(kept.status).toBe(200);
  expect(kept.text).not.toContain('data-build=');
  const fresh = await openSession(anonymous, workId);
  expect((await workFile(fresh.host, '/index.html', { cookie: fresh.cookie })).text).toContain(`data-build="second-${RUN}"`);
  const guest = await visitor(browser);
  const frame = await play(guest.page, workId);
  await expect(frame.locator('main')).toHaveAttribute('data-build', `second-${RUN}`);
  await guest.context.close();
});
