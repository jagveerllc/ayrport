import { HttpClient } from '@angular/common/http';
import { DOCUMENT, ElementRef, Injectable, OnDestroy, inject, signal } from '@angular/core';
import {
  type Finished,
  Host,
  RequestError,
  type SaveInfo,
  type Services,
} from '@jagveerllc/ayrport-player/messages';
import { inlineErrors } from '@jagveerllc/platform/http';
import { formatDate } from '@jagveerllc/platform/i18n';
import { ConfirmService, ToastService } from '@jagveerllc/platform/ui';
import { AuthService } from '@jagveerllc/platform/auth';
import { Observable, Subject, firstValueFrom, takeUntil } from 'rxjs';
import { Arrival } from '@/core/arrival';
import { APP_CONFIG } from '@/core/instance';
import { LastSaves } from '@/core/last-saves';
import { accountServices, askAccount } from '@/core/work/account-services';
import { DeviceProgressStore, moveToAccount } from '@/core/work/device-progress';
import { type Launch, admit, checkLaunch, enter, forget } from '@/core/work/launch';
import { ROOMS, Rooms, type RoomsHost } from '@/core/work/rooms';
import { dropOldUnsent, withUnsent } from '@/core/work/unsent-saves';
import { PlayReport } from './play-report';
import { PlayerSaves } from './player-saves';
import { keepsProgress, uses } from './work-view';

export interface LaunchTarget {
  frame: HTMLIFrameElement;
  workId: string;
  /** The address of its page, by which the visit knows how the person came to it. */
  path: string;
  /** What the title is called, for a message after its page is gone. */
  name: string;
  /** Who was signed in when the page asked for the launch. */
  owner: string | null;
  /** A maker's own test, which no statistics count. */
  test: boolean;
  /** Whether the page still shows this launch. */
  current: () => boolean;
  events: {
    /** How much is loaded, from 0 to 1. It can come again after `ready`. */
    loading(progress: number): void;
    ready(): void;
    finished?(end: Finished): void;
    unlocked(achievement: { id: string; title?: string }): void;
  } & Pick<RoomsHost, 'invitation' | 'invite'>;
}

/** How long a last save may take, and how long a work has to begin one when the page asks before it is left. */
const LAST_SAVE = 3500;
const FLUSH = 350;

const pause = (milliseconds: number) => new Promise<void>((done) => setTimeout(done, milliseconds));

/**
 * One play of a work in its isolated frame, for the page that provides it: the checks before the frame opens, what
 * answers the work for the launch's owner, the report for the studio, and leaving without losing progress. Leaving takes
 * no time: the page goes at once, and its frame stays in the document, out of sight, until the last save is confirmed.
 * The page keeps it there with `(animate.leave)` and `finished`.
 */
@Injectable()
export class LaunchSession implements OnDestroy {
  private readonly page = inject<ElementRef<HTMLElement>>(ElementRef, { optional: true });
  private readonly document = inject(DOCUMENT);
  private readonly view = this.document.defaultView!;
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);
  private readonly app = inject(APP_CONFIG).app;
  private readonly confirm = inject(ConfirmService);
  private readonly device = inject(DeviceProgressStore);
  private readonly arrival = inject(Arrival);
  private readonly toast = inject(ToastService);
  private readonly lastSaves = inject(LastSaves);
  private readonly closed = new Subject<void>();
  private report?: PlayReport;
  private target?: LaunchTarget;
  private admitted?: Launch;
  private host?: Host;
  private rooms?: Rooms;
  private leaving = false;
  private covered = false;
  private silent = false;
  /** Settles when a page that was left may go from the document. */
  finished: Promise<void> = Promise.resolve();
  readonly saves = new PlayerSaves();
  /** Whether anything of this play is kept. A poem that is only read has nothing to lose. */
  readonly keeps = signal(false);
  /** Set while the person decides whether to leave unsaved progress behind. */
  readonly leaveDecision = signal<((leave: boolean) => void) | null>(null);

  owner(): string | null {
    return this.auth.isAuthenticated() ? this.auth.userId() : null;
  }

  /**
   * Before a signed-in launch: offers to move the progress this browser kept from before the person signed in. The
   * account's own saves are replaced only when they choose that. Without an answer from either store the launch goes
   * on, and the question comes back next time.
   */
  async offerDeviceProgress(title: { id: string; title: string }, current: () => boolean) {
    const subject = this.owner();
    if (!subject) return;
    const same = () => current() && this.owner() === subject;
    try {
      const progress = await this.device.offer(title.id, subject);
      if (!progress || !same()) return;
      const account = accountServices(askAccount(this.http, { workId: title.id }, same));
      const saved: SaveInfo[] = await account.saves.list();
      if (!same()) return;
      const replaces = saved.length > 0 && progress.saves.length > 0;
      const here = $localize`This browser has progress in ${title.title}:title: from before you signed in, last saved ${formatDate(progress.savedAt, 'dateTime')}:updatedAt:.`;
      const last = saved.map(({ savedAt }) => savedAt).sort();
      const move = await this.confirm.ask({
        title: $localize`Use the progress from this device?`,
        message: replaces
          ? $localize`${here}:here: Your account has progress from ${formatDate(last.at(-1)!, 'dateTime')}:updatedAt:. Using this device's progress replaces it.`
          : $localize`${here}:here: Move it to your account to continue from it on any device.`,
        confirmLabel: replaces ? $localize`Use this device's` : $localize`Move to my account`,
        cancelLabel: replaces ? $localize`Keep my account's` : $localize`Leave it here`,
        destructive: false,
      });
      if (!same()) return;
      if (!move) return await this.device.leave(title.id, subject, progress);
      await moveToAccount(progress, account, saved);
      await this.device.delete(title.id);
    } catch (error) {
      console.warn('[Player] Could not move the progress on this device', error);
    }
  }

  /** Settles when a play of this title that was just left has saved: a new one starts from there. */
  settled(titleId: string): Promise<void> {
    return this.lastSaves.settled(titleId);
  }

  /**
   * Opens the launch in its frame, and is done when the work's own address is in it. Fails when the launch doesn't fit
   * the frame or the person signed in, or isn't let in. When it is closed meanwhile, it answers false.
   */
  async open(launch: Launch, target: LaunchTarget): Promise<boolean> {
    const { frame, workId, owner, test, events } = target;
    checkLaunch(launch, this.document.location.origin);
    if (owner !== this.owner() || (launch.canSave && !owner))
      throw new Error('Session changed during launch.');
    this.close();
    this.target = target;
    this.saves.used.set(uses(launch.contents, 'saves'));
    this.keeps.set(keepsProgress(launch.contents));
    const admitted = firstValueFrom(admit(frame, launch).pipe(takeUntil(this.closed)), {
      defaultValue: 'closed' as const,
    });
    const allowed = () =>
      this.target === target && (this.leaving || target.current()) && this.owner() === owner;
    const services = this.answers(launch, target, allowed);
    // A page that is slow to let the work in can fail before the browser's store has answered.
    const [entered, { answering, additions }] = await Promise.all([admitted, services]);
    if (entered === 'closed' || this.target !== target) return false;
    this.admitted = launch;

    const { contents, preview, chapter } = launch;
    if (!test && !preview) this.report = this.startReport(target, launch);
    const { report } = this;
    let ready = false;
    this.host = new Host({
      frame,
      origin: launch.origin,
      player: { name: this.app.name, version: this.app.version },
      language: this.document.documentElement.lang,
      preview: preview?.id ?? null,
      chapter,
      sound: !this.silent,
      paused: this.covered,
      reducedMotion: this.view.matchMedia?.('(prefers-reduced-motion: reduce)').matches ?? false,
      services: answering,
      additions,
      lists: contents,
      on: {
        loading: (progress) => target.current() && events.loading(progress),
        ready: () => {
          if (!target.current()) return;
          events.ready();
          if (!ready) report?.ready();
          ready = true;
        },
        finished: (end) => target.current() && events.finished?.(end),
        error: ({ kind, ...place }) => report?.failed({ type: kind, ...place }),
        unlocked: (id) =>
          target.current() &&
          events.unlocked(contents.achievements?.find((one) => one.id === id) ?? { id }),
      },
    });
    enter(frame, launch);
    return true;
  }

  /** Something of the page lies over the work, which stops for as long. */
  cover(covered: boolean): void {
    this.covered = covered;
    if (covered) this.host?.pause();
    else this.host?.resume();
  }

  sound(on: boolean): void {
    this.silent = !on;
    if (this.host) this.host.sound = on;
  }

  /** Ends the play at once and empties its frame. What the work still asks for is refused. */
  close(frame?: HTMLIFrameElement): void {
    this.target = undefined;
    this.closed.next();
    this.endReport();
    this.rooms?.close();
    this.rooms = undefined;
    void this.host?.close();
    this.host = undefined;
    this.saves.reset();
    frame?.contentWindow?.location.replace('about:blank');
    if (this.admitted) forget(this.document, this.admitted);
    this.admitted = undefined;
  }

  /** The page is left: it is out of sight now, and its work saves. */
  ngOnDestroy(): void {
    const { target, host } = this;
    if (!target || !host) return this.close(target?.frame);
    this.leaving = true;
    this.endReport();
    if (this.page) putAway(this.page.nativeElement);
    target.frame.blur();
    this.finished = this.lastSave(target, host);
    this.lastSaves.add(target.workId, this.finished);
  }

  /**
   * People leave at once while their progress is safe. When a save already failed, or can't get through without a
   * connection, the work gets a moment to send it again, and then the page asks before it is lost.
   */
  canLeave(playing: () => boolean): true | Observable<boolean> {
    if (!playing() || !this.atRisk()) return true;
    return new Observable<boolean>((decision) => {
      const { covered } = this;
      this.cover(true);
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
        this.cover(covered);
      };
    });
  }

  private async lastSave(target: LaunchTarget, host: Host): Promise<void> {
    const deadline = Date.now() + LAST_SAVE;
    await host.close();
    while (this.saves.needsWait() && Date.now() < deadline) await pause(75);
    const lost = this.saves.unconfirmed() && this.owner() === target.owner;
    this.close(target.frame);
    if (lost)
      this.toast.error($localize`Your latest progress in ${target.name}:title: may not be saved.`);
  }

  private atRisk(): boolean {
    return this.saves.unsafe() || (this.view.navigator.onLine === false && !!this.owner());
  }

  /** What answers the work: the account, or for a visitor this browser. Nothing does in a preview. */
  private async answers(launch: Launch, target: LaunchTarget, allowed: () => boolean) {
    const { releaseId, contents, preview, canSave } = launch;
    const { workId, owner, test, events } = target;
    if (preview) return { answering: {}, additions: {} };
    if (!canSave || !owner) {
      const kept = await this.device.services(workId, contents);
      if (!kept?.saves) {
        this.saves.unavailable();
        return { answering: {}, additions: {} };
      }
      const saves = this.saves.watch(kept.saves, { device: true });
      const guarded = Object.entries({ ...kept, saves, person: { get: () => ({ name: null }) } });
      const answering: Services = Object.fromEntries(
        guarded.map(([name, service]) => [name, whileOpen(allowed, service)])
      );
      return { answering, additions: {} };
    }
    const ask = askAccount(this.http, { workId, releaseId, test }, allowed);
    const services = accountServices(ask);
    const saves = this.saves.watch(withUnsent(services.saves, owner, workId), { device: false });
    void dropOldUnsent();
    if (uses(contents, ROOMS))
      this.rooms = new Rooms(ask, workId, {
        origin: this.document.location.origin,
        invitation: events.invitation,
        invite: events.invite,
        emit: (event, data) => this.host?.send(`${ROOMS}.${event}`, data),
      });
    return { answering: { ...services, saves }, additions: this.rooms?.additions ?? {} };
  }

  private endReport(): void {
    this.report?.close();
    this.report = undefined;
  }

  /** A report that fails changes nothing for the player. `keepalive` lets the last one outlive the page. */
  private startReport({ workId, path }: LaunchTarget, { launchId }: Launch): PlayReport {
    const url = `/api/works/${encodeURIComponent(workId)}/launches/${encodeURIComponent(launchId)}/report`;
    return new PlayReport(this.view, this.arrival.source(path), (body) =>
      this.http
        .post(url, body, { ...inlineErrors(), keepalive: true })
        .subscribe({ error: () => undefined })
    );
  }
}

/** The same service, as long as the play goes on: a work that was closed can still have asked for something. */
function whileOpen<T extends object>(allowed: () => boolean, service: T): T {
  return Object.fromEntries(
    Object.entries(service).map(([name, run]) => [
      name,
      (...given: unknown[]) => {
        if (!allowed()) throw new RequestError('unavailable', 'The work was closed.');
        return (run as (...given: unknown[]) => unknown)(...given);
      },
    ])
  ) as T;
}

/**
 * Out of the way, at the size it had: a frame with no size stops running its work. A trace of it lies over the next page, because
 * a work that nothing can be seen of gets one picture in a second from Chrome, and some save only with their next ones.
 */
function putAway(page: HTMLElement): void {
  const { width, height } = page.getBoundingClientRect();
  page.inert = true;
  page.ariaHidden = 'true';
  Object.assign(page.style, {
    position: 'fixed',
    inset: '0 auto auto 0',
    width: `${width}px`,
    height: `${height}px`,
    zIndex: '100',
    opacity: '0.001',
    pointerEvents: 'none',
  });
}
