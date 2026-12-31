// Notifications (docs/contracts.md, "Notifications"): a player's comment reaches the publisher, whose bar counts it and
// whose list opens the title at its comments. The publisher's answer reaches the player.
import { expect, test } from '@playwright/test';
import { Api } from '../../lib/api.ts';
import { APP, RUN } from '../../lib/env.ts';
import { publishingWorkspace, publishPublic, readyWork } from '../../lib/works.ts';
import { signIn } from '../../lib/session.ts';

test('a comment reaches the publisher, and the answer its author', async ({ browser }) => {
  // Someone new each run, so that the numbers are this spec's.
  const publisher = new Api(`notified-maker-${RUN}`);
  const player = new Api(`notified-fan-${RUN}`);
  const work = await publishPublic(publisher, await readyWork(publisher, await publishingWorkspace(publisher), 'notified'));
  const comment = await player.post<{ id: string }>(`/works/${work.id}/comments`, {
    text: 'The last level is great', clientRequestId: crypto.randomUUID(),
  });

  const studio = await signIn(browser, publisher.username!, { path: '/artifacts' });
  const entry = studio.page.getByRole('banner').getByRole('link', { name: /^Notifications/ });
  // The upload that was checked, and the comment.
  await expect(entry).toContainText('2');
  await entry.click();
  await expect(studio.page.getByRole('heading', { name: 'Notifications', level: 1 })).toBeVisible();
  await expect(entry).not.toContainText('2');
  await expect(studio.page.getByText(`The new version of ${work.title} is ready`)).toBeVisible();
  await studio.page.getByRole('link', { name: `@${player.username} commented on ${work.title}` }).click();
  await expect(studio.page).toHaveURL(`${APP}/u/${publisher.username}/${work.slug}#comments`);
  await expect(studio.page.getByText('The last level is great')).toBeInViewport();
  await studio.context.close();

  await publisher.post(`/works/${work.id}/comments`, {
    text: 'Thank you!', replyToId: comment.id, clientRequestId: crypto.randomUUID(),
  });
  const fan = await signIn(browser, player.username!, { path: '/notifications?show=comments' });
  await expect(fan.page.getByText(`@${publisher.username} replied to your comment on ${work.title}`)).toBeVisible();
  await expect(fan.page.getByText('Thank you!')).toBeVisible();
  await fan.context.close();
});
