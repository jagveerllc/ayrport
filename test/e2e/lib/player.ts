// The player page (`/u/:maker/:title/open`, where `/artifacts/:id/open` leads) and the sample work inside its frame
// (examples/rocket-run: the rocket, and a panel of what the player offers, asked for through the format's SDK).
import { expect, type Frame, type FrameLocator, type Page } from '@playwright/test';
import { APP, WORK_ROOT } from './env.ts';
import { spend } from './pace.ts';

// The frame's title is the work's own, so the test id finds it.
export const WORK_FRAME = 'iframe[data-testid="work-frame"]';

/** The work's frame on the player page. */
export const workFrame = (page: Page): FrameLocator => page.frameLocator(WORK_FRAME);

/** The frame's live Frame object (for its URL and origin), once the work document is in it. */
export function workFrameOf(page: Page): Frame {
  const frame = page.frames().find((f) => new URL(f.url() || 'about:blank').hostname.endsWith(`.${WORK_ROOT}`));
  if (!frame) throw new Error('the game frame is not on a game origin');
  return frame;
}

/** Opens the player for the work, or its `link`, and waits until the sample has loaded what was saved. */
export async function play(page: Page, workId: string, options: { preview?: boolean; link?: string } = {}): Promise<FrameLocator> {
  // The launch and its session both count against the launch rate limit.
  await spend('launch', 2);
  await page.goto(options.link ?? `${APP}/artifacts/${workId}/open${options.preview ? '?preview=true' : ''}`);
  const frame = workFrame(page);
  await started(frame);
  return frame;
}

/** The sample is ready: its rocket can be caught. */
export const started = (frame: FrameLocator) => expect(frame.locator('#rocket')).toBeEnabled({ timeout: 30_000 });

/** Opens the player and expects the page to refuse the work. */
export async function expectUnplayable(page: Page, workId: string, options: { preview?: boolean } = {}): Promise<void> {
  await spend('launch', 1);
  await page.goto(`${APP}/artifacts/${workId}/open${options.preview ? '?preview=true' : ''}`);
  await expect(page.getByRole('heading', { name: 'This title is unavailable' })).toBeVisible({ timeout: 20_000 });
  await expect(page.locator(WORK_FRAME)).toBeHidden();
}

/** Catches the rocket `times` times, one after the other, and checks what the sample says then. */
export async function catchRocket(frame: FrameLocator, times: number, total = times): Promise<void> {
  for (let i = 0; i < times; i++) await frame.locator('#rocket').click();
  await expect(frame.locator('#score')).toHaveText(total === 10 ? 'Mission complete! Ten rockets caught.' : `Caught: ${total} / 10`);
}

/** What the panel says once the title isn't there for this person any more. */
export const GONE = /^unavailable: /;

/** The services panel's status line. */
export const serviceStatus = (frame: FrameLocator) => frame.locator('#service-status');

/** Clicks a services-panel button and waits until the panel reports it done (or failed). */
export async function serviceAction(frame: FrameLocator, button: string): Promise<string> {
  const status = serviceStatus(frame);
  await status.evaluate((el) => (el.textContent = ''));
  await frame.locator(button).click();
  await expect(frame.locator(button)).toBeEnabled();
  await expect(status).not.toHaveText('');
  return (await status.textContent()) ?? '';
}
