import { DOCUMENT, inject } from '@angular/core';
import { Instance } from './instance';
import { outOfSight } from './work/launch';

const KEY = 'ayrport.load-ahead';

/**
 * Loads what most works start with, their engine, as soon as somebody is here: the first work then finds it in the
 * browser's cache. A page at the address of works does it, because browsers keep apart what different sites load. At most
 * once a day, and not where data is scarce.
 */
export function loadWorkLibraries(): void {
  const page = inject(Instance).loadAhead;
  const document = inject(DOCUMENT);
  const view = document.defaultView;
  if (!view || !page) return;
  const { connection } = view.navigator as Navigator & {
    connection?: { saveData?: boolean; effectiveType?: string };
  };
  if (connection?.saveData || (connection?.effectiveType ?? '4g') !== '4g') return;
  const mark = `${new Date().toDateString()} ${page}`;
  try {
    if (view.localStorage.getItem(KEY) === mark) return;
  } catch {
    // Without storage it asks the cache each time.
  }
  const frame = outOfSight(document, page);
  const done = ({ source, data }: MessageEvent) => {
    if (source !== frame.contentWindow) return;
    view.removeEventListener('message', done);
    frame.remove();
    // Otherwise the next visit tries again. A work loads for itself what is missing.
    if ((data as { ayrport?: unknown } | null)?.ayrport !== 'ahead') return;
    try {
      view.localStorage.setItem(KEY, mark);
    } catch {
      // As above.
    }
  };
  view.addEventListener('message', done);
}
