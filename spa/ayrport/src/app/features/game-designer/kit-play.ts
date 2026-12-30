import { HttpClient } from '@angular/common/http';
import {
  Component,
  ElementRef,
  effect,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { inlineErrors } from '@jagveerllc/platform/http';
import { challenge as sample, problems, type GameProject, type TestStart } from './project';
import { kitPins } from './kit-pins';

const channel = 'ayrport.practice.v1';
interface Host {
  origin: string;
  kit: string;
  hash: string;
}

export function practiceAddress(host: Host, kit: string, pin: string, app: string): string | null {
  try {
    const url = new URL(host.origin);
    const local = url.hostname.endsWith('.localhost') && url.protocol === 'http:';
    if (
      (!local && url.protocol !== 'https:') ||
      !url.hostname.startsWith('practice.') ||
      url.origin !== host.origin ||
      url.origin === app ||
      host.kit !== kit ||
      host.hash !== pin ||
      !/^[0-9a-f]{64}$/.test(pin)
    )
      return null;
    return url.origin + '/kit/' + kit + '/' + pin;
  } catch {
    return null;
  }
}

@Component({
  selector: 'app-kit-play',
  template: ` <section class="grid gap-2" aria-label="Practice game">
    @if (error()) {
      <p role="alert" class="text-sm">{{ error() }}</p>
      <button class="btn btn-secondary" type="button" (click)="retry.update(increment)">
        Retry practice
      </button>
    } @else {
      <div class="relative overflow-hidden rounded-xl bg-slate-950" style="aspect-ratio:20/11">
        <iframe
          #frame
          sandbox="allow-scripts allow-same-origin"
          credentialless
          allow="microphone 'none'; camera 'none'; geolocation 'none'; payment 'none'"
          referrerpolicy="no-referrer"
          title="Disposable practice game"
          class="absolute inset-0 size-full border-none"
        ></iframe>
        @if (!running()) {
          <p class="absolute inset-0 grid place-items-center text-white" role="status">
            Preparing practice…
          </p>
        }
      </div>
      <div class="flex flex-wrap gap-2">
        <button
          type="button"
          class="btn btn-secondary min-h-11"
          [disabled]="!running()"
          (click)="pause(!paused())"
        >
          {{ paused() ? 'Resume' : 'Pause' }}
        </button>
        <button
          type="button"
          class="btn btn-secondary min-h-11"
          [disabled]="!running()"
          (click)="mute()"
        >
          {{ muted() ? 'Sound on' : 'Mute' }}
        </button>
        <button
          type="button"
          class="btn btn-secondary min-h-11"
          [disabled]="!running()"
          (click)="restart()"
        >
          Restart
        </button>
      </div>
      <p class="text-sm text-fg-2" aria-live="polite">
        {{ outcome() }} Practice progress disappears when you leave.
      </p>
    }
  </section>`,
})
export class KitPlay {
  private readonly http = inject(HttpClient);
  private readonly frame = viewChild<ElementRef<HTMLIFrameElement>>('frame');
  readonly project = input.required<GameProject>();
  readonly level = input<string>();
  readonly spawn = input<TestStart['spawn']>();
  readonly detail = input<'high' | 'low'>('high');
  readonly challenge = input(false);
  readonly finished = output<{ won: boolean; score: number }>();
  protected readonly retry = signal(0);
  protected readonly increment = (v: number) => v + 1;
  protected readonly running = signal(false);
  protected readonly error = signal('');
  protected readonly muted = signal(true);
  protected readonly paused = signal(false);
  protected readonly outcome = signal('');
  private send: (event: string, value?: boolean) => void = () => {};
  private done = false;

  constructor() {
    effect(() => {
      this.retry();
      this.project();
      this.level();
      this.spawn();
      this.challenge();
      this.detail();
      this.error.set('');
    });
    effect((cleanup) => {
      const frame = this.frame()?.nativeElement;
      const data = this.project();
      const preview = this.challenge();
      const level = preview ? data.challenge.level : this.level();
      const spawn = preview ? undefined : this.spawn();
      if (!frame) return;
      const issue = problems(data)[0];
      if (issue) {
        this.error.set(issue);
        return;
      }
      const kit = data.kit;
      const pin = kitPins[kit];
      const nonce = crypto.randomUUID();
      const project = preview ? sample(data) : data;
      const payload = { project, level, spawn, challenge: preview, detail: this.detail() };
      if (new TextEncoder().encode(JSON.stringify(payload)).length > 512 * 1024) {
        this.error.set('Practice data must fit within 512 KiB. Try fewer rooms.');
        return;
      }
      let phase: 'connecting' | 'starting' | 'playing' | 'closed' = 'connecting';
      let origin = '';
      this.running.set(false);
      this.outcome.set('');
      this.paused.set(false);
      this.muted.set(true);
      this.done = false;
      const fail = () => {
        if (phase !== 'closed')
          this.error.set(
            'Practice could not start. Check the game domain and kit version, then retry. You can keep editing.'
          );
      };
      const post = (event: string, payload?: unknown) => {
        if (origin && phase !== 'closed')
          frame.contentWindow?.postMessage({ type: channel, nonce, event, payload }, origin);
      };
      this.send = post;
      const timer = window.setTimeout(fail, 10000);
      const receive = (e: MessageEvent) => {
        if (
          !origin ||
          e.origin !== origin ||
          e.source !== frame.contentWindow ||
          e.data?.type !== channel ||
          e.data.nonce !== nonce
        )
          return;
        const { event, payload: result } = e.data;
        if (event === 'ready' && phase === 'connecting') {
          phase = 'starting';
          post('start', payload);
        } else if (event === 'playing' && phase === 'starting') {
          clearTimeout(timer);
          phase = 'playing';
          this.running.set(true);
          if (document.hidden) this.pause(true);
        } else if (
          event === 'finished' &&
          phase === 'playing' &&
          !this.done &&
          typeof result?.won === 'boolean' &&
          Number.isFinite(result.score)
        ) {
          this.done = true;
          this.outcome.set(result.won ? 'Completed.' : 'Round over.');
          this.finished.emit({ won: result.won, score: result.score });
        } else if (event === 'error') fail();
      };
      const hide = () => {
        if (document.hidden && phase === 'playing') this.pause(true);
      };
      window.addEventListener('message', receive);
      document.addEventListener('visibilitychange', hide);
      const request = this.http.get<Host>('/api/studio/kits/' + kit, inlineErrors()).subscribe({
        next: (host) => {
          const href = practiceAddress(host, kit, pin, location.origin);
          if (!href) {
            fail();
            return;
          }
          origin = host.origin;
          frame.src = href + '#' + nonce;
        },
        error: fail,
      });
      cleanup(() => {
        clearTimeout(timer);
        request.unsubscribe();
        post('dispose');
        phase = 'closed';
        window.removeEventListener('message', receive);
        document.removeEventListener('visibilitychange', hide);
        frame.src = 'about:blank';
      });
    });
  }

  protected pause(value: boolean): void {
    this.paused.set(value);
    this.send('pause', value);
  }
  protected mute(): void {
    this.muted.update((v) => !v);
    this.send('mute', this.muted());
  }
  protected restart(): void {
    this.done = false;
    this.outcome.set('');
    this.send('restart');
    this.pause(false);
  }
}
