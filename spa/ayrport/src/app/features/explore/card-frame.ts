import { DOCUMENT } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import {
  Directive,
  ElementRef,
  computed,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { AuthService } from '@jagveerllc/platform/auth';
import { reducedMotion } from '@jagveerllc/platform/ui';
import type { LaunchResponse } from '@/core/player-bridge';

export type GameletState = 'loading' | 'ready' | 'started' | 'completed' | 'error';

/** The window one launch was opened in, for the person who was signed in then. */
export interface FrameSession {
  child: Window;
  launch: LaunchResponse;
  owner: string | null;
}

/**
 * One gamelet or story sample in an isolated frame of its own. The page and the frame only exchange lifecycle
 * messages: none of the full player's saves, scores, social features or navigation reach this content.
 */
@Directive({
  host: {
    class: 'relative block h-full w-full overflow-hidden',
    '(window:message)': 'receive($event)',
    '(document:visibilitychange)': 'hidden.set(document.hidden)',
  },
})
export abstract class CardFrame<TSession extends FrameSession> {
  readonly gameId = input.required<string>();
  readonly gameletId = input.required<string>();
  readonly revisionId = input.required<string>();
  readonly title = input.required<string>();
  readonly preview = input(false);
  readonly paused = input(false);
  readonly muted = input(true);
  readonly stateChange = output<GameletState>();

  protected readonly auth = inject(AuthService);
  protected readonly http = inject(HttpClient);
  protected readonly document = inject(DOCUMENT);
  protected readonly reducedMotion = reducedMotion();
  protected readonly mount = viewChild.required<ElementRef<HTMLElement>>('mount');
  protected readonly hidden = signal(this.document.hidden);
  protected readonly state = signal<GameletState>('loading');
  protected readonly attempt = signal(0);
  /** A new browsing context whenever this changes, so a late message never comes from an earlier launch. */
  protected readonly destination = computed(() => ({
    gameId: this.gameId(),
    gameletId: this.gameletId(),
    revisionId: this.revisionId(),
    preview: this.preview(),
    owner: this.auth.userId(),
    attempt: this.attempt(),
  }));
  protected session?: TSession;
  protected abstract readonly frame?: HTMLIFrameElement;

  /** A message `from` accepted: this launch's own window, origin and person. */
  protected abstract receive(event: MessageEvent): void;

  protected from(event: MessageEvent): TSession | undefined {
    const session = this.session;
    return session &&
      event.source === session.child &&
      event.origin === session.launch.contentOrigin &&
      this.frame?.contentWindow === session.child &&
      this.auth.userId() === session.owner &&
      event.data &&
      typeof event.data === 'object'
      ? session
      : undefined;
  }

  protected post(message: Record<string, unknown>): void {
    if (!this.session) return;
    const { child, launch } = this.session;
    child.postMessage({ ...message, nonce: launch.bridgeNonce }, launch.contentOrigin);
  }

  protected setState(state: GameletState): void {
    this.state.set(state);
    this.stateChange.emit(state);
  }

  /** Once Angular has made the frame visible: browsers ignore focus() before that. */
  protected focusWhen(allowed: () => boolean): void {
    this.document.defaultView?.requestAnimationFrame(() => {
      if (allowed()) this.frame?.focus({ preventScroll: true });
    });
  }
}
