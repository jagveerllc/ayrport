// Publish to play with a real Godot Web export. The cloud save demo (examples/cloud-save-demo, exported by
// godot-export.sh, which run.sh calls when Godot is installed) goes through the whole path: upload, the processor's
// checks, a private preview on a launch origin of its own, and a cloud save that the next launch, on another origin,
// loads again. Then each ZIP in E2E_GAME_ZIPS (other Godot games) the same way, as far as any game allows: it is
// accepted, starts on its own origin and talks to the app through the bridge.
//
// Without an export the scenarios skip, unless E2E_GODOT=require (run.sh sets it when Godot is installed).
import { readFileSync } from 'node:fs';
import { basename } from 'node:path';
import { expect, test } from '@playwright/test';
import { Api } from '../../lib/api.ts';
import { APP, GAME_ROOT, HTTP_PORT } from '../../lib/env.ts';
import { publishingWorkspace, readyGame } from '../../lib/games.ts';
import { Console, extraGameZips, focusCanvas, godotDemoZip, godotRequired, hasWebGl2, playGodot } from '../../lib/godot.ts';
import { signIn } from '../../lib/session.ts';

const publisher = new Api('publisher');
const launchOrigin = new RegExp(`^http://g-l[0-9a-f]{32}\\.${GAME_ROOT.replace(/\./g, '\\.')}:${HTTP_PORT}$`);

test('a Godot export is uploaded, previewed on its own origin, and its cloud save loads in the next launch', async ({ browser }) => {
  test.setTimeout(300_000);
  const zip = godotDemoZip();
  if (!zip && godotRequired()) throw new Error('E2E_GODOT=require, but test/e2e/godot-export.sh wrote no export');
  test.skip(!zip, 'no Godot export: install Godot 4 with its Web templates (or set GODOT_BIN) and run test/e2e/godot-export.sh');

  const { context, page } = await signIn(browser, 'publisher');
  test.skip(!(await hasWebGl2(page)), 'this browser has no WebGL 2 here, which Godot Web exports need');
  const workspaceId = await publishingWorkspace(publisher);
  const game = await readyGame(publisher, workspaceId, 'godot-demo', readFileSync(zip!));
  const console = new Console(page);
  // The lifecycle messages the game frame posts to the app's page: the add-on reports the engine's loading progress
  // and then ready, by itself.
  await page.addInitScript(() => {
    if (window !== window.top) return;
    const lifecycle: string[] = [];
    (window as unknown as { ayrportLifecycle: string[] }).ayrportLifecycle = lifecycle;
    window.addEventListener('message', (event) => {
      const data = event.data as { protocol?: unknown; type?: unknown; event?: unknown } | null;
      if (data?.protocol === 'ayrport.bridge' && data.type === 'lifecycle') lifecycle.push(String(data.event));
    });
  });
  const lifecycle = () => page.evaluate(() => (window as unknown as { ayrportLifecycle: string[] }).ayrportLifecycle);
  // How the engine's WebAssembly arrived, as the browser saw each response for it.
  const engine: string[] = [];
  page.on('response', (response) => {
    if (launchOrigin.test(new URL(response.url()).origin) && new URL(response.url()).pathname.endsWith('.wasm'))
      engine.push(`${response.status()} ${response.headers()['content-encoding'] ?? 'identity'}`);
  });

  // First launch: nothing saved yet. Two stars, autosaved as one save.
  const first = await playGodot(page, game.id, console, { preview: true });
  const firstOrigin = new URL(first.url()).origin;
  expect(firstOrigin).toMatch(launchOrigin);
  // The engine (tens of megabytes) came as the release's Brotli copy, and the game still started on it.
  expect(engine).toEqual(['200 br']);
  await console.next(/\[cloud-save-demo\] 0 stars \| No cloud save in slot 'main' yet\./);
  // It said it was loading, then ready, and the player's loading bar is gone.
  await expect.poll(lifecycle, { message: 'the game reported ready' }).toContain('ready');
  expect((await lifecycle())[0]).toBe('loading');
  await expect(page.getByTestId('game-progress')).toBeHidden();
  await focusCanvas(page);
  await page.keyboard.press('a');
  await page.keyboard.press('a');
  const [, revision] = await console.next(/\[cloud-save-demo\] 2 stars \| Saved 'main' to cloud at revision (\S+)\./);

  // The app stored it for the player, with the revision the game was given.
  const slots = await publisher.get<{ slot: string; revision: string }[]>(`/games/${game.id}/saves?preview=true`);
  expect(slots).toEqual([expect.objectContaining({ slot: 'main', revision })]);
  const saved = await publisher.call<{ data: unknown }>('GET', `/games/${game.id}/saves/main?preview=true`);
  expect(saved.json.data).toEqual({ schemaVersion: 1, counter: 2 });

  // Second launch: a new launch origin, and the game loads the save it made in the first.
  console.clear();
  const second = await playGodot(page, game.id, console, { preview: true });
  const secondOrigin = new URL(second.url()).origin;
  expect(secondOrigin).toMatch(launchOrigin);
  expect(secondOrigin).not.toBe(firstOrigin);
  await console.next(new RegExp(`\\[cloud-save-demo\\] 2 stars \\| Loaded slot 'main' at revision ${revision}\\.`));
  expect(console.gameErrors).toEqual([]);
  await context.close();
});

// Each game is a scenario of its own (not serial): one that fails doesn't stop the others.
test.describe('other Godot games', () => {
  for (const zip of extraGameZips()) {
    test(`${basename(zip)} is accepted, starts on its own origin and talks to the bridge`, async ({ browser }) => {
      test.setTimeout(300_000);
      const { context, page } = await signIn(browser, 'publisher');
      test.skip(!(await hasWebGl2(page)), 'this browser has no WebGL 2 here, which Godot Web exports need');
      const workspaceId = await publishingWorkspace(publisher);
      const slug = basename(zip, '.zip').toLowerCase().replace(/[^a-z0-9]+/g, '-');
      const game = await readyGame(publisher, workspaceId, slug, readFileSync(zip));
      const console = new Console(page);
      // The app's page counts the bridge requests the game frame posts to it (any version of the bridge), and every
      // API call it makes for the game's saves or services must succeed.
      await page.addInitScript(() => {
        if (window !== window.top) return;
        const counter = window as unknown as { ayrportBridgeRequests: number };
        counter.ayrportBridgeRequests = 0;
        window.addEventListener('message', (event) => {
          const data = event.data as { protocol?: unknown; type?: unknown } | null;
          if (data?.protocol === 'ayrport.bridge' && data.type === 'request') counter.ayrportBridgeRequests++;
        });
      });
      const failed: string[] = [];
      const services = new RegExp(`^${APP}/api/games/${game.id}/(saves|services)`);
      page.on('response', (response) => {
        if (services.test(response.url()) && response.status() >= 400) failed.push(`${response.status()} ${response.url()}`);
      });

      const frame = await playGodot(page, game.id, console, { preview: true });
      expect(new URL(frame.url()).origin).toMatch(launchOrigin);
      await expect
        .poll(() => page.evaluate(() => (window as unknown as { ayrportBridgeRequests: number }).ayrportBridgeRequests), {
          message: 'the game sent the app a bridge request',
          timeout: 60_000,
        })
        .toBeGreaterThan(0);
      // A few seconds of play time: the game must not throw, and nothing it asked the app for may fail.
      await page.waitForTimeout(3_000);
      expect(failed).toEqual([]);
      expect(console.gameErrors).toEqual([]);
      await context.close();
    });
  }
});
