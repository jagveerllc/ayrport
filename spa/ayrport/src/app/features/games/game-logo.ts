import { Component, computed, input, signal } from '@angular/core';
import { MediaImage, MediaSrcDirective } from './game-media';

/** A game's uploaded logo, or its initials when it has none or the image can't be loaded. */
@Component({
  selector: 'app-game-logo',
  imports: [MediaSrcDirective],
  host: { class: 'game-logo' },
  template: `
    @if (logo(); as image) {
      @if (failedId() !== image.id) {
        <img
          [appMediaSrc]="image.renditions.full.url"
          [mediaPublic]="image.public"
          [alt]="image.altText"
          [width]="image.renditions.full.width"
          [height]="image.renditions.full.height"
          decoding="async"
          (mediaError)="failedId.set(image.id)"
        />
      } @else {
        <span role="img" [attr.aria-label]="label()">{{ initials() }}</span>
      }
    } @else {
      <span role="img" [attr.aria-label]="label()">{{ initials() }}</span>
    }
  `,
})
export class GameLogoComponent {
  readonly logo = input<MediaImage | null | undefined>(null);
  readonly title = input.required<string>();
  protected readonly failedId = signal('');
  protected readonly label = computed(() => $localize`Logo of ${this.title()}:title:`);
  protected readonly initials = computed(() =>
    this.title()
      .trim()
      .split(/\s+/)
      .slice(0, 2)
      .map((word) => word[0])
      .join('')
      .toUpperCase()
  );
}
