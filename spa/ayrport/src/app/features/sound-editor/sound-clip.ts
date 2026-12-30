import { Component, computed, inject, input, linkedSignal, output } from '@angular/core';
import { SoundSession } from './sound-session';
import { SoundMix, SoundNumber } from './sound-controls';
import { type Clip, seconds } from './sound-project';

// Each original is immutable. Split clips and undo states share the same peak envelope.
const waveforms = new WeakMap<AudioBuffer, string>();
function peaks(audio: AudioBuffer) {
  const stored = waveforms.get(audio);
  if (stored) return stored;
  const columns = 512;
  const result = new Float32Array(columns);
  for (let channel = 0; channel < audio.numberOfChannels; channel++) {
    const data = audio.getChannelData(channel);
    for (let i = 0; i < data.length; i++) {
      const index = Math.floor((i * columns) / data.length);
      result[index] = Math.max(result[index], Math.min(1, Math.abs(data[i])));
    }
  }
  const path = Array.from(result, (height, x) => {
    const y = Math.max(0.5, Math.round(height * 47));
    return 'M' + x + ' ' + (48 - y) + 'v' + 2 * y;
  }).join('');
  waveforms.set(audio, path);
  return path;
}

@Component({
  selector: 'app-sound-clip',
  imports: [SoundNumber, SoundMix],
  styleUrl: './sound-controls.css',
  styles: [
    `
      .wave {
        position: relative;
        border-radius: 0.7rem;
        background: var(--color-surface-2);
        overflow: hidden;
      }
      svg {
        width: 100%;
        height: 5rem;
        color: var(--accent-fg);
      }
      .wave input {
        position: absolute;
        inset: 0;
        width: 100%;
        opacity: 0;
        cursor: crosshair;
      }
      .wave:focus-within {
        outline: 2px solid var(--accent-fg);
      }
      .shade,
      .cut,
      .playhead {
        position: absolute;
        inset-block: 0;
        background: var(--color-fg);
      }
      .shade {
        opacity: 0.3;
      }
      .cut,
      .playhead {
        width: 2px;
      }
      .playhead {
        background: var(--accent);
      }
    `,
  ],
  template: ` @let c = clip();
    @let source = original();
    <div class="panel stack">
      <div class="row">
        <strong class="space">{{ source.name }}</strong>
        <span class="hint clock"
          >{{ seconds(c.to - c.from).toFixed(3) }} s of
          {{ seconds(source.audio.length).toFixed(3) }} s</span
        >
        <button type="button" (click)="s.remove(c)">Remove clip</button>
      </div>
      <div class="wave">
        <svg viewBox="0 0 512 96" preserveAspectRatio="none" aria-hidden="true">
          <path [attr.d]="wave()" stroke="currentColor" stroke-width=".8" />
          <polyline
            [attr.points]="envelope()"
            fill="none"
            stroke="var(--color-fg)"
            stroke-width="1.5"
            vector-effect="non-scaling-stroke"
          />
        </svg>
        <span class="shade" style="left:0" [style.width.%]="percent(c.from)"></span>
        <span class="shade" style="right:0" [style.width.%]="100 - percent(c.to)"></span>
        <span class="cut" [style.left.%]="percent(cursor())"></span>
        @if (playhead() !== null) {
          <span class="playhead" [style.left.%]="playhead()"></span>
        }
        <input
          type="range"
          aria-label="Split point in recording"
          [attr.aria-valuetext]="seconds(cursor()).toFixed(3) + ' seconds'"
          min="0"
          [max]="source.audio.length"
          [value]="cursor()"
          (input)="cursor.set($event.target.valueAsNumber)"
        />
      </div>
      <div class="row">
        <app-sound-number
          label="Start (s)"
          [time]="true"
          [value]="c.start"
          (edit)="adjust({ start: $event })"
        />
        <app-sound-number
          label="Trim in (s)"
          [time]="true"
          [value]="c.from"
          (edit)="adjust({ from: $event })"
        />
        <app-sound-number
          label="Trim out (s)"
          [time]="true"
          [value]="c.to"
          (edit)="adjust({ to: $event })"
        />
        <app-sound-number
          label="Fade in (s)"
          [time]="true"
          [value]="c.fadeIn"
          (edit)="adjust({ fadeIn: $event })"
        />
        <app-sound-number
          label="Fade out (s)"
          [time]="true"
          [value]="c.fadeOut"
          (edit)="adjust({ fadeOut: $event })"
        />
        <app-sound-number
          label="Split at (s)"
          [time]="true"
          [value]="cursor()"
          (edit)="cursor.set($event)"
        />
        <button type="button" (click)="s.split(c, cursor())">Split clip</button>
      </div>
      <app-sound-mix [value]="c" (adjust)="adjust($event)" (stem)="stem.emit(c.id)" />
      @if (source.credit) {
        <p class="hint">Source credit · {{ source.credit }}</p>
      }
      @if (source.provenance) {
        <details>
          <summary>Private source details</summary>
          <p class="hint">{{ source.provenance }}</p>
        </details>
      }
    </div>`,
})
export class SoundClip {
  readonly s = inject(SoundSession);
  readonly clip = input.required<Clip>();
  readonly stem = output<string>();
  readonly seconds = seconds;
  readonly original = computed(() => this.s.original(this.clip().source));
  readonly wave = computed(() => peaks(this.original().audio));
  readonly cursor = linkedSignal(() => Math.round((this.clip().from + this.clip().to) / 2));
  readonly playhead = computed(() => {
    const frame = this.s.position(),
      c = this.clip();
    if (frame === null || frame < c.start || frame >= c.start + c.to - c.from) return null;
    return this.percent(frame - c.start + c.from);
  });
  readonly envelope = computed(() => {
    const { from, to, fadeIn, fadeOut } = this.clip();
    const x = (frame: number) => this.percent(frame) * 5.12;
    return x(from) + ',95 ' + x(from + fadeIn) + ',1 ' + x(to - fadeOut) + ',1 ' + x(to) + ',95';
  });
  percent(frame: number) {
    return (100 * frame) / this.original().audio.length;
  }
  adjust(change: Partial<Clip>) {
    this.s.setClip({ ...this.clip(), ...change });
  }
}
