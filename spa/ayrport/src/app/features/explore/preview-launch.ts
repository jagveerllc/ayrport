import { DOCUMENT } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { reducedMotion } from '@jagveerllc/platform/ui';
import { APP_CONFIG } from '@/core/instance';
import type { LaunchRequest } from '@/core/work/launch';
import type { ExploreCard } from './explore-card';
import { type PreviewPage, PreviewRun } from './preview-run';

/** How long a preview that was loaded ahead waits for its card. */
export const MAX_AGE = 10 * 60_000;

// A normal appendChild would load a frame anew, and the address that lets it in works once.
type Movable = Element & { moveBefore?: (frame: Node, reference: Node | null) => void };
export const canMoveFrame = (mount: Movable) => typeof mount.moveBefore === 'function';

type Connection = EventTarget & {
  saveData?: boolean;
  metered?: boolean;
  type?: string;
  effectiveType?: string;
  downlink?: number;
};
export type Device = {
  connection?: Connection;
  deviceMemory?: number;
  onLine?: boolean;
  hardwareConcurrency?: number;
};

/** Whether something may load before anybody asks for it: not where data is scarce or costs money. */
export function mayLoadAhead({ connection: net, deviceMemory, onLine }: Device): boolean {
  return (
    onLine !== false &&
    !net?.saveData &&
    !net?.metered &&
    !net?.effectiveType?.includes('2g') &&
    (net?.downlink ?? 10) >= 1.5 &&
    (deviceMemory ?? 4) > 1
  );
}

/** Whether the device can hold a started work beside the card on screen. Only Chromium says how much memory it has. */
export const canStartAhead = ({ deviceMemory, hardwareConcurrency }: Device): boolean =>
  (deviceMemory ?? 0) >= 8 && (hardwareConcurrency ?? 0) >= 8;

type Card = Pick<ExploreCard, 'workId' | 'preview'>;
const keyOf = ({ workId, preview }: Card) => `${workId}/${preview}`;

interface Prepared {
  key: string;
  owner: string | null;
  run: PreviewRun;
  until: number;
  expiry: ReturnType<typeof setTimeout>;
}

/**
 * Opens previews, and makes the next card's ready out of sight: its frame is let in to its address, and on a device with room
 * for it the work itself starts, paused and silent. The frame moves to its card as it is.
 */
@Injectable({ providedIn: 'root' })
export class PreviewLaunchService {
  private readonly document = inject(DOCUMENT);
  private readonly page: PreviewPage = {
    http: inject(HttpClient),
    document: this.document,
    player: inject(APP_CONFIG).app,
    reducedMotion: reducedMotion(),
  };
  private prepared?: Prepared;
  private backstage?: HTMLElement;

  /**
   * Keeps only what this card needs. Call it once the card on screen has loaded. `start` runs the work too, in the place
   * of `stage`, so that it has the size it will be shown in.
   */
  prepare(card: Card | null, owner: string | null, stage?: Element, start = false): void {
    if (!card || this.prepared?.key !== keyOf(card) || this.prepared.owner !== owner) this.drop();
    if (!card || this.document.hidden || !canMoveFrame(this.document.body)) return;
    const backstage = this.backstageFor(stage);
    if (!this.prepared) {
      const { workId, preview } = card;
      const run = new PreviewRun(this.page, backstage, workId, { preview, ahead: true });
      run.frame.dataset['testid'] = 'preview-ahead';
      this.prepared = {
        key: keyOf(card),
        owner,
        run,
        until: Date.now() + MAX_AGE,
        expiry: setTimeout(() => this.drop(), MAX_AGE),
      };
    }
    if (start) this.prepared.run.begin();
  }

  /** The card is here: its preview moves into it, or starts anew. */
  open(
    { workId, ...request }: { workId: string; preview: string } & LaunchRequest,
    owner: string | null,
    mount: Element
  ): PreviewRun {
    const run =
      (!request.test && this.handOver(keyOf({ workId, preview: request.preview }), owner, mount)) ||
      new PreviewRun(this.page, mount, workId, request);
    run.frame.dataset['testid'] = 'preview-frame';
    run.begin();
    return run;
  }

  private handOver(key: string, owner: string | null, mount: Movable): PreviewRun | undefined {
    const { prepared } = this;
    if (!prepared) return;
    const { run } = prepared;
    const child = run.frame.contentWindow;
    const fits =
      prepared.key === key &&
      prepared.owner === owner &&
      run.phase() !== 'failed' &&
      // Timers of a page in the background are late.
      Date.now() < prepared.until;
    try {
      if (fits && child) {
        mount.moveBefore?.(run.frame, null);
        if (run.frame.parentElement === mount && child === run.frame.contentWindow) {
          clearTimeout(prepared.expiry);
          this.prepared = undefined;
          run.shown();
          return run;
        }
      }
    } catch {
      // A page that is gone, or a frame that can't move, starts anew.
    }
    this.drop();
    return;
  }

  private backstageFor(stage?: Element): HTMLElement {
    if (!this.backstage) {
      this.backstage = this.document.createElement('div');
      this.backstage.className = 'pointer-events-none fixed inset-0 -z-1';
      this.backstage.inert = true;
      this.document.body.append(this.backstage);
    }
    if (stage) {
      const { left, top, width, height } = stage.getBoundingClientRect();
      Object.assign(this.backstage.style, {
        inset: `${top}px auto auto ${left}px`,
        width: `${width}px`,
        height: `${height}px`,
      });
    }
    return this.backstage;
  }

  private drop(): void {
    if (!this.prepared) return;
    clearTimeout(this.prepared.expiry);
    this.prepared.run.close();
    this.prepared = undefined;
  }
}
