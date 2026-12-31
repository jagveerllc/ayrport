import type { HttpClient } from '@angular/common/http';
import { signal } from '@angular/core';
import { type Finished, Host } from '@jagveerllc/ayrport-player/messages';
import { Observable, map, switchMap, timeout } from 'rxjs';
import {
  RIGHTS,
  type Launch,
  type LaunchRequest,
  SANDBOX,
  admit,
  checkLaunch,
  enter,
  forget,
  reportLaunch,
  requestLaunch,
} from '@/core/work/launch';

/** How long the server has for a launch, and a preview until it has loaded more or the person can begin. */
const LAUNCH_TIME = 15_000;
export const LOAD_TIME = 90_000;
/** A launch ends after half an hour. An older one isn't played again. */
const REPLAY_AGE = 20 * 60_000;

/** What a preview needs of the page around it. */
export interface PreviewPage {
  http: HttpClient;
  document: Document;
  player: { name: string; version: string };
  reducedMotion: () => boolean;
}

/**
 * One preview in a frame of its own. It can be made ready before its card is there: until `begin` nothing of the work
 * runs, only its address is open. What it says is kept, for whoever shows it by then.
 */
export class PreviewRun {
  readonly phase = signal<'loading' | 'ready' | 'failed'>('loading');
  /** How much of it is loaded, from 0 to 1. */
  readonly progress = signal(0);
  /** How it ended. A second end of the same round doesn't count. */
  readonly end = signal<Finished['result'] | null>(null);
  /** The launch, once the frame is let in. */
  readonly launch = signal<Launch | null>(null);
  frame: HTMLIFrameElement;
  private readonly asked = Date.now();
  private readonly admission;
  private host?: Host;
  private wanted = false;
  private covered = true;
  private silent = true;
  private limit?: ReturnType<typeof setTimeout>;

  constructor(
    private readonly page: PreviewPage,
    mount: Element,
    readonly workId: string,
    private readonly request: LaunchRequest & { preview: string }
  ) {
    const frame = (this.frame = this.createFrame(
      mount,
      request.ahead ? 'opacity-0' : 'work-starting'
    ));
    const launched: Observable<Launch> = requestLaunch(page.http, workId, request).pipe(
      timeout(LAUNCH_TIME),
      switchMap((launch) =>
        admit(frame, checkLaunch(launch, page.document.location.origin)).pipe(map(() => launch))
      )
    );
    this.admission = launched.subscribe({
      next: (launch) => {
        this.launch.set(launch);
        if (this.wanted) this.start(launch);
      },
      error: () => this.fail(),
    });
  }

  get ahead(): boolean {
    return this.request.ahead === true;
  }

  /** Runs the work, as soon as its frame is let in. */
  begin(): void {
    if (this.wanted) return;
    this.wanted = true;
    const launch = this.launch();
    if (launch) this.start(launch);
  }

  /** The person got to a preview that was loaded ahead: from now on it counts as opened, and has the screen. */
  shown(): void {
    this.frame.classList.replace('opacity-0', 'work-starting');
    const report = (launch: Launch) =>
      reportLaunch(this.page.http, this.workId, launch, 'shown').subscribe({
        error: () => undefined,
      });
    const launch = this.launch();
    if (launch) report(launch);
    else this.admission.add(() => this.launch() && report(this.launch()!));
  }

  /** Something lies over it, or it isn't on a card yet: it stands still. */
  cover(covered: boolean): void {
    this.covered = covered;
    if (covered) this.host?.pause();
    else this.host?.resume();
  }

  sound(on: boolean): void {
    this.silent = !on;
    if (this.host) this.host.sound = on;
  }

  /** Once more from the beginning, in a new frame. False when that takes a new launch. */
  again(): boolean {
    const launch = this.launch();
    const { parentElement: mount } = this.frame;
    if (!launch || !mount || this.phase() === 'failed' || Date.now() - this.asked > REPLAY_AGE)
      return false;
    void this.host?.close();
    this.frame.remove();
    this.frame = this.createFrame(mount);
    this.progress.set(0);
    this.end.set(null);
    this.phase.set('loading');
    this.start(launch);
    return true;
  }

  close(): void {
    clearTimeout(this.limit);
    this.admission.unsubscribe();
    // There is nothing to save in a preview, so nobody waits for it.
    void this.host?.close();
    this.frame.remove();
    const launch = this.launch();
    if (launch) forget(this.page.document, launch);
  }

  private fail(): void {
    clearTimeout(this.limit);
    this.phase.set('failed');
  }

  /** On a slow line a game loads for minutes. It has failed only when nothing more comes. */
  private expectMore(): void {
    clearTimeout(this.limit);
    this.limit = setTimeout(() => this.fail(), LOAD_TIME);
  }

  private start(launch: Launch): void {
    const { document, player, reducedMotion } = this.page;
    this.expectMore();
    this.host = new Host({
      frame: this.frame,
      origin: launch.origin,
      player,
      language: document.documentElement.lang,
      preview: this.request.preview,
      sound: !this.silent,
      paused: this.covered,
      reducedMotion: reducedMotion(),
      lists: launch.contents,
      on: {
        loading: (progress) => {
          if (this.phase() !== 'loading' || progress === this.progress()) return;
          this.progress.set(progress);
          this.expectMore();
        },
        ready: () => {
          clearTimeout(this.limit);
          if (this.phase() === 'loading') this.phase.set('ready');
        },
        finished: ({ result }) => {
          if (!this.end()) this.end.set(result);
        },
      },
    });
    enter(this.frame, launch);
  }

  /**
   * Not to be seen until the person can begin, but never hidden: a hidden frame of another origin belongs to a process in the
   * background, which phones give next to no time. One that is loaded ahead is transparent, so that it draws only a few pictures
   * a second and leaves the device to the card on the screen.
   */
  private createFrame(mount: Element, look = 'work-starting'): HTMLIFrameElement {
    const frame = this.page.document.createElement('iframe');
    frame.className = `work-frame absolute inset-0 block h-full w-full border-0 ${look}`;
    frame.setAttribute('sandbox', SANDBOX);
    frame.allow = RIGHTS;
    frame.referrerPolicy = 'no-referrer';
    frame.tabIndex = -1;
    mount.append(frame);
    return frame;
  }
}
