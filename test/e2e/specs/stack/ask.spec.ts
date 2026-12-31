// From an idea to a work and back, with a stand-in for the AI model (lib/model.mjs). Everything else is real.
import { expect, test, type Browser } from '@playwright/test';
import { team, usageOf } from '../../lib/accounts.ts';
import { signIn } from '../../lib/session.ts';

async function start(browser: Browser, name: string, idea: string) {
  const { id, slug } = await team(name.toLowerCase(), name, 'publisher');
  const { page, context } = await signIn(browser, 'publisher', { path: '/w/' + slug });
  await page.getByLabel('What do you want to make?').fill(idea);
  await page.getByRole('button', { name: /^Plan it, about / }).click();
  const button = (name: RegExp) => page.getByRole('button', { name });
  const shown = page.frameLocator('iframe[title="Private preview"]').getByRole('heading');
  return { page, context, workspace: id, button, shown, asks: page.getByTestId('asks').locator('> li') };
}

test('an idea becomes a plan, a version and a changed version, and each step can be undone', async ({ browser }, info) => {
  const { page, context, workspace, button, shown, asks } = await start(browser, 'Tides', 'The tide, in one button');
  const plan = page.getByTestId('plan');
  await expect(plan.getByRole('heading', { name: 'High tide' })).toBeVisible({ timeout: 30_000 });
  await plan.getByLabel('At night').check();
  await button(/^Make it, about /).click();
  await expect(shown).toHaveText('High tide', { timeout: 60_000 });

  await page.getByLabel('What should change?').fill('Let it go out');
  await button(/^Change it, about /).click();
  await expect(shown).toHaveText('Low tide', { timeout: 60_000 });
  await expect(asks.first()).toContainText('The tide is out now.');
  await page.screenshot({ path: info.outputPath('changed.png'), fullPage: true });

  await button(/^Undo ?: Let it go out/).click();
  await expect(shown).toHaveText('High tide', { timeout: 30_000 });
  await button(/^Bring it back ?: Let it go out/).click();
  await expect(shown).toHaveText('Low tide', { timeout: 30_000 });

  // The files are what the last step left, for everybody and after a while too.
  await expect(page.getByTestId('draft-state')).toHaveText('Saved', { timeout: 30_000 });
  await page.reload();
  await expect(shown).toHaveText('Low tide', { timeout: 30_000 });
  await expect(button(/^Undo ?: Let it go out/)).toBeVisible();

  // Three requests of 1,000 tokens in and 200 out were paid for, and nothing is held back any more.
  const used = await usageOf(workspace);
  expect(used.map(({ state }) => state)).toEqual(['committed', 'committed', 'committed']);
  expect(new Set(used.map((one) => one.used)).size).toBe(1);
  expect(used[0]!.used).toBeGreaterThan(0);
  await context.close();
});

test('a request that fails says so, and costs nothing', async ({ browser }) => {
  const { page, context, workspace, asks, button } = await start(browser, 'Breaks', 'Break off');
  await expect(asks.first()).toContainText('It cost nothing.', { timeout: 60_000 });
  await expect(button(/^Plan it, about /)).toBeEnabled();
  expect((await usageOf(workspace)).filter(({ state }) => state !== 'released')).toEqual([]);
  await expect(page.getByTestId('plan')).toBeHidden();
  await context.close();
});
