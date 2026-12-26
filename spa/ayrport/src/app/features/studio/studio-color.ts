import { HttpClient } from '@angular/common/http';
import { Component, inject, input, model, signal } from '@angular/core';
import { inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';
import { TitleColor } from '@/shared/titles/title-color';
import { colorsOf } from './cover-colors';
import type { StudioMediaList } from './studio-media';

/** The color that a title's page stands on, which its publisher picks or takes from the cover. */
@Component({
  selector: 'app-studio-color',
  imports: [TitleColor],
  template: `
    <fieldset [disabled]="disabled()">
      <legend class="block text-sm font-medium text-fg">Color of its page</legend>
      <div class="mt-2 flex flex-wrap items-center gap-2">
        <input
          type="color"
          class="swatch"
          aria-label="Color"
          aria-describedby="color-help"
          [value]="color() || '#2c2c2e'"
          (input)="color.set($any($event.target).value)"
        />
        <button type="button" class="btn btn-secondary" [disabled]="looking()" (click)="suggest()">
          Suggest from the cover
        </button>
        @if (color()) {
          <button type="button" class="btn btn-ghost" (click)="color.set('')">No color</button>
        }
      </div>
      @if (found().length > 1) {
        <div class="mt-3 flex gap-2" role="group" aria-label="Colors of the cover">
          @for (option of found(); track option) {
            <button
              type="button"
              class="swatch"
              [style.background]="option"
              [attr.aria-label]="option"
              [attr.aria-pressed]="option === color()"
              (click)="color.set(option)"
            ></button>
          }
        </div>
      }
      <p class="mt-2 text-xs text-fg-3" role="status">{{ said() }}</p>
      <div class="sample" [appTitleColor]="color()" aria-hidden="true">
        <span class="heavy truncate">{{ title() || 'Title' }}</span>
        <span class="play">Play</span>
      </div>
      <p id="color-help" class="mt-2 text-xs text-fg-3">
        The top of its page has this color. The words on it turn black or white, whichever is easier
        to read.
      </p>
    </fieldset>
  `,
  styles: `
    .swatch {
      inline-size: 2.75rem;
      block-size: 2.75rem;
      flex: none;
      padding: 0;
      overflow: hidden;
      border: 1px solid var(--color-line);
      border-radius: 50%;
      cursor: pointer;
      forced-color-adjust: none;
    }
    .swatch[aria-pressed='true'] {
      outline: 2px solid var(--color-fg);
      outline-offset: 2px;
    }
    .swatch::-webkit-color-swatch-wrapper {
      padding: 0;
    }
    .swatch::-webkit-color-swatch {
      border: 0;
    }
    .sample {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 1rem;
      margin-block-start: 0.75rem;
      padding: 1rem 1.25rem;
      border-radius: 0.75rem;
      background: var(--title, var(--color-sunken));
      color: var(--title-words, var(--color-fg));
      font-size: 1.5rem;
      forced-color-adjust: none;
    }
    .play {
      flex: none;
      padding: 0.5rem 1.25rem;
      border-radius: 999px;
      background: var(--title-play, var(--accent));
      color: var(--title-on-play, var(--on-accent));
      font-size: 0.875rem;
      font-weight: 700;
    }
  `,
})
export class StudioColorComponent {
  private readonly http = inject(HttpClient);
  /** `/api/workspaces/{id}/games/{id}`: its images are there. */
  readonly base = input.required<string>();
  readonly title = input('');
  readonly disabled = input(false);
  /** `#rrggbb`, empty for none. */
  readonly color = model.required<string>();
  protected readonly found = signal<string[]>([]);
  protected readonly looking = signal(false);
  protected readonly said = signal('');

  protected async suggest(): Promise<void> {
    this.looking.set(true);
    this.said.set('');
    try {
      const { items } = await firstValueFrom(
        this.http.get<StudioMediaList>(this.base() + '/media', inlineErrors())
      );
      const ready = items.filter((item) => item.image).sort((a, b) => a.position - b.position);
      const cover = (ready.find((item) => item.kind !== 'logo') ?? ready[0])?.image?.renditions;
      if (!cover) {
        this.said.set('Add a cover first.');
        return;
      }
      const picture = await firstValueFrom(
        this.http.get((cover.preview ?? cover.full).url, {
          ...inlineErrors(),
          responseType: 'blob',
        })
      );
      const colors = await colorsOf(picture);
      this.found.set(colors);
      if (colors.length) this.color.set(colors[0]);
      this.said.set(colors.length ? '' : 'The cover has no strong color. Pick one yourself.');
    } catch {
      this.said.set('The cover could not be loaded. Try again, or pick a color yourself.');
    } finally {
      this.looking.set(false);
    }
  }
}
