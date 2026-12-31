import {
  Component,
  ElementRef,
  computed,
  input,
  linkedSignal,
  signal,
  viewChild,
} from '@angular/core';
import { reducedMotion } from '@jagveerllc/platform/ui';
import { Icon } from '@/shared/components/icon';
import { MediaImage, MediaSrcDirective, kindLabel, still } from './work-media';

/** The pictures of a title in rows of one height, in the publisher's order. Each opens larger. */
@Component({
  selector: 'app-work-gallery',
  imports: [Icon, MediaSrcDirective],
  host: { class: 'block' },
  template: `
    @if (current(); as image) {
      <section aria-label="Pictures" i18n-aria-label>
        <div class="shots">
          @for (shot of images(); track shot.id; let i = $index) {
            <button
              type="button"
              class="shot"
              [style.--ratio]="shot.renditions.full.width / shot.renditions.full.height"
              [attr.aria-label]="shotLabel(shot)"
              (click)="open(i)"
            >
              <img
                [appMediaSrc]="stage(shot).url"
                [mediaPublic]="shot.public"
                [alt]="shot.altText"
                [attr.lang]="language()"
                [width]="stage(shot).width"
                [height]="stage(shot).height"
                loading="lazy"
                decoding="async"
              />
            </button>
          }
        </div>
        <dialog
          #viewer
          class="gallery-dialog"
          [attr.aria-label]="galleryLabel()"
          (close)="enlarged.set(false); zoomed.set(false)"
          (keydown.arrowleft)="!zoomed() && step(-1)"
          (keydown.arrowright)="!zoomed() && step(1)"
        >
          <div class="gallery-dialog-toolbar">
            <p class="text-lg font-bold" [attr.lang]="language()">{{ title() }}</p>
            <button
              type="button"
              class="btn btn-secondary ml-auto shrink-0"
              [disabled]="fullFailed()"
              [attr.aria-pressed]="zoomed()"
              (click)="zoomed.set(!zoomed())"
            >
              @if (zoomed()) {
                <ng-container i18n>Fit</ng-container>
              } @else {
                <ng-container i18n>Zoom in</ng-container>
              }
            </button>
            <button #closeButton type="button" class="round" (click)="viewer.close()" autofocus>
              <app-icon name="close" /><span class="sr-only" i18n>Close</span>
            </button>
          </div>
          @if (enlarged()) {
            <div
              class="gallery-viewport"
              [class.gallery-zoomed]="zoomed()"
              [attr.tabindex]="zoomed() ? 0 : null"
              role="group"
              [attr.aria-label]="viewLabel()"
            >
              @if (fullFailed()) {
                <div class="gallery-error">
                  <span role="status" i18n>The full image couldn't load.</span>
                  <button
                    type="button"
                    class="btn btn-secondary"
                    (click)="retryFull(closeButton)"
                    i18n
                  >
                    Retry
                  </button>
                </div>
              } @else {
                <img
                  class="gallery-dialog-image"
                  (mediaError)="fullFailed.set(true); zoomed.set(false)"
                  [appMediaSrc]="(reducedMotion() ? still(image) : image.renditions.full).url"
                  [mediaPublic]="image.public"
                  [alt]="image.altText"
                  [attr.lang]="language()"
                  [width]="image.renditions.full.width"
                  [height]="image.renditions.full.height"
                />
              }
            </div>
          }
          <div class="gallery-caption">
            <div aria-live="polite" aria-atomic="true">
              <span class="gallery-kind">{{ kindLabel(image.kind) }}</span>
              @if (image.caption) {
                <p class="text-sm text-fg-2" [attr.lang]="language()">{{ image.caption }}</p>
              }
            </div>
            @if (images().length > 1) {
              <div class="gallery-navigation">
                <button
                  type="button"
                  class="btn btn-secondary btn-icon"
                  aria-label="Previous image"
                  i18n-aria-label
                  (click)="step(-1)"
                >
                  <app-icon name="left" />
                </button>
                <span class="text-xs text-fg-3">{{ selected() + 1 }} / {{ images().length }}</span>
                <button
                  type="button"
                  class="btn btn-secondary btn-icon"
                  aria-label="Next image"
                  i18n-aria-label
                  (click)="step(1)"
                >
                  <app-icon name="right" />
                </button>
              </div>
            }
          </div>
        </dialog>
      </section>
    }
  `,
})
export class WorkGalleryComponent {
  readonly images = input<readonly MediaImage[]>([]);
  readonly title = input.required<string>();
  /** Of the title and of what is said about the pictures. */
  readonly language = input<string | null>();
  protected readonly selected = signal(0);
  protected readonly enlarged = signal(false);
  protected readonly zoomed = signal(false);
  protected readonly current = computed(() => this.images()[this.selected()] ?? this.images()[0]);
  protected readonly fullFailed = linkedSignal({ source: this.current, computation: () => false });
  protected readonly kindLabel = kindLabel;
  /** A moving drawing moves only here, where closing the picture stops it. */
  protected readonly still = still;
  protected readonly reducedMotion = reducedMotion();
  private readonly viewer = viewChild<ElementRef<HTMLDialogElement>>('viewer');

  protected readonly galleryLabel = computed(() => $localize`Pictures of ${this.title()}:title:`);
  protected readonly viewLabel = computed(() =>
    this.zoomed() ? $localize`Zoomed image. Scroll to explore.` : $localize`Full image`
  );

  protected shotLabel(image: MediaImage): string {
    return $localize`Enlarge image: ${image.caption || image.altText}:image:`;
  }

  protected stage(image: MediaImage) {
    return image.renditions.preview ?? image.renditions.full;
  }

  protected step(direction: number): void {
    this.zoomed.set(false);
    const length = this.images().length;
    if (length) this.selected.update((index) => (index + direction + length) % length);
  }

  protected retryFull(close: HTMLButtonElement): void {
    this.fullFailed.set(false);
    close.focus();
  }

  protected open(index: number): void {
    this.selected.set(index);
    this.fullFailed.set(false);
    this.enlarged.set(true);
    this.viewer()?.nativeElement.showModal();
  }
}
