// Handles and profiles (docs/workspaces.md, "Handles and profiles"): people and Teams have them in Accounts, for every
// app. Publishing for everyone needs a handle, each title names its maker, and their page lists what they published. A
// follow and a block made here count at once.
import { expect, test } from '@playwright/test';
import { accounts, person, personalWorkspace, team } from '../../lib/accounts.ts';
import { Api, type StudioWork } from '../../lib/api.ts';
import { ACCOUNTS, APP, RUN } from '../../lib/env.ts';
import { publishPublic, publishTo, readyWork } from '../../lib/works.ts';
import { fillForm, signIn, visitor } from '../../lib/session.ts';

test.describe.configure({ mode: 'serial' });

const maker = new Api(`profile-maker-${RUN}`);
const fan = new Api(`profile-fan-${RUN}`);
let work: StudioWork;

test('publishing for everyone waits for a handle, which people choose when they first sign in', async ({ browser }) => {
  await accounts('POST', '/people', { username: maker.username, name: 'Their Full Name', handle: null });
  const { id } = await maker.personal();
  work = await readyWork(maker, id, 'handle');
  await maker.updateWork(id, work.id, { audience: 'Public' });
  const early = await maker.call<{ code: string; links: { welcome: string } }>(
    'PUT', `/workspaces/${id}/works/${work.id}/publication`, { published: true, stateToken: (await maker.work(id, work.id)).stateToken });
  expect([early.status, early.json.code]).toEqual([409, 'handle-needed']);
  expect(early.json.links.welcome).toContain('/welcome');

  const context = await browser.newContext();
  const page = await context.newPage();
  await page.goto(`${APP}/artifacts`);
  await page.getByTestId('sign-in').first().click();
  await fillForm(page, maker.username!);
  await page.waitForURL((url) => url.href.startsWith(`${ACCOUNTS}/welcome`));
  await page.getByLabel('Handle').fill(maker.username!);
  await page.getByRole('button').click();
  await expect(page).toHaveURL(`${APP}/artifacts`);

  work = await publishPublic(maker, work);
  await page.goto(`${APP}/artifacts/${work.id}`);
  const byline = page.getByTestId('work-maker').getByRole('link');
  await expect(byline).toContainText(`@${maker.username}`);
  await byline.click();
  await expect(page).toHaveURL(`${APP}/u/${maker.username}`);
  // The name of their account is theirs alone.
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(`@${maker.username}`);
  await expect(page.locator('body')).not.toContainText('Their Full Name');
  await expect(page.locator('app-maker-works').getByRole('link', { name: work.title })).toHaveAttribute('href', `/u/${maker.username}/${work.slug}`);
  await context.close();
});

test('a Team stands by its name, and has a page once it has something public', async ({ browser }) => {
  const crew = await team('profile-crew', 'Profile crew', maker.username!);
  let own = await publishTo(maker, await readyWork(maker, crew.id, 'profile-crew-work'), 'Unlisted');
  const { context, page } = await visitor(browser, `/artifacts/${own.id}`);
  const byline = page.getByTestId('work-maker');
  await expect(byline).toContainText(crew.name);
  await expect(byline.getByRole('link')).toHaveCount(0);
  await page.goto(`${APP}/u/${crew.slug}`);
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(`There is no @${crew.slug} here`);

  own = await publishTo(maker, own, 'Public');
  await page.goto(`${APP}/artifacts/${own.id}`);
  await byline.getByRole('link').click();
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(crew.name);
  await context.close();
});

test('people follow a maker, comment under their handle, and show their name on scoreboards', async ({ browser }) => {
  await person(fan.username!);
  const { context, page } = await signIn(browser, fan.username!, { path: `/u/${maker.username}` });
  await page.getByRole('button', { name: 'Follow', exact: true }).click();
  await expect(page.getByRole('button', { name: '1 follower' })).toBeVisible();
  await page.goto(`${APP}/artifacts`);
  await page.getByRole('button', { name: 'Following', exact: true }).click();
  await expect(page).toHaveURL(`${APP}/artifacts?following=true`);
  await expect(page.locator('app-catalog-tile').getByRole('link', { name: work.title }).first()).toBeVisible();
  expect((await fan.get<{ items: unknown[] }>('/works?following=true')).items).toHaveLength(1);

  await page.goto(`${APP}/artifacts/${work.id}`);
  await page.getByLabel('Comment', { exact: true }).fill('The last level is great');
  await page.getByRole('button', { name: 'Post comment' }).click();
  await expect(page.locator('app-comment-row')).toContainText(`@${fan.username}`);

  expect((await fan.service(work.id, 'scores.submit', { board: 'rockets', score: 7 })).status).toBe(200);
  await page.reload();
  await expect(page.getByTestId('work-boards')).toContainText('Anonymous (you)');
  // The name goes to this work alone.
  await page.getByTestId('name-for-work').check();
  await page.reload();
  await expect(page.getByTestId('name-for-work')).toBeChecked();
  const seen = await visitor(browser, `/artifacts/${work.id}`);
  await expect(seen.page.getByTestId('work-boards').getByRole('link')).toHaveAttribute('href', `/u/${fan.username}`);
  await page.goto(`${APP}/me/data`);
  await page.getByRole('button', { name: 'Take my name back everywhere' }).click();
  await expect(page.getByText('No game shows your name now.')).toBeVisible();
  await seen.page.reload();
  await expect(seen.page.getByTestId('work-boards')).toContainText('Anonymous');
  await seen.context.close();
  await context.close();
});

test('after a block neither sees what the other made', async ({ browser }) => {
  const { context, page } = await signIn(browser, maker.username!, { path: `/u/${fan.username}` });
  await page.getByRole('button', { name: 'Block', exact: true }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Block' }).click();
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(`You blocked @${fan.username}`);
  expect((await fan.details(work.id)).status).toBe(404);
  expect((await fan.get<{ items: unknown[] }>(`/makers/${(await personalWorkspace(maker)).id}/works`)).items).toEqual([]);
  expect((await new Api().details(work.id)).status).toBe(200);

  await page.getByRole('button', { name: 'Unblock' }).click();
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(`@${fan.username}`);
  expect((await fan.details(work.id)).status).toBe(200);
  await context.close();
});
