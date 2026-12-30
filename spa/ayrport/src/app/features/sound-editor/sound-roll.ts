import { Component, computed, inject, output, signal } from '@angular/core';
import { SoundSession } from './sound-session';
import { SoundNumber, SoundMix } from './sound-controls';
import { type Instrument, instruments, kit, stepFrame, voices } from './sound-project';

const keys = ['C', 'C♯', 'D', 'D♯', 'E', 'F', 'F♯', 'G', 'G♯', 'A', 'A♯', 'B'];

@Component({
  selector: 'app-sound-roll',
  templateUrl: './sound-roll.html',
  styleUrls: ['./sound-controls.css', './sound-roll.css'],
  imports: [SoundNumber, SoundMix],
})
export class SoundRoll {
  readonly s = inject(SoundSession);
  readonly stem = output<string>();
  readonly voices = voices;
  readonly names = instruments;
  readonly octaves = [2, 3, 4, 5];
  readonly octave = signal(4);
  readonly length = signal(1);
  readonly velocity = signal(100);
  readonly focus = signal(0);
  readonly steps = Array.from({ length: 16 }, (_, i) => i);

  readonly rows = computed(() => {
    const instrument = this.s.instrument();
    const pitches =
      instrument === 'kit'
        ? [...kit.keys()].reverse()
        : keys.map((_, i) => (this.octave() + 1) * 12 + 11 - i);
    const notes = this.s.bar().notes.filter((n) => n.instrument === instrument);
    return pitches.map((pitch) => {
      const key = instrument === 'kit' ? kit.get(pitch)! : keys[pitch % 12] + this.octave();
      const events = notes.filter((n) => n.pitch === pitch);
      return {
        key,
        pitch,
        cells: this.steps.map((step) =>
          events.find((n) => step >= n.step && step < n.step + n.length)
        ),
      };
    });
  });

  readonly currentStep = computed(() => {
    const cursor = this.s.position();
    if (cursor === null) return -1;
    const start = (this.s.first() - 1) * 16;
    const bpm = this.s.doc().bpm;
    return this.steps.findIndex(
      (i) => stepFrame(start + i, bpm) <= cursor && cursor < stepFrame(start + i + 1, bpm)
    );
  });

  select(instrument: Instrument) {
    this.s.instrument.set(instrument);
    this.focus.set(0);
  }
  toggle(pitch: number, step: number) {
    this.s.toggle({
      instrument: this.s.instrument(),
      credit: '',
      pitch,
      step,
      length: this.length(),
      velocity: this.velocity(),
    });
  }
  move(event: KeyboardEvent, grid: HTMLElement) {
    const index = this.focus();
    const row = Math.floor(index / 16);
    const column = index % 16;
    let next = index;
    switch (event.key) {
      case 'ArrowLeft':
        if (column > 0) next--;
        break;
      case 'ArrowRight':
        if (column < 15) next++;
        break;
      case 'ArrowUp':
        if (row > 0) next -= 16;
        break;
      case 'ArrowDown':
        if (row < this.rows().length - 1) next += 16;
        break;
      case 'Home':
        next -= column;
        break;
      case 'End':
        next += 15 - column;
        break;
      default:
        return;
    }
    event.preventDefault();
    grid.querySelectorAll('button')[next]?.focus();
  }
}
