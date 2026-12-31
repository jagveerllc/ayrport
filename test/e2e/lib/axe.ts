// WCAG 2.2 A and AA and axe's best practices. Serious and critical violations fail, and so do headings that skip a level.
// What a publisher's own document shows, in a frame from another origin, is left out.
import AxeBuilder from '@axe-core/playwright';
import { expect, type Page } from '@playwright/test';

const TAGS = ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa', 'best-practice'];

/** Waits for the page to settle (loaded, no running animations), then checks it in either theme. */
export async function expectAccessible(page: Page, state: string): Promise<void> {
  await expect(page.locator('main')).toBeVisible();
  await expect(page.getByText(/^Loading/)).toHaveCount(0);
  for (const theme of ['light', 'dark']) {
    await page.evaluate((name) => { document.documentElement.dataset['theme'] = name; }, theme);
    await page.waitForFunction(() =>
      document.getAnimations().every((animation) => animation.playState !== 'running'));
    const results = await new AxeBuilder({ page })
      // Off by default: people who speak to their browser say the words they see.
      .options({ rules: { 'label-content-name-mismatch': { enabled: true } } })
      .withTags(TAGS).exclude('iframe').analyze();
    const serious = results.violations
      .filter(({ id, impact }) => impact === 'serious' || impact === 'critical' || id === 'heading-order')
      .map((violation) => `${violation.id} (${violation.impact}): ${violation.help}\n` +
        violation.nodes.map((node) => `    ${node.target.join(' ')}`).join('\n'));
    expect(serious, `${state} in the ${theme} theme at ${page.url()}`).toEqual([]);
  }
}
