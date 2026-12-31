// Creator Studio: everything about a title on one page, from its first word to a version that people open, and back to a file.
import { readFileSync } from 'node:fs';
import { expect, test, type Browser, type Page } from '@playwright/test';
import { open } from '../../../../spa/ayrport/node_modules/@jagveerllc/ayrport-file/dist/index.js';
import { team } from '../../lib/accounts.ts';
import { Api } from '../../lib/api.ts';
import { APP } from '../../lib/env.ts';
import { spend } from '../../lib/pace.ts';
import { WORK_FRAME } from '../../lib/player.ts';
import { signIn, withAssistant } from '../../lib/session.ts';
import { ayrFile, publishPublic, readyWork, textProject, titleOf, unique } from '../../lib/works.ts';

/** What the tests do in Studio. */
function studio(page: Page) {
  const button = (name: string) => page.getByRole('button', { name, exact: true });
  const version = page.getByTestId('new-version');
  return {
    button, version,
    tab: (name: string) => page.getByRole('tab', { name, exact: true }).click(),
    code: page.getByLabel('Edit index.html', { exact: true }),
    preview: page.frameLocator('iframe[title="Private preview"]'),
    saved: () => expect(page.getByTestId('draft-state')).toHaveText('Saved', { timeout: 30_000 }),
    publish: async () => {
      await version.getByRole('button', { name: 'Publish', exact: true }).click();
      await expect(page.getByTestId('title-status')).toHaveText('Published', { timeout: 60_000 });
    },
    file: async (press: () => Promise<void>) => {
      const [download] = await Promise.all([page.waitForEvent('download'), press()]);
      return readFileSync((await download.path())!);
    },
  };
}

/** The page of a workspace, where a title begins. */
async function start(browser: Browser, title: string) {
  const { slug } = await new Api('publisher').personal();
  const { page, context } = await signIn(browser, 'publisher', { path: '/w/' + slug });
  await page.getByLabel('Title', { exact: true }).fill(title);
  await page.getByRole('button', { name: 'Create draft', exact: true }).click();
  await expect(page).toHaveURL(/\/works\/[\w-]+$/, { timeout: 30_000 });
  return { page, context, slug, ...studio(page) };
}

const within = async (page: Page) =>
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBeTruthy();

test('a work goes from an empty page to published on one page, and an old version comes back', async ({ browser }, info) => {
  const title = titleOf('lighthouse');
  const { page, context, slug, code, preview, ...at } = await start(browser, title);
  await expect(code).toHaveValue(new RegExp(`<h1>${title}</h1>`));
  await expect(preview.getByRole('heading')).toHaveText(title, { timeout: 30_000 });
  await code.fill((await code.inputValue()).replace(`<h1>${title}</h1>`, '<h1>Keep the light on</h1>'));
  await at.saved();
  await expect(preview.getByRole('heading')).toHaveText('Keep the light on', { timeout: 30_000 });
  await page.reload();
  await expect(code).toHaveValue(/Keep the light on/);
  await page.screenshot({ path: info.outputPath('make.png'), fullPage: true });
  const desktop = page.viewportSize()!;
  await page.setViewportSize({ width: 390, height: 844 });
  await within(page);
  await at.button('Preview').click();
  await expect(preview.getByRole('heading')).toHaveText('Keep the light on', { timeout: 30_000 });
  await page.screenshot({ path: info.outputPath('make-phone.png'), fullPage: true });
  await page.setViewportSize(desktop);

  // What is missing leads to where it is filled in.
  await at.tab('Check');
  const check = page.getByTestId('draft-check');
  await expect(check.getByRole('heading', { name: /to fix/ })).toBeVisible();
  await page.screenshot({ path: info.outputPath('check.png'), fullPage: true });
  await check.getByRole('button', { name: /Fill it in/ }).first().click();
  await page.getByLabel('What it is about', { exact: true }).fill('Somebody has to stay awake.');
  await at.button('Write the title on a color').click();
  await at.saved();
  await at.tab('Check');
  await expect(check.getByRole('heading', { name: 'Ready to publish' })).toBeVisible();
  await at.button('Go to Publish').click();

  // Nobody else gets it before its maker says whom it is for.
  const publish = at.version.getByRole('button', { name: 'Publish', exact: true });
  await expect(publish).toBeDisabled();
  // Not check(): the question goes away with its answer, so nothing is left to be checked.
  await page.getByTestId('ask-audience').getByLabel('Everyone').click();
  await page.screenshot({ path: info.outputPath('publish.png'), fullPage: true });
  await at.publish();
  await expect(at.version).toContainText('Your draft is version 1.0.0');

  // The next version has the next number, and people get it with one press.
  await at.tab('Make');
  await code.fill('<!doctype html><html lang="en"><title>Fog</title><h1>Fog tonight</h1></html>');
  await at.saved();
  await at.tab('Publish');
  await expect(at.version.getByLabel('Version', { exact: true })).toHaveValue('1.0.1');
  await at.version.getByLabel('What is new', { exact: true }).fill('Fog');
  await publish.click();
  await expect(at.version).toContainText('Your draft is version 1.0.1', { timeout: 60_000 });
  await spend('launch', 1);
  const reader = await browser.newPage();
  await reader.goto(`${APP}/u/${slug}/${title.toLowerCase().replace(/\W+/g, '-')}/open`);
  await expect(reader.frameLocator(WORK_FRAME).getByRole('heading')).toHaveText('Fog tonight', { timeout: 30_000 });
  await reader.close();

  // The newest version is the first in the list.
  await page.getByRole('button', { name: 'Open in Make' }).nth(1).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Replace the draft' }).click();
  await expect(code).toHaveValue(/Keep the light on/);
  await context.close();
});

test('a file that Studio didn’t make is opened, changed, published and downloaded, with its source for its makers', async ({ browser }) => {
  const maker = new Api('publisher');
  const { slug } = await maker.personal();
  const { page, context } = await signIn(browser, 'publisher', { path: '/w/' + slug });
  const at = studio(page);
  const title = titleOf('harbour');
  const given = {
    title, version: '2.3.0', 'example.org:mood': 'calm', categories: ['poem'],
    chapters: [{ id: 'dusk', title: 'Dusk', entry: 'index.html?at=dusk' }],
  };
  const original = await ayrFile(given, {
    'index.html': '<!doctype html><html lang="en"><title>Harbour</title><h1>Low tide</h1></html>',
    'source/source.json': '{"kind":"example.org:notes"}', 'source/notes.md': 'The first tide.',
  });
  await at.button('From files').click();
  const [chooser] = await Promise.all([page.waitForEvent('filechooser'), at.button('Open a file').click()]);
  await chooser.setFiles({ name: 'harbour.ayr', mimeType: '', buffer: original });
  await expect(page.getByRole('heading', { name: title, level: 1 })).toBeVisible({ timeout: 30_000 });
  await expect(at.code).toHaveValue(/Low tide/);
  await at.code.fill((await at.code.inputValue()).replace('Low tide', 'High tide'));
  await at.saved();
  await at.tab('Publish');
  await at.publish();

  const whole = await at.file(() => page.getByTestId('download-release').first().click());
  const before = await open(new Blob([new Uint8Array(original)]));
  const after = await open(new Blob([new Uint8Array(whole)]));
  expect(after.contents).toMatchObject({ ...given, version: '2.3.0', id: before.contents.id });
  expect([...after.entries.keys()].filter((name) => name.startsWith('source/')).sort()).toEqual(['source/notes.md', 'source/source.json']);
  expect(new TextDecoder().decode(await after.read('index.html'))).toContain('High tide');

  // The one for others has no source.
  await at.tab('Make');
  const shared = await at.file(async () => {
    await page.locator('#make').getByRole('button', { name: 'Download', exact: true }).click();
    await page.getByRole('dialog').getByRole('button', { name: 'Without the source' }).click();
  });
  expect([...(await open(new Blob([new Uint8Array(shared)]))).entries.keys()].join()).not.toContain('source/');
  await context.close();
});

test('a file that breaks the format isn’t taken, and says why', async ({ browser }) => {
  const { slug } = await new Api('publisher').personal();
  const { page, context } = await signIn(browser, 'publisher', { path: '/w/' + slug });
  const { button } = studio(page);
  await button('From files').click();
  for (const [name, buffer] of [['text.ayr', Buffer.from('Not a file of the format')], ['cut.ayr', (await ayrFile({ title: 'Cut' }, { 'index.html': '<p>Cut' })).subarray(0, 400)]] as const) {
    const [chooser] = await Promise.all([page.waitForEvent('filechooser'), button('Open a file').click()]);
    await chooser.setFiles({ name, mimeType: '', buffer });
    await expect(page.locator('#new-work').getByRole('alert')).toBeVisible();
    await expect(page).toHaveURL(new RegExp(`/w/${slug}$`));
  }
  await context.close();
});

test('an assistant proposal changes only the selected text after review, then undo restores it', async ({ browser }) => {
  const proposals: unknown[] = [];
  // Use the real shared draft and role checks. Simulate only the assistant, which needs an AI model.
  const title = titleOf('welcome');
  const { slug } = await new Api('publisher').personal();
  const { page, context } = await signIn(browser, 'publisher', { path: '/w/' + slug });
  const { button, code, saved } = studio(page);
  await withAssistant(page, (request) => {
    proposals.push(request);
    return { summary: 'Revised the greeting', edits: [{ path: 'index.html', text: 'Welcome aboard!' }] };
  });
  await page.getByLabel('Title', { exact: true }).fill(title);
  await button('Create draft').click();
  const before = await code.inputValue();
  const start = before.indexOf(`${title}</h1>`);
  expect(start).toBeGreaterThanOrEqual(0);
  await code.evaluate((editor: HTMLTextAreaElement, [from, to]) => {
    editor.focus();
    editor.setSelectionRange(from!, to!);
  }, [start, start + title.length]);
  await button('Ask the Assistant').click();
  await page.locator('#studio-request').fill('Welcome the passenger');
  await button('Request proposal').click();
  await expect(button('Apply to shared draft')).toBeVisible();
  expect(proposals).toMatchObject([{ files: [{ path: 'index.html', start, end: start + title.length }] }]);
  expect(JSON.stringify(proposals)).not.toContain(title);
  await button('Apply to shared draft').click();
  await expect(button('Undo changes')).toBeVisible();
  await saved();
  await button('Undo changes').click();
  await expect(page.getByText('Previous source restored.')).toBeVisible();
  await page.reload();
  await expect(code).toHaveValue(before);
  await context.close();
});

test('a change on top of somebody else’s is compared with it first, and nobody’s text is lost', async ({ browser }) => {
  const owner = new Api('publisher');
  const { id, slug } = await team('two-editors', 'Two editors', owner.name, { 'second-editor': 'Member' });
  const title = await owner.createWork(id, unique('Harbour'), textProject('Harbour', { 'index.html': '<p>Low tide</p>' }));
  const open = async (person: string) => {
    const { page, context } = await signIn(browser, person, { path: `/w/${slug}/works/${title.id}` });
    const at = studio(page);
    await expect(at.code).toHaveValue('<p>Low tide</p>');
    return { page, context, ...at, conflict: page.getByTestId('draft-conflict') };
  };
  const [mine, theirs] = [await open(owner.name), await open('second-editor')];

  await theirs.code.fill('<p>High tide</p>');
  await theirs.saved();

  await mine.code.fill('<p>Spring tide</p>');
  await expect(mine.conflict).toBeVisible();
  await expect(mine.code).toHaveValue('<p>Spring tide</p>');
  await mine.button('Compare').click();
  await expect(mine.conflict).toContainText('index.html');
  await mine.button('Keep mine for everybody').click();
  await expect(mine.conflict).toBeHidden();
  await mine.saved();

  await theirs.code.fill('<p>Neap tide</p>');
  await theirs.button('Compare').click();
  await theirs.button('Take the newer one').click();
  await expect(theirs.code).toHaveValue('<p>Spring tide</p>');
  await Promise.all([mine.context.close(), theirs.context.close()]);
});

test('with a version and no draft, its files can be opened', async ({ browser }) => {
  const maker = new Api('publisher');
  const { id, slug } = await maker.personal();
  const work = await publishPublic(maker, await readyWork(maker, id, 'reopened'));
  const { page, context } = await signIn(browser, 'publisher', { path: `/w/${slug}/works/${work.id}` });
  const at = studio(page);
  await at.tab('Make');
  await at.button('Open version 1.0.0').click();
  await expect(at.code).toHaveValue(/<main>/, { timeout: 30_000 });
  await at.saved();
  await context.close();
});
