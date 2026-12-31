// Sharing a work with someone who has no account yet (docs/contracts.md): the publisher invites their email address in
// the studio, and Accounts emails the link that the studio shows; the person opens it signed out, signs in on Accounts' page (the token never travels
// there) with that verified address, accepts and plays. The link works once and for nobody else; the share shows
// the address, never the person's subject, and is revoked by its id; a withdrawn link stops working.
// An expired one can be renewed when the person asks.
import { expect, test } from '@playwright/test';
import { emailOf, subjectOf } from '../../lib/accounts.ts';
import { Api, type StudioWork } from '../../lib/api.ts';
import { ACCOUNTS, APP, RUN } from '../../lib/env.ts';
import { publishingWorkspace, publishTo, readyWork } from '../../lib/works.ts';
import { play } from '../../lib/player.ts';
import { fillForm, signIn, visitor } from '../../lib/session.ts';
import { psql } from '../../lib/stack.ts';

test.describe.configure({ mode: 'serial' });

const publisher = new Api('publisher');
const stranger = new Api('stranger');
// Nobody by this name exists until the link is opened.
const newcomerName = `newcomer-${RUN}`;
const newcomer = new Api(newcomerName);
let work: StudioWork;
let workspaceSlug = '';
let link: URL;

const invitationId = () => link.pathname.split('/').pop()!;
const token = () => new URLSearchParams(link.hash.slice(1)).get('token');

test.beforeAll(async () => {
  const workspaceId = await publishingWorkspace(publisher);
  workspaceSlug = (await publisher.personal()).slug;
  work = await publishTo(publisher, await readyWork(publisher, workspaceId, 'shared-by-link'), 'People');
});

test('the publisher invites an address without an account', async ({ browser }) => {
  const { context, page } = await signIn(browser, 'publisher', { path: `/w/${workspaceSlug}/works/${work.id}` });
  const people = page.getByTestId('people');
  await people.locator('#person').fill(emailOf(newcomer));
  await people.getByRole('button', { name: 'Invite', exact: true }).click();
  const field = page.getByTestId('share-link-value');
  await expect(field).toHaveValue(new RegExp(`/shares/[0-9a-f-]{36}#token=`));
  link = new URL(await field.inputValue());
  expect(link.pathname).toBe(`/shares/${invitationId()}`);
  await expect(people.getByTestId('share-link')).toContainText(`We emailed this link to ${emailOf(newcomer)}`);
  await expect(people.getByTestId('share-invitations')).toContainText(emailOf(newcomer));
  await context.close();

  // Someone else holding the link learns only that it isn't theirs.
  const refused = await stranger.acceptShare(invitationId(), token());
  expect([refused.status, refused.json.code]).toEqual([403, 'invitation-recipient-mismatch']);
});

test('the newcomer opens it signed out, signs in with that address, accepts and plays', async ({ browser }) => {
  const { context, page } = await visitor(browser, link.pathname + link.hash);
  // The token leaves the address bar at once.
  await expect(page).toHaveURL(`${APP}/shares/${invitationId()}`);
  const card = page.getByTestId('share-sign-in');
  await expect(card).toContainText('the email address the invitation was sent to');

  await card.getByRole('button', { name: 'Sign in' }).click();
  await page.waitForURL((url) => url.href.startsWith(ACCOUNTS));
  expect(page.url()).not.toContain(token()!);
  await fillForm(page, newcomerName);
  await page.waitForURL(`${APP}/shares/${invitationId()}`, { timeout: 30_000 });
  const row = page.getByTestId(`share-${invitationId()}`);
  await expect(row).toContainText(work.title);
  await row.getByTestId('accept').click();
  await page.waitForURL(`${APP}/artifacts/${work.id}`);
  await expect(page.getByRole('heading', { name: work.title })).toBeVisible();
  await play(page, work.id);
  await context.close();

  const again = await newcomer.acceptShare(invitationId(), token());
  expect([again.status, again.json.code]).toEqual([409, 'invitation-answered']);
});

test('the share shows the address, not the subject, and revoking it by id ends access', async () => {
  const subject = await subjectOf(newcomerName);
  const shares = await publisher.people(work.workspaceId, work.id);
  const share = shares.find((s) => s.email === emailOf(newcomer));
  expect(JSON.stringify(shares)).not.toContain(subject);

  await publisher.unshare(work.workspaceId, work.id, share!.id);
  expect((await newcomer.details(work.id)).status).toBe(404);
});

test('a withdrawn link stops working', async ({ browser }) => {
  const late = new Api(`late-${RUN}`);
  const created = await publisher.inviteToPlay(work.workspaceId, work.id, emailOf(late));
  expect(created.status).toBe(201);
  const { context, page } = await signIn(browser, 'publisher', { path: `/w/${workspaceSlug}/works/${work.id}` });
  await page.getByRole('button', { name: `Withdraw the invitation to ${emailOf(late)}` }).click();
  await expect(page.getByTestId('people')).not.toContainText(emailOf(late));
  await context.close();

  const refused = await late.acceptShare(created.json.id, created.json.token);
  expect([refused.status, refused.json.code]).toEqual([410, 'invitation-revoked']);
});

test('whoever an expired link was for asks for a new one, and Renew makes the same link work', async ({ browser }) => {
  const asker = new Api(`asker-${RUN}`);
  const created = await publisher.inviteToPlay(work.workspaceId, work.id, emailOf(asker));
  psql(`UPDATE "WorkShareInvitations" SET "ExpiresAt" = now() - interval '1 day' WHERE "Id" = '${created.json.id}'`);

  const { context, page } = await signIn(browser, `asker-${RUN}`, { path: `/shares/${created.json.id}#token=${created.json.token}` });
  const row = page.getByTestId(`share-${created.json.id}`);
  await expect(row).toContainText('Expired');
  await row.getByRole('button', { name: `Ask for a new invitation to ${work.title}` }).click();
  await expect(row).toContainText('You asked for a new invitation');

  const studio = await signIn(browser, 'publisher', { path: '/notifications' });
  await studio.page.getByRole('link', { name: `${emailOf(asker)} asks for a new invitation to ${work.title}` }).click();
  await studio.page.waitForURL(`**/works/${work.id}*`);
  await studio.page.getByRole('button', { name: `Renew the invitation to ${emailOf(asker)}` }).click();
  await expect(studio.page.getByTestId('share-invitations')).toContainText('link expires');
  await studio.context.close();

  await page.reload();
  await row.getByTestId('accept').click();
  await page.waitForURL(`${APP}/artifacts/${work.id}`);
  await expect(page.getByRole('heading', { name: work.title })).toBeVisible();
  await context.close();
});
