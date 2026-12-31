import { Component, ElementRef, computed, input, viewChild } from '@angular/core';
import { about, money } from './asks';
import type { ProjectSession } from './project-session';

/** Has a text of the work read aloud, by a voice that nobody has. */
@Component({
  selector: 'app-voice-form',
  template: `
    @let asks = session().asks;
    @let next = asks.voice();
    <form (submit)="send($event)">
      <label for="voice-brief" class="section-title">What should it say?</label>
      <textarea
        #box
        id="voice-brief"
        class="input mt-3 w-full"
        rows="4"
        maxlength="2000"
        autocomplete="off"
        aria-describedby="voice-length"
        placeholder="The snow had stopped. Only the lamp was still awake."
        [disabled]="asks.moving()"
        [value]="next.brief"
        (input)="set({ brief: box.value })"
        (keydown.control.enter)="send($event)"
        (keydown.meta.enter)="send($event)"
      ></textarea>
      <p id="voice-length" class="mt-1 text-xs text-fg-3">
        Word for word, in up to 2,000 characters. Record a longer text in parts.
      </p>
      <div class="mt-4 grid gap-4 sm:grid-cols-2">
        <div>
          <label for="voice-name" class="label">Voice</label>
          <select
            #name
            id="voice-name"
            class="select w-full"
            [disabled]="asks.moving()"
            (change)="set({ name: name.value })"
          >
            @for (group of voices(); track group.label) {
              <optgroup [label]="group.label">
                @for (voice of group.voices; track voice.name) {
                  <option [value]="voice.name" [selected]="next.name === voice.name">
                    {{ voice.name }}, {{ voice.sounds.toLowerCase() }}
                  </option>
                }
              </optgroup>
            }
          </select>
        </div>
        <div>
          <label for="voice-style" class="label">How it speaks</label>
          <input
            #style
            id="voice-style"
            type="text"
            class="input w-full"
            maxlength="200"
            autocomplete="off"
            placeholder="Slowly, like a bedtime story"
            [disabled]="asks.moving()"
            [value]="next.style"
            (input)="set({ style: style.value })"
          />
        </div>
      </div>
      <button
        type="submit"
        class="btn btn-primary mt-4 min-h-11"
        [disabled]="disabled() || !next.brief.trim()"
      >
        Read it aloud{{ about(asks.voicePrice()) }}
      </button>
      <p class="mt-3 text-xs text-fg-3">
        @if (money(asks.voicePrice()?.most ?? 0); as most) {
          It never costs more than {{ most }}.
        }
        The AI model gets this text and how it should be spoken. The voices are invented, and none
        may speak as a real person.
      </p>
    </form>
  `,
})
export class VoiceForm {
  readonly session = input.required<ProjectSession>();
  readonly disabled = input(false);

  private readonly box = viewChild.required<ElementRef<HTMLTextAreaElement>>('box');
  protected readonly about = about;
  protected readonly money = money;
  protected readonly voices = computed(() => {
    const all = this.session().asks.voices();
    return [
      { label: 'Higher', voices: all.filter(({ higher }) => higher) },
      { label: 'Deeper', voices: all.filter(({ higher }) => !higher) },
    ].filter(({ voices }) => voices.length);
  });

  focus() {
    this.box().nativeElement.focus();
  }

  protected set(change: { brief?: string; name?: string; style?: string }) {
    this.session().asks.nextVoice.update((next) => ({ ...next, ...change }));
  }

  protected send(event: Event) {
    event.preventDefault();
    const { asks } = this.session();
    if (!this.disabled() && asks.voice().brief.trim()) void asks.speak();
  }
}
