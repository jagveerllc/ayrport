import { Component, computed, inject, input, linkedSignal } from '@angular/core';
import { Instance } from '@/core/instance';
import { ArtImage } from '@/features/works/works';
import { nearScreen } from '@/shared/utils/near-screen';

/**
 * A picture of a collection or of a title inside. What everyone may see is a plain image, which the browser keeps and
 * loads once it is near the screen. The rest needs the person's sign-in, such as a title that only they can open in a list for all.
 */
@Component({
  selector: 'app-collection-image',
  imports: [ArtImage],
  template: `
    @if (plain()) {
      <img
        [attr.src]="near() ? url() : null"
        [alt]="alt()"
        decoding="async"
        (error)="refused.set(true)"
      />
    } @else {
      <app-art-image [url]="url()" [alt]="alt()" />
    }
  `,
  styles: `
    :host {
      display: block;
      overflow: hidden;
    }
    :host > * {
      display: block;
      width: 100%;
      height: 100%;
      object-fit: cover;
    }
  `,
})
export class CollectionImage {
  private readonly publicAccess = inject(Instance).publicAccess;
  readonly url = input.required<string>();
  readonly alt = input('');
  /** The collection is for everyone. */
  readonly open = input(false);
  protected readonly near = nearScreen();
  protected readonly refused = linkedSignal<string, boolean>({
    source: this.url,
    computation: () => false,
  });
  protected readonly plain = computed(
    () => this.url().startsWith('blob:') || (this.open() && this.publicAccess && !this.refused())
  );
}
