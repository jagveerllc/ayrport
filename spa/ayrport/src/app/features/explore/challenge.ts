import type { Params } from '@angular/router';
import type { ExploreCard } from './explore-card';
import { formatDuration } from '@/shared/utils/duration';

/** Longer than any round a work may declare, also with its own ending. */
const LONGEST = 600;

/** The time to beat in a link someone was sent, in seconds. It is only their word, so it is never more than a number. */
export function beatOf(value: string | null): number | undefined {
  const seconds = value && /^\d{1,3}(\.\d)?$/.test(value) ? Number(value) : 0;
  return seconds > 0 && seconds <= LONGEST ? seconds : undefined;
}

/** What opens Explore with this card. */
export function cardParams(card: ExploreCard): Params {
  if (card.daily) return { daily: 1 };
  return {
    work: card.workId,
    preview: card.previewId,
    ...(card.beat ? { beat: card.beat } : {}),
  };
}

export const cardLink = (card: ExploreCard): string =>
  '/explore?' + new URLSearchParams(cardParams(card) as Record<string, string>);

/**
 * What someone shares of a card: with a win of theirs, the time their friend has to beat. The day's challenge is shared
 * as the card it is, because the link may be opened on another day.
 */
export function challenge(card: ExploreCard): { title: string; text?: string; url: string } {
  return {
    title: `${card.title} · ${card.workTitle}`,
    text: card.best
      ? $localize`I won “${card.title}:title:” in ${formatDuration(card.best, 'second')}:time:. Can you beat that?`
      : undefined,
    url: cardLink({ ...card, daily: undefined, beat: card.best }),
  };
}
