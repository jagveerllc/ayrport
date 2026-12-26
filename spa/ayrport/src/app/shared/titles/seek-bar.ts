import { Component, computed, input, output, signal } from '@angular/core';
import { duration } from '@/features/works/works';

/** How far something has played, and the way to another moment. */
@Component({
  selector: 'app-seek-bar',
  host: { class: 'block' },
  template: `
    <input
      type="range"
      aria-label="Playback position"
      i18n-aria-label
      min="0"
      step="1"
      [max]="length()"
      [value]="at()"
      [attr.aria-valuetext]="clock(at())"
      [style.--done]="done()"
      (input)="moving.set(+$any($event.target).value)"
      (change)="moving.set(null); seek.emit(+$any($event.target).value)"
    />
  `,
  styles: `
    :host {
      --bar: 0.25rem;
    }
    input {
      display: block;
      width: 100%;
      height: 2.75rem;
      background: none;
      appearance: none;
      cursor: pointer;
    }
    input::-webkit-slider-runnable-track {
      height: var(--bar);
      border-radius: 999px;
      background: linear-gradient(to right, currentColor var(--done), var(--seek-rest) var(--done));
    }
    input::-moz-range-track {
      height: var(--bar);
      border-radius: 999px;
      background: var(--seek-rest);
    }
    input::-moz-range-progress {
      height: var(--bar);
      border-radius: 999px;
      background: currentColor;
    }
    input::-webkit-slider-thumb {
      width: 1rem;
      height: 1rem;
      margin-top: calc(var(--bar) / 2 - 0.5rem);
      border-radius: 50%;
      background: currentColor;
      appearance: none;
      opacity: 0;
    }
    input::-moz-range-thumb {
      width: 1rem;
      height: 1rem;
      border: 0;
      border-radius: 50%;
      background: currentColor;
      opacity: 0;
    }
    input:is(:hover, :focus-visible)::-webkit-slider-thumb {
      opacity: 1;
    }
    input:is(:hover, :focus-visible)::-moz-range-thumb {
      opacity: 1;
    }
    @media (forced-colors: active) {
      input {
        appearance: auto;
      }
    }
  `,
})
export class SeekBar {
  /** Both in seconds. */
  readonly time = input.required<number>();
  readonly length = input.required<number>();
  readonly seek = output<number>();
  /** Where the handle is while somebody moves it. */
  protected readonly moving = signal<number | null>(null);
  protected readonly at = computed(() => Math.min(this.moving() ?? this.time(), this.length()));
  protected readonly done = computed(() =>
    this.length() ? (this.at() / this.length()) * 100 + '%' : '0%'
  );
  protected readonly clock = duration;
}
