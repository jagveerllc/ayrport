// axe on every page a person reaches, as someone who publishes, so every page has content. What needs several titles,
// collections or previews to have any is in specs/browser/accessibility.spec.ts.
import { expect, test, type Page } from '@playwright/test';
import { personalWorkspace } from '../../lib/accounts.ts';
import { Api } from '../../lib/api.ts';
import { Assistant } from '../../lib/assistant.ts';
import { expectAccessible } from '../../lib/axe.ts';
import { APP } from '../../lib/env.ts';
import { nextVersion, publishPublic, readyWork, textProject, unique } from '../../lib/works.ts';
import { play } from '../../lib/player.ts';
import { signIn } from '../../lib/session.ts';

test.describe.configure({ mode: 'serial' });

const demo = new Api('demo');

/** A phone held sideways: between the widths of a phone and of a tablet, where rows of buttons get too long. */
async function expectFitsBetweenWidths(page: Page, state: string): Promise<void> {
  const size = page.viewportSize()!;
  await page.setViewportSize({ width: 667, height: 375 });
  const wider = () => page.evaluate(() => document.documentElement.scrollWidth - innerWidth);
  await expect.poll(wider, { message: `${state} is wider than a window of 667 px`, timeout: 5_000 }).toBeLessThanOrEqual(0);
  await page.setViewportSize(size);
}

async function visitAll(page: Page, pages: [string, string][]): Promise<void> {
  for (const [state, path] of pages) {
    await page.goto(APP + path);
    await expectAccessible(page, state);
    await expectFitsBetweenWidths(page, state);
  }
}

test('every page passes axe, menus open and at a phone width', async ({ browser }) => {
  const personal = await personalWorkspace(demo);
  const work = await publishPublic(demo, await readyWork(demo, personal.id, 'a11y'));
  const at = (hours: number) => new Date(Date.now() + hours * 3_600_000).toISOString();
  const jam = await demo.post<{ id: string }>('/jams', {
    title: 'A jam', theme: 'Rockets', description: '', startsAt: at(-1), endsAt: at(1), votingEndsAt: at(2),
  });
  await demo.call('PUT', `/jams/${jam.id}/entries/${work.id}`);
  const { context, page } = await signIn(browser, 'demo');
  await page.emulateMedia({ reducedMotion: 'reduce' });

  await visitAll(page, [
    ['every title', '/artifacts'],
    ['what they follow', '/artifacts?following=true'],
    ['Explore', '/explore'],
    ["a maker's page", `/u/${personal.slug}`],
    ['someone who is not here', '/u/nobody-here'],
    ['Collections', '/collections'],
    ['a new collection', '/collections/new'],
    ['what they saved', '/saved'],
    ["a title's page", `/artifacts/${work.id}`],
    ['Game jams', '/jams'],
    ['a game jam with an entry', `/jams/${jam.id}`],
    ['Notifications', '/notifications'],
    ['My cloud saves', '/me/saves'],
    ['Your data', '/me/data'],
    ['Games shared with you', '/shares'],
    ['Settings', '/settings'],
    ['the settings of notifications', '/settings/notifications'],
    ['Feed and playback', '/settings/explore'],
    ['API keys', '/settings/api-keys'],
    ['Connect an assistant', '/connect'],
    ['the studio', `/w/${personal.slug}`],
    ["a game in the studio", `/w/${personal.slug}/works/${work.id}`],
    ["a workspace's settings", `/w/${personal.slug}/settings`],
    ['Publishing', `/w/${personal.slug}/settings/publishing`],
    ['storage and downloads', `/w/${personal.slug}/settings/files`],
    ['a page that does not exist', '/no-such-page'],
  ]);

  await page.goto(`${APP}/jams/${jam.id}`);
  await page.getByRole('button', { name: 'Edit', exact: true }).click();
  await expect(page.getByTestId('jam-form')).toBeVisible();
  await expectAccessible(page, "an operator's form for a game jam");
  await demo.call('DELETE', `/jams/${jam.id}`);

  await page.goto(APP + '/artifacts');
  await page.getByTestId('user-menu').click();
  await expect(page.getByRole('menu')).toBeVisible();
  await expectAccessible(page, 'the account menu open');

  // A version with mature themes asks first. The choice counts for the player too.
  const next = await nextVersion(work, 'mature', { content: { audience: 'mature', notes: ['Rockets are lost.'] } });
  await demo.activate(personal.id, work.id, (await demo.ready(personal.id, next)).releaseId);
  await page.goto(`${APP}/artifacts/${work.id}`);
  await expect(page.getByText('Rockets are lost.')).toBeVisible();
  await expectAccessible(page, 'the content notice');
  await page.getByRole('button', { name: 'Show this artifact' }).click();
  await expect(page.getByRole('link', { name: 'Play', exact: true })).toBeVisible();

  // The player, with the work running (its frame excluded).
  await play(page, work.id);
  await expectAccessible(page, 'the player');
  await page.getByRole('button', { name: 'Comments' }).first().click();
  await expect(page.getByRole('dialog', { name: `Comments on ${work.title}` })).toBeVisible();
  await expectAccessible(page, "the player's comments");

  // What that play says in its studio.
  await page.goto(`${APP}/w/${personal.slug}/works/${work.id}`);
  await page.getByRole('tab', { name: 'Statistics' }).click();
  await expect(page.getByTestId('plays-sources')).toBeVisible();
  await expectAccessible(page, "a game's statistics");

  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(APP + '/artifacts');
  await expect(page.getByTestId('tab-bar')).toBeVisible();
  await expectAccessible(page, 'a phone width with the bar below');
  await page.setViewportSize({ width: 844, height: 390 });
  await page.getByRole('button', { name: 'Menu', exact: true }).click();
  await expect(page.locator('#app-menu')).toBeVisible();
  await expectAccessible(page, 'a phone on its side with the menu open');
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(`${APP}/artifacts/${work.id}`);
  await expectAccessible(page, "a game's page at a phone width");
  await context.close();
});

test('Studio passes axe in both themes, with and without an answer of the AI model', async ({ browser }) => {
  const personal = await personalWorkspace(demo);
  const editor = await Assistant.of(demo, ['ayrport.read', 'ayrport.write', 'ayrport.project']);
  const { titleId } = await editor.tool<{ titleId: string }>('ayrport_create_project', {
    title: unique('a11y-poem'), requestId: crypto.randomUUID(),
    project: textProject('Waves', { 'index.html': '<h1>Waves</h1>' }),
  });
  const { upload } = await editor.tool('ayrport_save_artifact', { titleId });
  const { context, page } = await signIn(browser, 'demo');
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await visitAll(page, [
    ['the files a chat needs', new URL(upload!.page).pathname + new URL(upload!.page).hash],
    ['a link for files that has ended', '/send'],
    ['the multimedia editor', `/w/${personal.slug}/works/${titleId}`],
  ]);
  const shown = page.getByRole('group', { name: 'Show' });
  await expectFitsBetweenWidths(page, 'Ask, before anything was asked');
  for (const name of ['Check', 'Publish']) {
    await page.getByRole('tab', { name, exact: true }).click();
    await expectAccessible(page, name);
    await expectFitsBetweenWidths(page, name);
  }
  // Where the files and the preview have no room side by side.
  await page.setViewportSize({ width: 390, height: 844 });
  await page.getByRole('tab', { name: 'Make', exact: true }).click();
  for (const name of ['Ask', 'Files', 'Preview']) {
    await shown.getByRole('button', { name }).click();
    await expectAccessible(page, `${name} of a draft on a phone`);
  }
  await context.close();
});

test('what the AI model planned, made and changed passes axe in both themes', async ({ browser }) => {
  const { slug } = await personalWorkspace(demo);
  const { context, page } = await signIn(browser, 'demo', { path: `/w/${slug}` });
  await page.emulateMedia({ reducedMotion: 'reduce' });
  const check = async (name: string) => {
    await expectAccessible(page, name);
    await expectFitsBetweenWidths(page, name);
  };
  await check('the box for an idea');
  await page.getByLabel('What do you want to make?').fill('The tide, in one button');
  await page.getByRole('button', { name: /^Plan it, about / }).click();
  await expect(page.getByTestId('plan')).toBeVisible({ timeout: 30_000 });
  await check('a plan with a question');
  await page.getByRole('button', { name: /^Make it, about / }).click();
  await page.getByLabel('What should change?').fill('Let it go out');
  await page.getByRole('button', { name: /^Change it, about / }).click();
  const asks = page.getByTestId('asks');
  await expect(asks).toContainText('The tide is out now.', { timeout: 60_000 });
  await asks.locator('summary').first().click();
  await check('what a change did');
  await context.close();
});
