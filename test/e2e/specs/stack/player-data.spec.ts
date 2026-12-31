// Deleting a person's Ayrport data (docs/contracts.md): on Your data, after typing their email address and
// confirming, their saves and the works shared with them go in one step, an open session of such a work ends at once,
// and doing it again finds nothing more. Their account, workspaces and own works are managed in Accounts and stay.
import { expect, test } from '@playwright/test';
import { emailOf, team } from '../../lib/accounts.ts';
import { Api, type StudioWork } from '../../lib/api.ts';
import { workFile, openSession } from '../../lib/delivery.ts';
import { APP, RUN } from '../../lib/env.ts';
import { publishingWorkspace, publishPublic, publishTo, readyWork, shareWith } from '../../lib/works.ts';
import { signIn } from '../../lib/session.ts';

const publisher = new Api('publisher');
// Someone new each run, so their data is exactly what this spec gives them.
const leaver = new Api(`leaver-${RUN}`);
let teamWork: StudioWork;
let sharedWork: StudioWork;
let ownWork: StudioWork;

test.beforeAll(async () => {
  // They play and save in their team's work and in one shared with them, and publish a work of their own.
  const crew = await team('leaver-crew', 'Leaver crew', 'publisher', { [leaver.username!]: 'Viewer' });
  teamWork = await publishTo(publisher, await readyWork(publisher, crew.id, 'leaver-team-work'), 'Team');
  sharedWork = await publishTo(publisher, await readyWork(publisher, await publishingWorkspace(publisher), 'leaver-shared-work'), 'People');
  await shareWith(publisher, sharedWork, leaver);
  for (const work of [teamWork, sharedWork])
    expect((await leaver.call('PUT', `/works/${work.id}/saves/main`, { data: { level: 3 } }, { 'If-None-Match': '*' })).status).toBe(200);
  ownWork = await publishPublic(leaver, await readyWork(leaver, await publishingWorkspace(leaver), 'leaver-own-work'));
});

test('a person deletes their data at once, and again finds nothing', async ({ browser }) => {
  const session = await openSession(leaver, sharedWork.id);
  expect((await workFile(session.host, '/index.html', { cookie: session.cookie })).status).toBe(200);

  const { context, page } = await signIn(browser, leaver.username!, { path: '/me/data' });
  await expect(page.getByRole('heading', { name: 'Your Ayrport data' })).toBeVisible();
  const confirm = page.getByTestId('delete-my-data');
  await expect(confirm).toBeDisabled();
  await page.getByLabel(/To confirm, type your email address/).fill(emailOf(leaver).toUpperCase());
  await confirm.click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Delete my data' }).click();
  const done = page.getByTestId('data-deleted');
  await expect(done).toContainText('Your Ayrport data was deleted');
  await expect(done).toContainText('Saves removed: 2.');
  await expect(done.getByTestId('account-link')).toBeVisible();

  expect((await workFile(session.host, '/index.html', { cookie: session.cookie })).status).toBe(404);
  expect((await leaver.details(sharedWork.id)).status).toBe(404);
  expect(await leaver.mySaves()).toEqual([]);
  const again = await leaver.deleteMyData(emailOf(leaver));
  expect(again.status).toBe(200);
  expect(Object.values(again.json.deleted).filter((count) => count !== 0), again.text).toEqual([]);

  // Their membership and their own workspace's work are Accounts' business and stay.
  expect((await leaver.details(teamWork.id)).status).toBe(200);
  expect((await leaver.work(ownWork.workspaceId, ownWork.id)).isPublished).toBe(true);
  await page.getByRole('link', { name: 'Back to home' }).click();
  await expect(page).toHaveURL(`${APP}/artifacts`);
  await context.close();
});
