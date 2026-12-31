import { randomUUID } from 'node:crypto';
import { expect, test } from '@playwright/test';
import { team } from '../../lib/accounts.ts';
import { Api } from '../../lib/api.ts';
import { unique } from '../../lib/games.ts';
import { spend } from '../../lib/pace.ts';
import { signIn } from '../../lib/session.ts';

test('create, edit, reload, preview, save a version and restore a private project', async ({ browser }, info) => {
  const workspace = await new Api('publisher').personal();
  const { page, context } = await signIn(browser, 'publisher', { path: '/w/' + workspace.slug });
  const button = (name: string) => page.getByRole('button', { name, exact: true });
  await button('Start blank').click();
  await page.locator('#game-title').fill('Lighthouse keeper');
  await button('Create draft').click();
  await expect(page).toHaveURL(/\/edit$/, { timeout: 30000 });
  const code = page.getByLabel('Edit index.html', { exact: true });
  await expect(code).toBeVisible();
  await code.fill((await code.inputValue()).replace('Hello, world.', 'Keep the light on'));
  await button('Save draft').click();
  await expect(page.getByText('Saved', { exact: true })).toBeVisible();
  await page.reload();
  await expect(code).toHaveValue(/Keep the light on/);
  const desktop = page.viewportSize()!;
  await page.setViewportSize({ width: 390, height: 844 });
  await expect(button('Test')).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBeTruthy();
  await page.screenshot({path: info.outputPath('source-mobile.png'), fullPage: true});
  await page.setViewportSize(desktop);
  await page.screenshot({path: info.outputPath('source-desktop.png'), fullPage: true});
  await button('Test').click();
  const frame = page.frameLocator('iframe[title="Private preview"]');
  await expect(frame.getByRole('heading')).toHaveText('Keep the light on', { timeout: 30000 });
  await frame.getByRole('button').click();
  await button('Save version').click();
  await expect(button('Confirm and save')).toBeDisabled();
  await page.getByRole('checkbox', { name: /I checked that this version opens/ }).check();
  await spend('upload');
  await button('Confirm and save').click();
  await expect(button('Restore source')).toBeVisible({ timeout: 60000 });
  await button('Files & code').click();
  await code.fill('<h1>New draft</h1>');
  await button('Save draft').click();
  await expect(page.getByText('Saved', { exact: true })).toBeVisible();
  await button('History').click();
  await button('Restore source').click();
  await expect(page.getByRole('alertdialog', { name: 'Replace the current draft?' })).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(button('Restore source')).toBeFocused();
  await button('Restore source').click();
  await button('Replace draft').click();
  await expect(code).toHaveValue(/Keep the light on/);
  await button('Examples').click();
  await page.getByRole('button', {name: /Paper Lighthouse/}).click();
  await button('Replace draft').click();
  await expect(code).toHaveValue(/The Paper Lighthouse/);
  await button('Test').click();
  await expect(frame.getByRole('heading', { name: 'The Paper Lighthouse' })).toBeVisible({timeout: 30000});
  await expect(frame.getByLabel('Chapter')).toBeVisible();
  await context.close();
});

test('an assistant proposal changes only the selected text after review, then undo restores it', async ({ browser }) => {
  const workspace = await new Api('publisher').personal();
  const { page, context } = await signIn(browser, 'publisher', { path: '/w/' + workspace.slug });
  const button = (name: string) => page.getByRole('button', { name, exact: true });
  const proposals: unknown[] = [];
  // Use the real shared draft and role checks. Simulate only the optional assistant endpoint.
  await page.route('**/draft/assistant', async (route) => {
    if (route.request().method() === 'GET') {
      await route.fulfill({ json: { enabled: true, provider: 'Test provider', disclosure: 'Local fixture',
        notice: 'version-one', maximumMicros: 5000, maximumFiles: 4, maximumCharacters: 16000 } });
      return;
    }
    const requested = route.request().postDataJSON();
    proposals.push(requested);
    const { requestId, revision, releaseRevision } = requested;
    await route.fulfill({ json: { requestId, revision, releaseRevision, summary: 'Revised the greeting',
      edits: [{ path: 'index.html', text: 'Welcome aboard!' }] } });
  });
  await button('Start blank').click();
  await page.locator('#game-title').fill('Welcome aboard');
  await button('Create draft').click();
  const code = page.getByLabel('Edit index.html', { exact: true });
  const before = await code.inputValue();
  const start = before.indexOf('Hello, world.');
  expect(start).toBeGreaterThanOrEqual(0);
  await code.evaluate((editor: HTMLTextAreaElement, at) => {
    editor.focus();
    editor.setSelectionRange(at, at + 'Hello, world.'.length);
  }, start);
  await button('Ask the Assistant').click();
  await page.locator('#studio-request').fill('Welcome the passenger');
  await page.getByRole('checkbox', { name: /I agree to send/ }).check();
  await button('Request proposal').click();
  await expect(button('Apply to shared draft')).toBeVisible();
  expect(proposals).toMatchObject([{ files: [{ path: 'index.html', start, end: start + 'Hello, world.'.length }] }]);
  expect(JSON.stringify(proposals)).not.toContain('Hello, world.');
  await expect(code).toHaveValue(before);
  await button('Apply to shared draft').click();
  await expect(button('Undo changes')).toBeVisible();
  await expect(code).toHaveValue(before.replace('Hello, world.', 'Welcome aboard!'));
  await button('Undo changes').click();
  await expect(page.getByText('Previous source restored.')).toBeVisible();
  await page.reload();
  await expect(code).toHaveValue(before);
  await context.close();
});

test('a change on top of somebody else’s is compared with it first, and nobody’s text is lost', async ({ browser }) => {
  const owner = new Api('publisher');
  const { id, slug } = await team('two-editors', 'Two editors', owner.name, { 'second-editor': 'Member' });
  const initialDraft = { kit: 'artifact-v1', recipe: 'static-v1', files: [{ path: 'index.html', text: '<p>Low tide</p>' }] };
  const title = await owner.ok<{ id: string }>('POST', `/workspaces/${id}/games`, { title: unique('Harbour'), initialDraft },
    { 'Idempotency-Key': randomUUID() });
  const open = async (person: string) => {
    const { page, context } = await signIn(browser, person, { path: `/w/${slug}/games/${title.id}/edit` });
    const button = (name: string) => page.getByRole('button', { name, exact: true });
    const code = page.getByLabel('Edit index.html', { exact: true });
    await expect(code).toHaveValue('<p>Low tide</p>');
    return { page, context, button, code };
  };
  const [mine, theirs] = [await open(owner.name), await open('second-editor')];

  await theirs.code.fill('<p>High tide</p>');
  await theirs.button('Save draft').click();
  await expect(theirs.page.getByText('Saved', { exact: true })).toBeVisible();

  await mine.code.fill('<p>Spring tide</p>');
  await mine.button('Save draft').click();
  const changed = mine.page.getByRole('alert').filter({ hasText: 'The shared project changed' });
  await expect(changed).toBeVisible();
  await expect(mine.code).toHaveValue('<p>Spring tide</p>');
  await expect(mine.button('Save draft')).toBeDisabled();
  await changed.getByRole('button', { name: 'Compare' }).click();
  await expect(changed).toContainText('index.html');
  await changed.getByRole('button', { name: 'Use my draft for the team' }).click();
  await expect(changed).toBeHidden();
  await expect(mine.page.getByText('Saved', { exact: true })).toBeVisible();

  await theirs.code.fill('<p>Neap tide</p>');
  await theirs.button('Save draft').click();
  const answer = theirs.page.getByRole('alert').filter({ hasText: 'The shared project changed' });
  await answer.getByRole('button', { name: 'Compare' }).click();
  await answer.getByRole('button', { name: 'Replace my edits with the latest draft' }).click();
  await expect(theirs.code).toHaveValue('<p>Spring tide</p>');
  await Promise.all([mine.context.close(), theirs.context.close()]);
});
