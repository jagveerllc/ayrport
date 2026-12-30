import {
  Component,
  DOCUMENT,
  computed,
  effect,
  inject,
  Injectable,
  signal,
  untracked,
} from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { NavigationEnd, NavigationStart, Router, RouterLink } from '@angular/router';
import { firstValueFrom, Subscription } from 'rxjs';
import { AuthService } from '@jagveerllc/platform/auth';
import { inlineErrors } from '@jagveerllc/platform/http';
import { BrowserActions } from '@jagveerllc/platform/measurement';
import { Instance } from '@/core/instance';
import { kindName } from '@/core/kinds';
import { Icon } from '@/shared/components/icon';
import { SeekBar } from '@/shared/titles/seek-bar';
import { Opens } from './opens';
import { ArtImage, duration, workPath, type Work } from './works';

@Injectable({ providedIn: 'root' })
export class Player {
  private readonly http = inject(HttpClient);
  private readonly browserActions = inject(BrowserActions);
  private readonly auth = inject(AuthService);
  private readonly opens = inject(Opens);
  private audio?: HTMLAudioElement;
  private objectUrl = '';
  private request?: Subscription;
  private epoch = 0;
  readonly current = signal<Work | null>(null);
  readonly queue = signal<Work[]>([]);
  readonly playing = signal(false);
  readonly time = signal(0);
  readonly message = signal('');
  private readonly path = signal(inject(Router).url.replace(/[?#].*/, ''));
  /** Its own page has the controls, so the bar below has them on every other one. */
  readonly onItsPage = computed(() => {
    const work = this.current();
    return !!work && this.path() === workPath(work);
  });
  constructor() {
    effect(() => {
      this.auth.userId();
      untracked(() => this.stop());
    });
    inject(Router).events.subscribe((event) => {
      if (event instanceof NavigationStart && /\/(?:play|read|explore)(?:[?#/]|$)/.test(event.url))
        this.audio?.pause();
      if (event instanceof NavigationEnd)
        this.path.set(event.urlAfterRedirects.replace(/[?#].*/, ''));
    });
  }
  enqueue(work: Work) {
    if (work.audioUrl && !this.queue().some((w) => w.id === work.id))
      this.queue.update((q) => [...q, work]);
    if (!this.current()) this.message.set($localize`Choose Play to start listening.`);
  }
  skip() {
    const [next, ...rest] = this.queue();
    this.queue.set(rest);
    if (next) this.start(next);
    else this.stop();
  }
  private clear() {
    this.epoch++;
    this.request?.unsubscribe();
    const old = this.audio;
    this.audio = undefined;
    if (old) {
      old.pause();
      old.removeAttribute('src');
      old.load();
    }
    if (this.objectUrl) URL.revokeObjectURL(this.objectUrl);
    this.objectUrl = '';
    this.playing.set(false);
    this.time.set(0);
    this.message.set('');
    if (navigator.mediaSession) navigator.mediaSession.metadata = null;
  }
  stop() {
    this.clear();
    this.current.set(null);
    this.queue.set([]);
    if (navigator.mediaSession)
      for (const action of ['play', 'pause', 'nexttrack', 'seekto'] as const) {
        try {
          navigator.mediaSession.setActionHandler(action, null);
        } catch {
          /* Unsupported transport. */
        }
      }
  }
  start(work: Work) {
    if (!work.audioUrl?.startsWith('/api/works/')) return;
    this.clear();
    const version = this.epoch;
    this.current.set(work);
    this.queue.update((q) => q.filter((w) => w.id !== work.id));
    const audio = (this.audio = new Audio());
    audio.preload = 'none';
    audio.onplaying = () => {
      if (this.audio === audio && work.kind === 'track') {
        this.browserActions.count('music_played');
        // Its sample isn't the track, and an editor's preview isn't a listen.
        if (work.audioUrl !== work.clipUrl && !/[?&]preview=true/.test(work.audioUrl!))
          this.opens.count(work.id);
      }
      audio.onplaying = null;
    };
    audio.onplay = () => {
      if (this.audio === audio) {
        this.playing.set(true);
        this.message.set('');
      }
    };
    audio.onpause = () => {
      if (this.audio === audio) this.playing.set(false);
    };
    audio.onended = () => {
      if (this.audio === audio) this.skip();
    };
    audio.onerror = () => {
      if (this.audio === audio)
        this.message.set($localize`Audio unavailable. Try playing it again.`);
    };
    let checked = 0;
    audio.ontimeupdate = () => {
      if (this.audio !== audio) return;
      this.time.set(audio.currentTime);
      if (this.objectUrl && Date.now() - checked > 30000) {
        checked = Date.now();
        void this.verify(version);
      }
    };
    if (navigator.mediaSession && typeof MediaMetadata !== 'undefined') {
      navigator.mediaSession.metadata = new MediaMetadata({ title: work.title });
      try {
        navigator.mediaSession.setActionHandler('play', () => this.resume());
        navigator.mediaSession.setActionHandler('pause', () => audio.pause());
        navigator.mediaSession.setActionHandler('nexttrack', () => this.skip());
        navigator.mediaSession.setActionHandler('seekto', (d) => this.seek(d.seekTime ?? 0));
      } catch {
        /* Some devices expose only play and pause. */
      }
    }
    // Public visitors use native byte ranges. Protected audio never puts a token in the URL.
    if (!this.auth.userId()) {
      audio.src = work.audioUrl;
      this.resume();
      return;
    }
    this.message.set($localize`Loading audio…`);
    this.request = this.http
      .get(work.audioUrl, { ...inlineErrors(), responseType: 'blob' })
      .subscribe({
        next: (blob) => {
          if (this.epoch !== version) return;
          this.objectUrl = URL.createObjectURL(blob);
          audio.src = this.objectUrl;
          checked = Date.now();
          this.resume();
        },
        error: () => {
          if (this.epoch === version)
            this.message.set($localize`Track unavailable. Check your access and try again.`);
        },
      });
  }
  private async verify(version: number) {
    const url = this.current()?.audioUrl;
    if (!url) return false;
    try {
      await firstValueFrom(this.http.head(url));
      return version === this.epoch;
    } catch {
      if (version === this.epoch) {
        this.clear();
        this.message.set($localize`Access to this track has changed.`);
      }
      return false;
    }
  }
  private resume() {
    const audio = this.audio;
    if (audio?.src)
      void audio.play().catch(() => {
        if (this.audio === audio) this.message.set($localize`Press Play to resume.`);
      });
  }
  async toggle() {
    const work = this.current();
    if (!work) return;
    if (this.playing()) this.audio?.pause();
    else if (!this.audio?.src || this.audio.error) this.start(work);
    else if (!this.objectUrl || (await this.verify(this.epoch))) this.resume();
  }
  async seek(seconds: number) {
    if (this.objectUrl && !(await this.verify(this.epoch))) return;
    if (this.audio?.src) this.audio.currentTime = seconds;
  }
}

/** What plays now, below every page. */
@Component({
  selector: 'app-player-dock',
  imports: [ArtImage, Icon, RouterLink, SeekBar],
  template: `
    @if (shown(); as work) {
      <aside aria-label="Music player" i18n-aria-label>
        <app-art-image class="cover" [url]="cover()" />
        <div class="what">
          <a class="name" [routerLink]="path(work)">{{ work.title }}</a>
          <span class="line">{{ line() }}</span>
        </div>
        <button type="button" class="round play" (click)="player.toggle()">
          @if (player.playing()) {
            <app-icon name="pause" [weight]="3.4" /><span class="sr-only" i18n>Pause</span>
          } @else {
            <app-icon name="play" /><span class="sr-only" i18n>Play</span>
          }
        </button>
        @if (player.queue().length) {
          <button type="button" class="round plain" (click)="player.skip()">
            <app-icon name="next" />
            <span class="sr-only" i18n>Next ({{ player.queue().length }})</span>
          </button>
        }
        <div class="where">
          <span>{{ clock(player.time()) }}</span>
          <app-seek-bar
            class="grow"
            [time]="player.time()"
            [length]="work.edition.durationSeconds ?? 0"
            (seek)="player.seek($event)"
          />
          <span>{{ clock(work.edition.durationSeconds ?? 0) }}</span>
        </div>
        <button type="button" class="round plain" (click)="close()">
          <app-icon name="close" />
          <span class="sr-only" i18n>Close the player and clear the queue</span>
        </button>
        @if (player.message()) {
          <p role="status">{{ player.message() }}</p>
        }
      </aside>
    }
  `,
  styles: `
    :host {
      position: sticky;
      bottom: var(--below);
      z-index: 30;
    }
    aside {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 0.75rem 1.25rem;
      padding: 0.75rem var(--gutter);
      background: var(--color-surface);
    }
    .cover {
      flex: none;
      width: 3.25rem;
      height: 3.25rem;
      overflow: hidden;
      border-radius: 0.375rem;
      background: var(--color-surface-3);
    }
    .what {
      min-width: 8.125rem;
      max-width: 18rem;
    }
    .what > * {
      display: block;
      overflow: hidden;
      text-overflow: ellipsis;
      white-space: nowrap;
    }
    .name {
      font-weight: 700;
      letter-spacing: -0.01em;
      line-height: 1.3;
    }
    .line {
      color: var(--color-fg-3);
      font-size: 0.875rem;
    }
    .play {
      --size: 3rem;
      background: var(--accent);
      color: var(--on-accent);
    }
    .plain {
      background: none;
      color: inherit;
    }
    .where {
      display: flex;
      flex: 1 1 13.75rem;
      align-items: center;
      gap: 0.875rem;
      color: var(--color-fg-3);
      font-size: 0.875rem;
      font-variant-numeric: tabular-nums;
    }
    .where app-seek-bar {
      color: var(--color-fg);
    }
    p {
      flex-basis: 100%;
      font-size: 0.875rem;
    }
    @media (max-width: 39.99rem) {
      aside {
        gap: 0.5rem 0.75rem;
      }
      .cover {
        width: 2.75rem;
        height: 2.75rem;
      }
      .what {
        flex: 1;
        min-width: 0;
      }
      .plain {
        margin-inline: -0.375rem;
      }
      .where {
        display: none;
      }
    }
  `,
})
export class PlayerDock {
  readonly player = inject(Player);
  readonly clock = duration;
  readonly path = workPath;
  private readonly instance = inject(Instance);
  protected readonly shown = computed(() =>
    this.player.onItsPage() ? null : this.player.current()
  );
  protected readonly cover = computed(() => {
    const { images = [], edition } = this.player.current() ?? {};
    return (images[edition?.coverIndex ?? 0] ?? images[0])?.previewUrl ?? '';
  });
  protected readonly line = computed(
    () => this.instance.labels('track').brief(this.player.current()?.labels) || kindName('track')
  );
  private readonly document = inject(DOCUMENT);

  /** The button goes with the player: the page gets the focus. */
  protected close(): void {
    this.player.stop();
    this.document.getElementById('main-content')?.focus({ preventScroll: true });
  }
}
