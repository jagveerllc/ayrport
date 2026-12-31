// A work jam (docs/contracts.md, "Work jams"): an operator announces it, a creator enters the work they made for it, a
// player votes, and everyone sees the result.
import { expect, test } from '@playwright/test';
import { Api } from '../../lib/api.ts';
import { publishingWorkspace, publishPublic, readyWork, unique } from '../../lib/works.ts';
import { signIn, visitor } from '../../lib/session.ts';

const operator = new Api('demo');
const publisher = new Api('publisher');

/** Times from now, in minutes. */
const dates = (startsAt: number, endsAt: number, votingEndsAt: number) => Object.fromEntries(
  Object.entries({ startsAt, endsAt, votingEndsAt })
    .map(([name, minutes]) => [name, new Date(Date.now() + minutes * 60_000).toISOString()]));

test('a jam from its announcement to its result', async ({ browser }) => {
  const title = unique('Winter jam');
  const texts = { title, theme: 'Only one light', description: 'One room, one evening.' };

  const host = await signIn(browser, 'demo', { path: '/jams' });
  await host.page.getByRole('button', { name: 'New game jam' }).click();
  const form = host.page.getByTestId('jam-form');
  await form.getByLabel('Title').fill(title);
  await form.getByLabel('Theme').fill(texts.theme);
  await form.getByLabel('Rules and details').fill(texts.description);
  await form.getByLabel('Starts').fill('2099-01-01T10:00');
  await form.getByLabel('Entries close').fill('2099-01-08T10:00');
  await form.getByLabel('Voting ends').fill('2099-01-15T10:00');
  await form.getByRole('button', { name: 'Create game jam' }).click();
  await expect(host.page.getByRole('heading', { name: title, level: 1 })).toBeVisible();
  await expect(host.page.getByTestId('jam-theme')).toContainText(texts.theme);
  const path = new URL(host.page.url()).pathname;
  const move = (...at: [number, number, number]) => operator.call('PUT', path, { ...texts, ...dates(...at) });
  await host.context.close();

  // Nobody else learns the theme early, a link preview included.
  const guest = await visitor(browser, path);
  await expect(guest.page.getByText('The theme shows when the jam starts.')).toBeVisible();
  await expect(guest.page.locator('body')).not.toContainText(texts.theme);
  expect(await (await guest.page.request.get(guest.page.url())).text()).not.toContain(texts.theme);

  await move(-1, 60, 120);
  const work = await publishPublic(publisher, await readyWork(publisher, await publishingWorkspace(publisher), 'jam'));
  const creator = await signIn(browser, 'publisher', { path: '/artifacts' });
  await creator.page.getByTestId('jam-banner').click();
  const enter = creator.page.getByTestId('jam-enter');
  await enter.getByLabel('Your game').selectOption(work.title);
  await enter.getByRole('button', { name: 'Enter', exact: true }).click();
  await expect(creator.page.getByRole('heading', { name: '1 entry' })).toBeVisible();
  await expect(creator.page.getByRole('heading', { name: work.title })).toBeVisible();

  await move(-3, -1, 60);
  await creator.page.reload();
  await expect(creator.page.getByText('From your workspace')).toBeVisible();
  await expect(creator.page.getByRole('button', { name: /Vote/ })).toHaveCount(0);
  await creator.context.close();

  const player = await signIn(browser, 'player', { path });
  await player.page.getByRole('button', { name: /Vote/ }).click();
  await expect(player.page.getByTestId('votes-left')).toHaveText('You have 2 votes left.');
  await expect(player.page.getByRole('button', { name: /Vote/ })).toHaveAttribute('aria-pressed', 'true');
  await player.context.close();
  await guest.page.reload();
  await expect(guest.page.getByRole('button', { name: 'Sign in to vote' })).toBeVisible();
  await expect(guest.page.getByTestId('jam-votes')).toHaveCount(0);

  await move(-4, -3, -1);
  await guest.page.reload();
  await expect(guest.page.getByTestId('jam-votes')).toHaveText(/1 vote\s*Winner/);
  expect(await (await guest.page.request.get(guest.page.url())).text()).toContain(texts.theme);
  await guest.context.close();
  await operator.call('DELETE', path);
});
