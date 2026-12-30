import { HttpClient } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  effect,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import type { Subscription } from 'rxjs';

/** A recording or a sample that is in the workspace, to listen to. It is loaded when somebody asks for it. */
@Component({
  selector: 'app-studio-sound',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (source(); as url) {
      <audio
        #player
        class="w-full"
        controls
        autoplay
        [src]="url"
        [attr.aria-label]="label()"
        (timeupdate)="at.emit(player.currentTime)"
      ></audio>
    } @else {
      <button
        class="btn btn-secondary btn-sm"
        type="button"
        [disabled]="loading()"
        (click)="load()"
      >
        {{ loading() ? 'Loading…' : 'Listen to ' + label() }}
      </button>
      @if (error()) {
        <p class="mt-2 text-sm text-danger-fg" role="alert">{{ error() }}</p>
      }
    }
  `,
})
export class StudioSound {
  private readonly http = inject(HttpClient);
  readonly url = input.required<string>();
  /** Such as "the sample". */
  readonly label = input.required<string>();
  /** Where it plays, in seconds. */
  readonly at = output<number>();

  protected readonly source = signal('');
  protected readonly loading = signal(false);
  protected readonly error = signal('');
  private request?: Subscription;

  constructor() {
    effect(() => {
      this.url();
      this.clear();
    });
    inject(DestroyRef).onDestroy(() => this.clear());
  }

  protected load(): void {
    this.error.set('');
    this.loading.set(true);
    // The address needs a token, which an audio element doesn't send.
    this.request = this.http
      .get(this.url(), { ...inlineErrors(), responseType: 'blob' })
      .subscribe({
        next: (sound) => {
          this.loading.set(false);
          this.source.set(URL.createObjectURL(sound));
        },
        error: (error: unknown) => {
          this.loading.set(false);
          this.error.set(errorMessage(error));
        },
      });
  }

  private clear(): void {
    this.request?.unsubscribe();
    this.loading.set(false);
    this.source.update((url) => {
      if (url) URL.revokeObjectURL(url);
      return '';
    });
  }
}
