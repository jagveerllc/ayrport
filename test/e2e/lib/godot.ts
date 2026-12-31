// Godot Web exports for the specs: the cloud save demo that godot-export.sh exports (examples/cloud-save-demo), other
// works' ZIPs named in E2E_WORK_ZIPS, and what a Godot work says in the browser console, where its print() lines go.
import { existsSync } from 'node:fs';
import { resolve } from 'node:path';
import { expect, type ConsoleMessage, type Frame, type Page } from '@playwright/test';
import { APP, WORK_ROOT, ROOT } from './env.ts';
import { spend } from './pace.ts';
import { WORK_FRAME, workFrameOf } from './player.ts';

/** test/e2e/.build/cloud-save-demo.zip (or E2E_GODOT_ZIP), when godot-export.sh has written it. */
export function godotDemoZip(): string | null {
  const path = process.env['E2E_GODOT_ZIP'] || `${ROOT}test/e2e/.build/cloud-save-demo.zip`;
  return existsSync(path) ? path : null;
}

/** Whether a missing export fails the run instead of skipping its scenarios (E2E_GODOT=require; run.sh sets it). */
export const godotRequired = () => process.env['E2E_GODOT'] === 'require';

/** The ZIPs of E2E_WORK_ZIPS, separated by ':' (or ';' on Windows), relative to the current directory. */
export function extraWorkZips(): string[] {
  return (process.env['E2E_WORK_ZIPS'] ?? '').split(/[:;]/).filter(Boolean).map((path) => resolve(path));
}

/**
 * Everything the page's frames log, kept from now on, so a scenario can wait for a line that was printed before it
 * started waiting. The work frame's own errors are kept apart: a work that throws fails its scenario.
 */
export class Console {
  readonly lines: string[] = [];
  readonly workErrors: string[] = [];

  constructor(page: Page) {
    page.on('console', (message: ConsoleMessage) => {
      this.lines.push(message.text());
      const source = message.location().url;
      if (message.type() === 'error' && source && new URL(source).hostname.endsWith(`.${WORK_ROOT}`))
        this.workErrors.push(message.text());
    });
    page.on('pageerror', (error) => this.lines.push(`pageerror: ${error.message}`));
  }

  /** Waits for a line matching `pattern` and returns its match. */
  async next(pattern: RegExp, timeout = 60_000): Promise<RegExpMatchArray> {
    let found: RegExpMatchArray | null = null;
    await expect
      .poll(() => (found = this.lines.map((line) => line.match(pattern)).find(Boolean) ?? null), {
        message: `a console line matching ${pattern}`,
        timeout,
      })
      .not.toBeNull();
    return found!;
  }

  /** Forgets the lines so far (before a second launch on the same page). */
  clear(): void {
    this.lines.length = 0;
  }
}

/**
 * Opens the player for a Godot work and waits until the engine has started in the work frame: its canvas is there
 * and Godot has printed its version line. Returns the frame, on its own launch origin.
 */
export async function playGodot(page: Page, workId: string, console: Console, options: { preview?: boolean } = {}): Promise<Frame> {
  await spend('launch', 2);
  await page.goto(`${APP}/artifacts/${workId}/open${options.preview ? '?preview=true' : ''}`);
  await expect(page.frameLocator(WORK_FRAME).locator('canvas')).toBeVisible({ timeout: 60_000 });
  await console.next(/^Godot Engine v4\./, 90_000);
  return workFrameOf(page);
}

/** Whether the browser offers WebGL 2, which Godot's Web exports need (headless Firefox without a GPU doesn't). */
export const hasWebGl2 = (page: Page) => page.evaluate(() => !!document.createElement('canvas').getContext('webgl2'));

/** Gives the work's canvas the keyboard focus, the way a player's first click does. */
export async function focusCanvas(page: Page): Promise<void> {
  const canvas = page.frameLocator(WORK_FRAME).locator('canvas');
  const box = await canvas.boundingBox();
  if (!box) throw new Error('the game canvas has no size');
  // Bottom right: away from the demo's buttons, so the click itself changes nothing.
  await canvas.click({ position: { x: box.width - 8, y: box.height - 8 } });
}
