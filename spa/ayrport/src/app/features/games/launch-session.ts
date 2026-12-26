import { HttpClient } from '@angular/common/http';
import { DOCUMENT, ElementRef, Injectable, OnDestroy, inject, signal } from '@angular/core';
import { Observable, firstValueFrom } from 'rxjs';
import { inlineErrors } from '@jagveerllc/platform/http';
import { formatDate } from '@jagveerllc/platform/i18n';
import { ConfirmService, ToastService } from '@jagveerllc/platform/ui';
import { AuthService } from '@jagveerllc/platform/auth';
import { Arrival } from '@/core/arrival';
import { AUTOSAVE, AutosaveStore } from '@/core/autosave-store';
import { LastSaves } from '@/core/last-saves';
import {
  type GameLifecycle,
  type LaunchResponse,
  PlayerBridge,
  launchIdOf,
  prepareEmbedUrl,
} from '@/core/player-bridge';
import { PlayerDataApi } from '../saves/player-data-api';
import { PlayReport } from './play-report';
import { PlayerSaves } from './player-saves';

export interface LaunchTarget {
  frame: HTMLIFrameElement;
  gameId: string;
  /** What the title is called, for a message after its page is gone. */
  name: string;
  /** Who was signed in when the page asked for the launch. */
  owner: string | null;
  preview: boolean;
  story?: boolean;
  /** Whether the page still shows this launch. */
  current: () => boolean;
  /** Whether leaving now must not save: the person's own bookmark stays as it is. */
  keep?: () => boolean;
  events: Omit<GameLifecycle, 'saveStarted'>;
}

/** How long a title gets to send its last checkpoint, and how long that may take to be confirmed. */
const FLUSH = 350;
const LAST_SAVE = 3500;

/**
 * One play of a game or a story in its isolated frame, for the page that provides it: the checks before the frame
 * opens, the save store and bridge that belong to the launch's owner, the report for the studio, and leaving without
 * losing progress. Leaving takes no time: the page goes at once, and its frame stays in the document, out of sight,
 * until the last save is confirmed. The page keeps it there with `(animate.leave)` and `finished`.
 */
@Injectable()
export class LaunchSession implements OnDestroy {
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef, { optional: true });
  private readonly document = inject(DOCUMENT);
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);
  private readonly confirm = inject(ConfirmService);
  private readonly data = inject(PlayerDataApi);
  private readonly arrival = inject(Arrival);
  private readonly toast = inject(ToastService);
  private readonly lastSaves = inject(LastSaves);
  private report?: PlayReport;
  private target?: LaunchTarget;
  private leaving = false;
  /** Settles when a page that was left may go from the document. */
  finished: Promise<void> = Promise.resolve();
  readonly saves = new PlayerSaves();
  /** Set while the person decides whether to leave unsaved progress behind. */
  readonly leaveDecision = signal<((leave: boolean) => void) | null>(null);
  bridge?: PlayerBridge;

  owner(): string | null {
    return this.auth.isAuthenticated() ? this.auth.userId() : null;
  }

  /**
   * Before a signed-in launch: offers to move the progress this browser kept from before the person signed in. The
   * account's own progress is replaced only when they choose that. Without an answer from either store the launch goes
   * on, and the question comes back next time.
   */
  async offerDeviceSave(title: { id: string; title: string }, current: () => boolean) {
    const subject = this.owner();
    if (!subject) return;
    try {
      const store = AutosaveStore.forGuest(title.id);
      const device = await store?.offerTo(subject);
      if (!store || !device || !current()) return;
      const account = await this.data.autosave(title.id);
      if (!current()) return;
      const here = $localize`This browser has progress in ${title.title}:title: from before you signed in, last saved ${formatDate(device.updatedAt, 'dateTime')}:updatedAt:.`;
      const move = await this.confirm.ask({
        title: $localize`Use the progress from this device?`,
        message: account
          ? $localize`${here}:here: Your account has progress from ${formatDate(account.updatedAt, 'dateTime')}:updatedAt:. Using this device's progress replaces it.`
          : $localize`${here}:here: Move it to your account to continue from it on any device.`,
        confirmLabel: account ? $localize`Use this device's` : $localize`Move to my account`,
        cancelLabel: account ? $localize`Keep my account's` : $localize`Leave it here`,
        destructive: false,
      });
      if (!current() || this.owner() !== subject) return;
      if (!move) return await store.leave(subject, device.revision);
      await firstValueFrom(this.data.replaceAutosave(title.id, device.data, account));
      await store.guestRequest('deleteSave', {
        slot: AUTOSAVE,
        expectedRevision: device.revision,
      });
    } catch (error) {
      console.warn('[Player] Could not move the progress on this device', error);
    }
  }

  /** Settles when a play of this title that was just left has saved: a new one starts from there. */
  settled(titleId: string): Promise<void> {
    return this.lastSaves.settled(titleId);
  }

  /** Throws when the launch doesn't fit the frame or the person signed in. */
  open(launch: LaunchResponse, target: LaunchTarget): void {
    const { frame, gameId, owner, preview } = target;
    const url = prepareEmbedUrl(launch, this.document.location.origin);
    const child = frame.contentWindow;
    const view = this.document.defaultView;
    if (!child || !view) throw new Error('The player frame is unavailable.');
    if (owner !== this.owner() || (launch.canSave && !owner))
      throw new Error('Session changed during launch.');

    const store = this.store(view, launch, target);
    if (!launch.canSave) {
      if (store)
        void store.available().then((ok) => {
          if (!ok && target.current()) this.saves.unavailable();
        });
      else this.saves.unavailable();
    }
    this.target = target;
    this.bridge = new PlayerBridge(
      frame,
      view,
      this.http,
      gameId,
      launch,
      () => (this.leaving || target.current()) && this.owner() === owner,
      preview,
      {
        ...target.events,
        saveStarted: (slot, method, local) => this.saves.begin(slot, method, local),
        ready: () => {
          if (!target.current()) return;
          target.events.ready?.();
          this.report?.ready();
        },
        failed: (error) => this.report?.failed(error),
      },
      store,
      target.story
    );
    // Replace the blank frame instead of adding a joint session-history entry. Otherwise browser Back can show an
    // empty player before returning to the previous app page. prepareEmbedUrl checked the isolated content origin.
    if (!preview) this.report = this.startReport(view, gameId, launch);
    child.location.replace(url.href);
  }

  /** Ends the play and blanks its frame. */
  close(frame?: HTMLIFrameElement): void {
    this.report?.close();
    this.report = undefined;
    this.bridge?.dispose();
    this.bridge = undefined;
    this.target = undefined;
    this.saves.reset();
    frame?.contentWindow?.location.replace('about:blank');
  }

  /** The page is left: it is out of sight now, and its frame sends the last save. */
  ngOnDestroy(): void {
    const { target, bridge } = this;
    if (!target || !bridge || target.preview || target.keep?.() || !this.saves.shouldFlush())
      return this.close(target?.frame);
    this.leaving = true;
    this.report?.close();
    this.report = undefined;
    if (this.host) putAway(this.host.nativeElement);
    if (target.story) bridge.storyControl('pause');
    else target.frame.blur();
    this.finished = new Promise((finish) => {
      const deadline = Date.now() + LAST_SAVE;
      const check = () => {
        if (this.saves.needsWait() && Date.now() < deadline) return setTimeout(check, 75);
        const lost = this.saves.unconfirmed() && this.owner() === target.owner;
        this.close(target.frame);
        finish();
        if (lost)
          this.toast.error(
            $localize`Your latest progress in ${target.name}:title: may not be saved.`
          );
        return undefined;
      };
      setTimeout(check, FLUSH);
    });
    this.lastSaves.add(target.gameId, this.finished);
  }

  /**
   * People leave at once while their progress is safe. When a save already failed, or can't get through without a
   * connection, the frame gets a moment to send it again, and then the page asks before it is lost. `flush` makes the
   * frame send it, and gets `false` when the wait is over.
   */
  canLeave(playing: () => boolean, flush: (waiting: boolean) => void): true | Observable<boolean> {
    if (!playing() || !this.saves.shouldFlush() || !this.atRisk()) return true;
    return new Observable<boolean>((decision) => {
      flush(true);
      const finish = (leave: boolean) => {
        decision.next(leave);
        decision.complete();
      };
      const deadline = Date.now() + LAST_SAVE;
      const check = () => {
        if (playing() && this.saves.needsWait() && Date.now() < deadline)
          timer = setTimeout(check, 75);
        else if (playing() && this.saves.unconfirmed()) this.leaveDecision.set(finish);
        else finish(true);
      };
      let timer = setTimeout(check, FLUSH);
      return () => {
        clearTimeout(timer);
        this.leaveDecision.set(null);
        flush(false);
      };
    });
  }

  private atRisk(): boolean {
    const offline = this.document.defaultView?.navigator.onLine === false;
    return this.saves.unsafe() || (offline && !!this.owner());
  }

  private store(view: Window, launch: LaunchResponse, target: LaunchTarget) {
    const { gameId, owner, preview } = target;
    if (!launch.canSave && (owner || preview)) return undefined;
    try {
      return view.indexedDB && new AutosaveStore(view.indexedDB, gameId, owner, preview);
    } catch {
      // Browser policy can block storage. Cloud saves still work without it.
      return undefined;
    }
  }

  /** A report that fails changes nothing for the player. `keepalive` lets the last one outlive the page. */
  private startReport(
    view: Window,
    gameId: string,
    launch: LaunchResponse
  ): PlayReport | undefined {
    const launchId = launchIdOf(launch);
    if (!launchId) return undefined;
    const url = `/api/games/${encodeURIComponent(gameId)}/launches/${launchId}/report`;
    return new PlayReport(view, this.arrival.source(gameId), (body) =>
      this.http
        .post(url, body, { ...inlineErrors(), keepalive: true })
        .subscribe({ error: () => undefined })
    );
  }
}

/** Out of sight and out of the way, at the size it had: a frame with no size stops running its game. */
function putAway(page: HTMLElement): void {
  const { width, height } = page.getBoundingClientRect();
  page.inert = true;
  page.ariaHidden = 'true';
  Object.assign(page.style, {
    position: 'fixed',
    inset: '0 auto auto 0',
    width: `${width}px`,
    height: `${height}px`,
    zIndex: '-1',
    opacity: '0',
    pointerEvents: 'none',
  });
}
