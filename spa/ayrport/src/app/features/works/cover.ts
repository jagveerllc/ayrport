import { Component, computed, input, signal } from '@angular/core';
import { type WorkView, needsNotice } from '../works/work-view';
import { MediaSrcDirective, still } from '../works/work-media';

/** The square picture of a title in a list, whose name stands below it. */
@Component({
  selector: 'app-cover',
  imports: [MediaSrcDirective],
  template: `
    @if (image(); as art) {
      <img
        class="h-full w-full object-cover"
        [appMediaSrc]="(art.renditions.tile ?? art.renditions.preview ?? still(art)).url"
        alt=""
        [mediaPublic]="art.public"
        [mediaOptional]="true"
        (mediaError)="failed.set(art.id)"
        mediaNear
      />
    } @else {
      <span
        aria-hidden="true"
        class="grid h-full place-items-center text-5xl font-black tracking-tight"
        >{{ initials() }}</span
      >
    }
  `,
  styles: `
    :host {
      display: block;
      overflow: hidden;
      background: var(--color-surface-2);
    }
  `,
})
export class CoverComponent {
  readonly card = input.required<WorkView>();
  protected readonly still = still;
  readonly failed = signal('');
  readonly image = computed(() => {
    const card = this.card();
    if (needsNotice(card)) return null;
    const art = card.media?.gallery?.[0] ?? card.media?.logo;
    return art && this.failed() !== art.id ? art : null;
  });
  readonly initials = computed(() =>
    this.card()
      .title.trim()
      .split(/\s+/)
      .slice(0, 2)
      .map((w) => w[0])
      .join('')
      .toUpperCase()
  );
}
