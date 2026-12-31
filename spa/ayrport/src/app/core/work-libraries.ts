import { DOCUMENT, Injectable, inject } from '@angular/core';
import { Instance } from './instance';
import { outOfSight } from './work/launch';

const KEY = 'ayrport.load-ahead';

/** A page is quiet when nothing has arrived for this long, in milliseconds. */
export const QUIET = 3000;

/** Below this speed, in Mbit/s, the engine keeps the line busy for longer than most people stay on a page. */
const LEAST_SPEED = 5;

/** So many bytes say how fast the line is. */
const SAMPLE = 200_000;

interface Connection {
  saveData?: boolean;
  effectiveType?: string;
  downlink?: number;
  type?: string;
}

/** What a work's file says that it can't do without. */
type Needs = { requires?: readonly string[] } | undefined;

/** Whether a work starts with an engine. Most stories, pictures and songs have none. */
export const needsEngine = (work: Needs): boolean => !!work?.requires?.includes('wasm');

/**
 * Loads what most games start with, their engine, before anybody opens one: the first game then finds it in the browser's
 * cache. A page at the address of works does it, because browsers keep apart what different sites load.
 *
 * It is larger than all else, so it waits until the page is done, and gives way to a title that opens without it. A browser
 * begins again from zero after an interruption, so there is one try a day.
 */
@Injectable({ providedIn: 'root' })
export class WorkLibraries {
  private readonly page = inject(Instance).loadAhead;
  private readonly document = inject(DOCUMENT);
  private readonly view = this.document.defaultView;
  private endWait?: () => void;
  private stop?: () => void;

  /** The page is there. `needed`: it is about a title that starts with the engine, which is worth another try. */
  soon(needed = false): void {
    this.wait();
    const { view, page } = this;
    if (!view || !page || this.stop || isScarce(view)) return;
    const last = this.recall(view);
    if (last === today('done', page) || (last === today('begun', page) && !needed)) return;
    this.whenQuiet(view, () => {
      if (speedOf(view) >= LEAST_SPEED) this.load(view, page);
    });
  }

  /** Something opens now: nothing begins until that is there. */
  wait(): void {
    this.endWait?.();
    this.endWait = undefined;
  }

  /**
   * A title opens. One that starts with the engine will ask for it in a moment, and shares what is on its way by then. Any other
   * has the line to itself. So has a game in Safari, which would load the engine twice at the same time.
   */
  opens(work: Needs): void {
    this.wait();
    const { view, page } = this;
    if (!needsEngine(work) || isSafari(view)) this.stop?.();
    else if (view && page && !this.stop && this.recall(view) !== today('done', page))
      this.load(view, page);
  }

  private whenQuiet(view: Window & typeof globalThis, then: () => void): void {
    let last = Date.now();
    const arrivals = new view.PerformanceObserver(() => (last = Date.now()));
    arrivals.observe({ type: 'resource' });
    const timer = view.setInterval(() => {
      if (this.document.readyState !== 'complete' || Date.now() - last < QUIET) return;
      if ([...this.document.images].some((image) => !image.complete && isSeen(image, view))) return;
      this.wait();
      then();
    }, 500);
    this.endWait = () => {
      arrivals.disconnect();
      view.clearInterval(timer);
    };
  }

  private load(view: Window, page: string): void {
    this.remember(view, today('begun', page));
    const frame = outOfSight(this.document, page);
    const heard = ({ source, data }: MessageEvent) => {
      if (source !== frame.contentWindow) return;
      this.stop?.();
      // A work loads for itself what is missing.
      if ((data as { ayrport?: unknown } | null)?.ayrport === 'ahead')
        this.remember(view, today('done', page));
    };
    view.addEventListener('message', heard);
    this.stop = () => {
      view.removeEventListener('message', heard);
      frame.remove();
      this.stop = undefined;
    };
  }

  private recall(view: Window): string | null {
    try {
      return view.localStorage.getItem(KEY);
    } catch {
      return null;
    }
  }

  private remember(view: Window, state: string): void {
    try {
      view.localStorage.setItem(KEY, state);
    } catch {
      // Without storage it asks the browser's cache once in each visit.
    }
  }
}

const today = (state: 'begun' | 'done', page: string) =>
  `${state} ${new Date().toDateString()} ${page}`;

/** Only some browsers know anything about the line. */
const connectionOf = (view: Window): Connection =>
  (view.navigator as Navigator & { connection?: Connection }).connection ?? {};

function isScarce(view: Window): boolean {
  const { saveData, effectiveType = '4g', type } = connectionOf(view);
  return !!saveData || effectiveType !== '4g' || type === 'cellular';
}

/**
 * How fast this visit's files came, in Mbit/s: their bytes over the time in which at least one of them was arriving. When nearly
 * all was in the browser's cache, what the browser says, which for a new visitor is a low guess. 0 when nobody knows.
 */
function speedOf(view: Window & typeof globalThis): number {
  const files = (view.performance.getEntriesByType('resource') as PerformanceResourceTiming[])
    .filter(({ transferSize }) => transferSize > 0)
    .sort((a, b) => a.responseStart - b.responseStart);
  let [bytes, time, end] = [0, 0, 0];
  for (const { transferSize, responseStart, responseEnd } of files) {
    bytes += transferSize;
    time += Math.max(0, responseEnd - Math.max(responseStart, end));
    end = Math.max(end, responseEnd);
  }
  return bytes < SAMPLE ? (connectionOf(view).downlink ?? 0) : (bytes * 8) / 1000 / time;
}

/** Safari, and every browser on an iPhone. */
function isSafari(view: Window | null): boolean {
  const agent = view?.navigator.userAgent ?? '';
  return agent.includes('AppleWebKit') && !agent.includes('Chrome/');
}

function isSeen(image: HTMLImageElement, view: Window): boolean {
  const { top, bottom, width } = image.getBoundingClientRect();
  return width > 0 && bottom > 0 && top < view.innerHeight;
}
