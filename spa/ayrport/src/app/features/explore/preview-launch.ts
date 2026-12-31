import { DOCUMENT } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import {
  Observable,
  Subscription,
  catchError,
  defer,
  filter,
  fromEvent,
  map,
  of,
  shareReplay,
  switchMap,
  timeout,
} from 'rxjs';
import { inlineErrors } from '@jagveerllc/platform/http';
import { reducedMotion } from '@jagveerllc/platform/ui';
import { type LaunchResponse, prepareEmbedUrl } from '@/core/player-bridge';
import { type PreviewCard, isChallenge, type PreviewMode } from './explore-card';

export const CHANNEL = 'ayrport.gamelet.v1';
const MAX_BYTES = 20 * 1024 * 1024;
export const MAX_AGE = 90000;
/** How long a work that was started ahead waits for its card. Its launch lasts 30 minutes, play included. */
const STARTED_AGE = 600000;
/** What a work may say before its card is here. A round that is over by then doesn't count. */
const WAITING = new Set(['loading', 'ready', 'started', 'audioState']);
// A normal appendChild would reload an iframe and invalidate its single-use ticket.
type Movable = HTMLElement & { moveBefore?: (frame: Node, reference: Node | null) => void };
export const canMoveFrame = (mount: Movable) => typeof mount.moveBefore === 'function';
type Destination = Pick<PreviewCard, 'workId' | 'previewId' | 'revisionId'>;
export interface PreviewLaunch extends LaunchResponse {
  launchId: string;
  packageBytes?: number | null;
  mode: PreviewMode;
}

export function previewPath(card: Destination): string {
  return (
    '/api/works/' +
    encodeURIComponent(card.workId) +
    '/previews/' +
    encodeURIComponent(card.previewId)
  );
}

type Connection = EventTarget & {
  saveData?: boolean;
  metered?: boolean;
  type?: string;
  effectiveType?: string;
  downlink?: number;
  rtt?: number;
};
export type Device = {
  connection?: Connection;
  deviceMemory?: number;
  onLine?: boolean;
  hardwareConcurrency?: number;
};

export function warmCount(device: Device): number {
  const net = device.connection;
  if (
    device.onLine === false ||
    net?.saveData ||
    net?.effectiveType?.includes('2g') ||
    (net?.downlink ?? 10) < 1.5 ||
    (device.deviceMemory ?? 4) <= 1
  )
    return 0;
  if (net?.effectiveType === '3g' || (net?.downlink ?? 10) < 4 || (device.deviceMemory ?? 4) < 4)
    return 1;
  if (
    (net?.downlink ?? 0) >= 10 &&
    (net?.rtt ?? Infinity) <= 100 &&
    (device.deviceMemory ?? 0) >= 8 &&
    (device.hardwareConcurrency ?? 0) >= 8
  )
    return 3;
  return 2;
}

export interface PreviewMessage {
  event: string;
  payload?: {
    fraction?: unknown;
    audio?: unknown;
    state?: unknown;
    outcome?: unknown;
    bytes?: unknown;
  };
}

export interface PreviewSession {
  frame: HTMLIFrameElement;
  launch: PreviewLaunch;
  url: URL;
  promoted: boolean;
  bytes: ArrayBuffer | null;
  /** What the work has said since it was started ahead. Null while only its package is here. */
  received: PreviewMessage[] | null;
}

/** Whether the device can hold a started work beside the card on screen. Only Chromium says how much memory it has. */
export function canStartAhead(device: Device, playing: boolean): boolean {
  const least = playing ? 8 : 4;
  return (device.deviceMemory ?? 0) >= least && (device.hardwareConcurrency ?? 0) >= least;
}

interface Prepared {
  key: string;
  owner: string | null;
  request: Observable<PreviewSession>;
  subscription: Subscription;
  frame: HTMLIFrameElement;
  session?: PreviewSession;
  /** Nothing is being fetched or started for it now. */
  settled: boolean;
  taken: boolean;
  until: number;
  expiry?: ReturnType<typeof setTimeout>;
}

/**
 * The works of the coming cards, prepared out of sight: their packages, and on a device with room for it the next work
 * itself, started and paused. The trusted ticket page only fetches data and waits for `activate` before it opens any
 * publisher code. A prepared frame moves to its card as it is, so its window is the same from preparation through play.
 */
@Injectable({ providedIn: 'root' })
export class PreviewLaunchService {
  private readonly http = inject(HttpClient);
  private readonly document = inject(DOCUMENT);
  private readonly reducedMotion = reducedMotion();
  private readonly prepared = new Map<string, Prepared>();
  private queue: PreviewCard[] = [];
  private owner: string | null = null;
  private startNext = false;
  private backstage?: HTMLElement;

  private request(card: Destination, preview: boolean, background = false) {
    return this.http
      .post<PreviewLaunch>(
        previewPath(card) + '/launch',
        {
          revisionId: card.revisionId,
          preview,
        },
        {
          ...inlineErrors(),
          priority: background ? 'low' : 'auto',
          ...(background && { headers: { 'X-Ayrport-Prefetch': '1' } }),
        }
      )
      .pipe(timeout(15000));
  }

  private key(card: Destination): string {
    return previewPath(card) + '/' + card.revisionId;
  }

  /**
   * Transparent until its work is ready, but always rendered: a frame of another origin that is hidden belongs to a
   * process in the background, which phones give next to no time.
   */
  private createFrame(mount: HTMLElement, testid: string): HTMLIFrameElement {
    const frame = this.document.createElement('iframe');
    frame.className = 'absolute inset-0 block h-full w-full border-0 scheme-dark opacity-0';
    frame.setAttribute('sandbox', 'allow-scripts allow-same-origin');
    frame.referrerPolicy = 'no-referrer';
    frame.tabIndex = -1;
    frame.dataset['testid'] = testid;
    mount.append(frame);
    return frame;
  }

  private session(launch: PreviewLaunch, frame: HTMLIFrameElement): PreviewSession {
    const url = prepareEmbedUrl(launch, this.document.location.origin);
    if (!launch.launchId || !frame.contentWindow) throw new Error('Invalid launch');
    frame.allow = isChallenge(launch) ? 'autoplay ' + launch.contentOrigin : "autoplay 'none'";
    return { launch, frame, url, promoted: false, bytes: null, received: null };
  }

  /**
   * Keeps only what the coming cards need, and prepares them one after another. Call it once the card on screen has
   * loaded. `start` also runs the first of them, in the place of `stage`, so that it has the size it will be shown in.
   */
  prepare(cards: PreviewCard[], owner: string | null, stage?: HTMLElement, start = false): void {
    this.owner = owner;
    this.startNext = start;
    this.queue = cards
      .slice(0, 3)
      .filter((card) => isChallenge(card) && card.warmupAllowed !== false);
    for (const entry of this.prepared.values()) {
      if (entry.owner !== owner || !this.queue.some((card) => this.key(card) === entry.key))
        this.drop(entry);
    }
    if (!this.queue.length || !canMoveFrame(this.document.body)) return;
    if (!this.backstage) {
      this.backstage = this.document.createElement('div');
      this.backstage.className = 'pointer-events-none fixed inset-0 -z-1';
      this.backstage.inert = true;
      this.document.body.append(this.backstage);
    }
    if (stage) {
      const { left, top, width, height } = stage.getBoundingClientRect();
      this.backstage.style.inset = `${top}px auto auto ${left}px`;
      this.backstage.style.width = width + 'px';
      this.backstage.style.height = height + 'px';
    }
    this.pump();
  }

  private pump(): void {
    if (
      !this.backstage ||
      this.document.hidden ||
      [...this.prepared.values()].some((entry) => !entry.settled)
    )
      return;
    const next = this.queue.length ? this.prepared.get(this.key(this.queue[0])) : undefined;
    if (this.startNext && next?.session && !next.session.received) {
      this.start(next, next.session);
      return;
    }
    const card = this.queue.find((card) => !this.prepared.has(this.key(card)));
    if (!card) return;
    const frame = this.createFrame(this.backstage, 'preview-preload');
    const slot: Prepared = {
      key: this.key(card),
      owner: this.owner,
      frame,
      until: 0,
      settled: false,
      taken: false,
      subscription: new Subscription(),
      request: this.request(card, false, true).pipe(
        map((launch) => this.session(launch, frame)),
        switchMap((session) =>
          !slot.taken &&
          Number.isSafeInteger(session.launch.packageBytes) &&
          (session.launch.packageBytes ?? 0) > 0 &&
          (session.launch.packageBytes ?? 0) <= MAX_BYTES
            ? this.warm(session)
            : of(session)
        ),
        shareReplay({ bufferSize: 1, refCount: true })
      ),
    };
    this.prepared.set(slot.key, slot);
    this.keep(slot, MAX_AGE);
    slot.subscription.add(
      slot.request.subscribe({
        next: (session) => {
          slot.session = session;
          slot.settled = true;
          if (!slot.taken) this.pump();
        },
        error: () => {
          if (!slot.taken) this.giveUp(slot);
        },
      })
    );
  }

  private keep(slot: Prepared, time: number): void {
    clearTimeout(slot.expiry);
    slot.until = Date.now() + time;
    slot.expiry = setTimeout(() => this.drop(slot), time);
  }

  private giveUp(slot: Prepared): void {
    this.queue = this.queue.filter((candidate) => this.key(candidate) !== slot.key);
    this.drop(slot);
    this.pump();
  }

  /** Runs a prepared work up to its first picture, paused and silent. Whoever takes it reads what it said meanwhile. */
  private start(slot: Prepared, session: PreviewSession): void {
    const { frame, launch } = session;
    const received: PreviewMessage[] = (session.received = []);
    const initialize = () =>
      this.send(session, 'initialize', {
        muted: true,
        paused: true,
        autoplay: true,
        reducedMotion: this.reducedMotion(),
      });
    slot.settled = false;
    this.keep(slot, STARTED_AGE);
    slot.subscription.add(
      this.messages(session).subscribe((message) => {
        if (message.event === 'error') this.giveUp(slot);
        else if (message.event === 'package') this.sendPackage(session);
        else if (WAITING.has(message.event) && received.length < 200) received.push(message);
        if (message.event !== 'audioState' || slot.settled) return;
        // It is ready and answers. Hidden, it stops drawing until its card is here.
        clearInterval(handshake);
        frame.classList.add('invisible');
        slot.settled = true;
        this.pump();
      })
    );
    const handshake = setInterval(initialize, 1000);
    slot.subscription.add(() => clearInterval(handshake));
    frame.onload = initialize;
    this.enter(session);
  }

  /** From the ticket page to the work, which asks for the package if the page has it. */
  enter(session: PreviewSession): void {
    if (session.promoted) this.send(session, 'activate');
    else session.frame.contentWindow!.location.replace(session.url.href);
  }

  sendPackage(session: PreviewSession): void {
    const bytes = session.bytes;
    session.bytes = null;
    this.send(session, 'package', { bytes }, bytes ? [bytes] : []);
  }

  private send(
    { frame, launch }: PreviewSession,
    event: string,
    payload: object = {},
    transfer: Transferable[] = []
  ): void {
    frame.contentWindow?.postMessage(
      { type: CHANNEL, event, nonce: launch.bridgeNonce, payload },
      launch.contentOrigin,
      transfer
    );
  }

  private messages({ frame, launch }: PreviewSession): Observable<PreviewMessage> {
    const child = frame.contentWindow;
    return fromEvent<MessageEvent>(this.document.defaultView!, 'message').pipe(
      filter(
        ({ source, origin, data }) =>
          source === child &&
          origin === launch.contentOrigin &&
          data?.type === CHANNEL &&
          data.nonce === launch.bridgeNonce
      ),
      map((event) => event.data)
    );
  }

  private warm(session: PreviewSession): Observable<PreviewSession> {
    const { frame, launch, url } = session;
    return new Observable<PreviewSession>((observer) => {
      const messages = this.messages(session).subscribe((message) => {
        if (message.event === 'error') observer.error(new Error('Bootstrap failed'));
        if (message.event !== 'warmed') return;
        const bytes = message.payload?.bytes;
        if (
          bytes !== null &&
          (!(bytes instanceof ArrayBuffer) || bytes.byteLength !== launch.packageBytes)
        ) {
          observer.error(new Error('Invalid package'));
          return;
        }
        observer.next({ ...session, promoted: true, bytes });
        observer.complete();
      });
      const fragment = new URLSearchParams(url.hash.slice(1));
      fragment.set('ayrport_prefetch', '1');
      url.hash = fragment.toString();
      frame.contentWindow!.location.replace(url.href);
      return messages;
    }).pipe(timeout(16000));
  }

  private handoff(key: string, owner: string | null, mount: Movable): Prepared | undefined {
    const slot = this.prepared.get(key);
    if (!slot || slot.owner !== owner) return;
    const child = slot.frame.contentWindow;
    try {
      if (child && mount.moveBefore && Date.now() < slot.until) {
        mount.moveBefore(slot.frame, null);
        if (child === slot.frame.contentWindow) {
          slot.frame.classList.remove('invisible');
          return slot;
        }
      }
    } catch {
      // A disconnected target or unsupported browsing context must cold-start.
    }
    this.drop(slot);
    return;
  }

  launch(
    card: Destination,
    owner: string | null,
    preview: boolean,
    mount: HTMLElement
  ): Observable<PreviewSession> {
    // Nothing new is prepared while this one loads.
    this.queue = [];
    const cold = () =>
      defer(() => {
        const frame = this.createFrame(mount, 'preview-frame');
        return this.request(card, preview).pipe(map((launch) => this.session(launch, frame)));
      });
    if (preview) return cold();
    const key = this.key(card);
    const slot = this.handoff(key, owner, mount);
    if (!slot) return cold();
    slot.taken = true;
    slot.frame.dataset['testid'] = 'preview-frame';
    clearTimeout(slot.expiry);
    this.prepared.delete(slot.key);
    // Transfer an in-flight ticket or package too, without issuing a second ticket.
    return new Observable<PreviewSession>((observer) => {
      const subscription = slot.request
        .pipe(
          catchError(() => of(null)),
          switchMap((session) => {
            if (
              session &&
              Date.now() < slot.until &&
              (session.received ||
                session.promoted ||
                Date.parse(session.launch.expiresAt) > Date.now() + 5000)
            )
              return of(session);
            slot.frame.remove();
            return cold();
          })
        )
        .subscribe(observer);
      slot.subscription.unsubscribe();
      return () => subscription.unsubscribe();
    });
  }

  private drop(entry: Prepared): void {
    this.prepared.delete(entry.key);
    clearTimeout(entry.expiry);
    entry.subscription.unsubscribe();
    entry.frame.remove();
  }
}
