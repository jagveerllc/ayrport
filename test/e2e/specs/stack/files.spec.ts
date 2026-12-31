// Whole titles on the whole stack: every .ayr file of the folder E2E_FILES is uploaded, published, found, opened, previewed,
// opened again and downloaded, each as its player and as its maker would do it. Without a folder the sample stands for them.
import { readdirSync, readFileSync } from 'node:fs';
import { createHash } from 'node:crypto';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { open } from '../../../../spa/ayrport/node_modules/@jagveerllc/ayrport-file/dist/index.js';
import { personalWorkspace } from '../../lib/accounts.ts';
import { Api, type StudioWork } from '../../lib/api.ts';
import { openSession, workFile } from '../../lib/delivery.ts';
import { APP, RUN } from '../../lib/env.ts';
import { spend } from '../../lib/pace.ts';
import { WORK_FRAME } from '../../lib/player.ts';
import { signIn } from '../../lib/session.ts';
import { publishPublic, readyWork, sampleFile } from '../../lib/works.ts';

const folder = process.env['E2E_FILES'];
const names = folder ? readdirSync(folder).filter((name) => name.endsWith('.ayr')) : ['the sample'];
const maker = new Api(`files-${RUN}`);

/** Everything that went wrong in the page and in the work. */
function troubles(page: Page): string[] {
  const heard: string[] = [];
  page.on('pageerror', (error) => heard.push(error.message));
  page.on('console', (message) => {
    if (message.type() !== 'error') return;
    const text = message.text();
    // A work may not take the focus from what somebody does on the page. The player gives it the focus when it starts.
    if (text.includes('focus-without-user-activation')) return;
    // The page that ends a start allows no script, not even the one that Playwright's trace puts into every page.
    if (/^Blocked script execution in '[^']*\/__ayr\/[^/']+\/close'/.test(text)) return;
    heard.push(text);
  });
  return heard;
}

/** The work draws something: its frame isn't one color. `blank` counts them, because the app's page may not. */
async function expectDrawn(page: Page, blank: Page): Promise<void> {
  const colors = async () => {
    const picture = await page.locator(WORK_FRAME).screenshot();
    return blank.evaluate(async (data) => {
      const image = await createImageBitmap(await (await fetch(data)).blob());
      const canvas = new OffscreenCanvas(64, 64).getContext('2d')!;
      canvas.drawImage(image, 0, 0, 64, 64);
      const { data: pixels } = canvas.getImageData(0, 0, 64, 64);
      const seen = new Set<string>();
      for (let i = 0; i < pixels.length; i += 4) seen.add([pixels[i]! >> 4, pixels[i + 1]! >> 4, pixels[i + 2]! >> 4].join());
      return seen.size;
    }, `data:image/png;base64,${picture.toString('base64')}`);
  };
  await expect.poll(colors, { timeout: 90_000 }).toBeGreaterThan(4);
}

for (const name of names) {
  test(`${name}: from its file to a player and back to a file`, async ({ browser }, info) => {
    test.setTimeout(240_000);
    const file = folder ? readFileSync(join(folder, name)) : await sampleFile();
    const { contents } = await open(new Blob([new Uint8Array(file)]));
    let work: StudioWork;

    await test.step('upload and publish', async () => {
      work = await publishPublic(maker, await readyWork(maker, (await personalWorkspace(maker)).id, name, file));
      await maker.updateWork(work.workspaceId, work.id, { download: true });
    });

    const { context, page } = await signIn(browser, 'player', { path: '/artifacts' });
    const heard = troubles(page);

    await test.step('find it, with what its maker says', async () => {
      await page.goto(`${APP}/artifacts?q=${encodeURIComponent(contents.title)}`);
      // Somebody else can have published the same file here.
      await page.getByRole('link', { name: contents.title, exact: true }).and(page.locator(`[href^="/u/${maker.username}/"]`)).click();
      await expect(page.getByRole('heading', { name: contents.title, level: 1 })).toBeVisible();
      await expect(page).toHaveURL(`${APP}/u/${maker.username}/${work.slug}`);
      for (const { name: creator } of contents.creators) await expect(page.locator('main')).toContainText(creator);
      await info.attach('page', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });
    });

    await test.step('open it, and again', async () => {
      const blank = await browser.newPage();
      for (const time of ['first', 'second']) {
        await spend('launch', 2);
        await page.goto(`${APP}/u/${maker.username}/${work.slug}/open`);
        // Until then its cover is in front of it.
        await expect.poll(() => page.frames().at(-1)!.url(), { timeout: 60_000 }).toContain('/' + contents.entry);
        await expect(page.getByTestId('work-starting')).toHaveCount(0, { timeout: 60_000 });
        await expectDrawn(page, blank);
        await info.attach(`${time} time`, { body: await page.screenshot(), contentType: 'image/png' });
      }
      await blank.close();
    });

    const preview = contents.previews?.[0];
    if (preview)
      await test.step('its preview in Explore', async () => {
        await spend('launch', 2);
        await page.goto(`${APP}/explore?work=${work.id}&preview=${preview.id}`);
        await expect(page.getByRole('heading', { name: preview.title }).first()).toBeVisible();
        await expect(page.locator('app-preview-frame iframe').first()).toBeVisible();
        await info.attach('explore', { body: await page.screenshot(), contentType: 'image/png' });
      });

    await test.step('download the same file', async () => {
      await page.goto(`${APP}/u/${maker.username}/${work.slug}`);
      const saved = page.waitForEvent('download');
      await page.getByRole('button', { name: /^Download/ }).click();
      const download = await saved;
      expect(download.suggestedFilename()).toMatch(new RegExp(`-${contents.version}\\.ayr$`));
      const digest = (bytes: Buffer) => createHash('sha256').update(bytes).digest('hex');
      expect(digest(readFileSync((await download.path())!))).toBe(digest(file));
    });

    await test.step('every file of it is served, and nothing else', async () => {
      const session = await openSession(new Api(), work.id);
      for (const { path: entry } of contents.files.filter(({ path: entry }) => !entry.startsWith('source/')).slice(0, 20)) {
        const path = '/' + entry.split('/').map(encodeURIComponent).join('/');
        expect((await workFile(session.host, path, { cookie: session.cookie, method: 'HEAD' })).status, entry).toBeLessThan(400);
      }
      for (const entry of ['/', '/ayr.json', '/not-in-the-file'])
        expect((await workFile(session.host, entry, { cookie: session.cookie })).status, entry).toBe(404);
    });

    expect(heard).toEqual([]);
    await context.close();
  });
}
