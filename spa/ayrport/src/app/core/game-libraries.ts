import { DOCUMENT, inject } from '@angular/core';
import { Instance } from './instance';

const KEY = 'ayrport.game-libraries';

/**
 * Fetches what most games start with, their engine, as soon as somebody is here: the first game then finds it in the
 * browser's cache. At most once a day, and not where data is scarce.
 */
export function fetchGameLibraries(): void {
  const urls = inject(Instance).gameLibraries;
  const view = inject(DOCUMENT).defaultView;
  if (!view || !urls.length) return;
  const { connection } = view.navigator as Navigator & {
    connection?: { saveData?: boolean; effectiveType?: string };
  };
  if (connection?.saveData || (connection?.effectiveType ?? '4g') !== '4g') return;
  const mark = [new Date().toDateString(), ...urls].join(' ');
  try {
    if (view.localStorage.getItem(KEY) === mark) return;
  } catch {
    // Without storage it asks the cache each time.
  }
  const fetched = urls.map(async (url) => {
    const response = await view.fetch(url, { priority: 'low' });
    if (!response.ok) throw new Error('Unavailable');
    // The browser keeps only what was read to the end. Nothing here needs the content.
    await response.body?.pipeTo(new WritableStream());
  });
  Promise.all(fetched)
    .then(() => view.localStorage.setItem(KEY, mark))
    // A game fetches for itself what is missing.
    .catch(() => undefined);
}
