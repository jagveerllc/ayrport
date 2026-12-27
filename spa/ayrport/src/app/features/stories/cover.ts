import { Component, computed, input, signal } from '@angular/core';
import { type GameCard, needsNotice } from '../games/game-card';
import { MediaSrcDirective, still } from '../games/game-media';

/** A static, access-checked image. No story script, package or narration on discovery surfaces. */
@Component({
  selector: 'app-cover',
  imports: [MediaSrcDirective],
  template: `
    @if (image(); as art) {
      <img
        class="h-full w-full object-cover"
        [style.object-position]="top() ? '50% 14%' : null"
        [appMediaSrc]="((large() ? null : art.renditions.preview) ?? still(art)).url"
        [alt]="decorative() ? '' : art.altText"
        [mediaPublic]="art.public"
        [mediaOptional]="true"
        (mediaError)="failed.set(art.id)"
        [attr.loading]="eager() ? 'eager' : 'lazy'"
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
  readonly card = input.required<GameCard>();
  readonly decorative = input(true);
  readonly eager = input(false);
  readonly top = input(false);
  /** Its whole size, where it is as wide as the page. */
  readonly large = input(false);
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
