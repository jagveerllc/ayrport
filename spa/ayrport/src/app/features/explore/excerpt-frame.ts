import { Component, computed, effect, input, signal, untracked } from '@angular/core';
import { timeout } from 'rxjs';
import { inlineErrors } from '@jagveerllc/platform/http';
import { prepareEmbedUrl, type LaunchResponse } from '@/core/player-bridge';
import { CardFrame, type FrameSession } from './card-frame';

const CHANNEL = 'ayrport.excerpt.v1';
interface ExcerptLaunch extends LaunchResponse {
  launchId: string;
  entry: 'excerpt';
  slug: string;
}
interface Session extends FrameSession {
  frame: HTMLIFrameElement;
  launch: ExcerptLaunch;
  initialized: boolean;
  deadline: ReturnType<typeof setTimeout>;
}

/** A sample never attaches the player bridge. Continue is a host action, never a frame message. */
@Component({
  selector: 'app-excerpt-frame',
  template: `
    <div #mount class="absolute inset-0"></div>
    @if (state() === 'loading') {
      <div class="absolute inset-x-0 bottom-6 flex justify-center" role="status">
        <span class="flex items-center gap-2 rounded-full bg-black/80 px-4 py-2 text-sm text-white">
          <span class="spinner" aria-hidden="true"></span>
          <ng-container i18n>Opening excerpt…</ng-container>
        </span>
      </div>
    } @else if (state() === 'error') {
      <div class="absolute inset-0 grid place-content-center gap-4 bg-surface p-5 text-center">
        <p role="status" i18n>This excerpt couldn’t open. It may have changed.</p>
        <button type="button" class="btn btn-secondary min-h-11" (click)="restart()" i18n>
          Try again
        </button>
      </div>
    }
  `,
})
export class ExcerptFrame extends CardFrame<Session> {
  readonly slug = input.required<string>();
  private readonly stopped = computed(
    () => this.paused() || this.hidden() || this.state() === 'completed'
  );
  // Delay the initial launch until visible. Once delivered, retain the paused scene on tab changes.
  private readonly delivered = signal<ReturnType<typeof this.destination> | null>(null);
  private readonly active = computed(() => {
    const slot = this.destination();
    return this.delivered() === slot || (!this.hidden() && !this.paused()) ? slot : null;
  });
  protected get frame() {
    return this.session?.frame;
  }

  constructor() {
    super();
    effect((cleanup) => {
      const slot = this.active();
      if (!slot) return;
      const mount = this.mount().nativeElement;
      untracked(() => {
        this.setState('loading');
        const frame = this.document.createElement('iframe');
        // Not hidden while it loads: Chrome would give it no time to start.
        frame.className = 'block h-full w-full border-0 scheme-dark opacity-0';
        frame.setAttribute('sandbox', 'allow-scripts allow-same-origin');
        frame.referrerPolicy = 'no-referrer';
        frame.inert = true;
        frame.dataset['testid'] = 'excerpt-frame';
        frame.title = this.title();
        mount.append(frame);
        const path =
          '/api/stories/' +
          encodeURIComponent(slot.gameId) +
          '/excerpts/' +
          encodeURIComponent(slot.gameletId) +
          '/launch';
        const request = this.http
          .post<ExcerptLaunch>(
            path,
            {
              revisionId: slot.revisionId,
              preview: slot.preview,
            },
            inlineErrors()
          )
          .pipe(timeout(15000))
          .subscribe({
            next: (launch) => {
              if (this.active() !== slot) return;
              try {
                if (
                  launch.entry !== 'excerpt' ||
                  !launch.launchId ||
                  launch.slug !== this.slug() ||
                  launch.canSave !== false ||
                  !frame.contentWindow
                )
                  throw new Error('Invalid excerpt launch');
                const url = prepareEmbedUrl(launch, this.document.location.origin);
                this.delivered.set(slot);
                frame.allow = 'autoplay ' + launch.contentOrigin;
                this.session = {
                  child: frame.contentWindow,
                  owner: slot.owner,
                  frame,
                  launch,
                  initialized: false,
                  deadline: setTimeout(() => this.fail(), 20000),
                };
                frame.contentWindow.location.replace(url.href);
              } catch {
                this.fail();
              }
            },
            error: () => this.fail(),
          });
        cleanup(() => {
          request.unsubscribe();
          this.dispose();
          frame.remove();
        });
      });
    });

    effect(() => {
      const state = this.state();
      const stopped = this.stopped();
      if (!this.session || state === 'loading' || state === 'error') return;
      // Leave the final passage available for scrolling and assistive technology.
      this.session.frame.inert = this.hidden() || this.paused();
      this.send(stopped ? 'pause' : 'resume');
    });
    effect(() => {
      const muted = this.muted();
      // The initial setting travels in initialize. Avoid restarting narration on each lifecycle event.
      if (this.session?.initialized) this.send('mute', { muted });
    });
  }

  private dispose(): void {
    if (!this.session) return;
    clearTimeout(this.session.deadline);
    this.send('dispose');
    this.session.frame.remove();
    this.session = undefined;
  }

  private fail(): void {
    this.dispose();
    this.setState('error');
  }

  private send(type: string, payload: Record<string, boolean> = {}): void {
    this.post({ channel: CHANNEL, slug: this.session?.launch.slug, type, payload });
  }

  protected receive(event: MessageEvent): void {
    const session = this.from(event);
    if (
      !session ||
      event.data.channel !== CHANNEL ||
      event.data.nonce !== session.launch.bridgeNonce ||
      event.data.slug !== session.launch.slug
    )
      return;
    const type = event.data.type;
    if (!session.initialized) {
      if (type !== 'hello') return;
      session.initialized = true;
      this.send('initialize', {
        paused: this.stopped(),
        muted: this.muted(),
        reducedMotion: this.reducedMotion(),
      });
      return;
    }
    if (this.state() === 'loading') {
      if (type === 'ready') {
        clearTimeout(session.deadline);
        session.frame.classList.remove('opacity-0');
        this.setState('ready');
      }
    } else if (type === 'started' && this.state() === 'ready') {
      this.setState('started');
    } else if (type === 'finished' && this.state() !== 'completed') {
      this.setState('completed');
    }
  }

  restart(): void {
    if (!this.session || this.state() === 'error') {
      this.attempt.update((value) => value + 1);
      return;
    }
    if (this.state() === 'loading') return;
    this.setState('ready');
    this.send('restart');
    this.send(this.stopped() ? 'pause' : 'resume');
    this.focus();
  }

  focus(): void {
    this.focusWhen(() => !this.stopped());
  }
}
