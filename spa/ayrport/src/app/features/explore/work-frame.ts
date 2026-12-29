import {
  Component,
  ElementRef,
  computed,
  effect,
  input,
  linkedSignal,
  output,
  viewChild,
} from '@angular/core';
import { reducedMotion } from '@jagveerllc/platform/ui';
import { Icon } from '@/shared/components/icon';
import { TitleColor } from '@/shared/titles/title-color';
import { MediaSrcDirective } from '../games/game-media';
import { type Work, poemLines, previewOnly } from '../works/works';
import type { GameletState } from './card-frame';
import type { WorkCard } from './explore-card';
import type { GameletSound } from './gamelet-frame';
import { TrackFrame } from './track-frame';

/** A picture as the card shows it: the preview at once, and the full one over it. */
interface Picture {
  id: string;
  altText: string;
  previewUrl: string;
  fullUrl: string;
  animated?: boolean;
}

/** A poem, graphic or track as a card of the feed. The rest of it is on its own page. */
@Component({
  selector: 'app-work-frame',
  imports: [Icon, MediaSrcDirective, TitleColor, TrackFrame],
  template: `
    @if (failed()) {
      <div class="absolute inset-0 grid place-content-center gap-4 bg-surface p-4 text-center">
        <p role="status" i18n>This title couldn’t load.</p>
        <button type="button" class="btn btn-secondary mx-auto" (click)="retry.emit()" i18n>
          Try again
        </button>
      </div>
    } @else if (waiting()) {
      <span
        class="spinner absolute inset-0 m-auto"
        role="status"
        aria-label="Loading"
        i18n-aria-label
      ></span>
    } @else {
      @switch (card().kind) {
        @case ('poem') {
          <div
            class="poem"
            data-testid="poem-card"
            [appTitleColor]="visible()!.color"
            [style.--lines]="lines().length"
            [style.--longest]="longest()"
            [attr.lang]="visible()!.edition.language"
            [attr.dir]="visible()!.edition.direction"
          >
            <div>
              @for (line of lines(); track $index) {
                <p [style.--indent]="line.indent">{{ line.text }}</p>
              }
            </div>
          </div>
        }
        @case ('image') {
          <div
            #strip
            class="strip"
            data-testid="graphic-card"
            [attr.tabindex]="pictures().length > 1 ? 0 : null"
            [attr.role]="pictures().length > 1 ? 'group' : null"
            [attr.aria-label]="pictures().length > 1 ? gallery : null"
            (scroll)="scrolled()"
          >
            @for (picture of pictures(); track picture.id; let i = $index) {
              <img
                [mediaPublic]="forEveryone()"
                [appMediaSrc]="near(i) ? url(picture) : null"
                [alt]="picture.altText"
                [attr.aria-hidden]="i === index() ? null : true"
              />
            }
          </div>
          @if (pictures().length > 1) {
            <div class="steps">
              <button
                type="button"
                aria-label="Previous graphic"
                i18n-aria-label
                [disabled]="index() === 0"
                (click)="step(-1)"
              >
                <app-icon name="left" />
              </button>
              <span aria-live="polite" aria-atomic="true"
                >{{ index() + 1 }} / {{ pictures().length }}</span
              >
              <button
                type="button"
                aria-label="Next graphic"
                i18n-aria-label
                [disabled]="index() === pictures().length - 1"
                (click)="step(1)"
              >
                <app-icon name="right" />
              </button>
            </div>
          }
        }
        @case ('track') {
          <app-track-frame
            [appTitleColor]="visible()!.color"
            [work]="visible()!"
            [cover]="pictures()[0]"
            [forEveryone]="forEveryone()"
            [paused]="paused()"
            [muted]="muted()"
            (stateChange)="stateChange.emit($event)"
            (soundChange)="soundChange.emit($event)"
            (pauseRequest)="pauseRequest.emit()"
          />
        }
      }
    }
  `,
  styleUrl: './work-frame.css',
})
export class WorkFrame {
  readonly card = input.required<WorkCard>();
  /** Undefined while it loads, null when it couldn't be. */
  readonly work = input.required<Work | null | undefined>();
  protected readonly visible = computed(() => {
    const work = this.work();
    return work ? previewOnly(work, this.card().purchase ?? work.purchase) : work;
  });
  readonly paused = input(false);
  readonly muted = input(false);
  /** Without it the pictures stay at their preview's size, to spare the connection. */
  readonly sharp = input(true);
  readonly stateChange = output<GameletState>();
  readonly soundChange = output<GameletSound>();
  readonly pauseRequest = output<void>();
  readonly retry = output<void>();

  private readonly reducedMotion = reducedMotion();
  private readonly gameId = computed(() => this.card().gameId);
  private readonly strip = viewChild<ElementRef<HTMLElement>>('strip');
  private readonly track = viewChild(TrackFrame);
  protected readonly forEveryone = computed(
    () => this.card().forEveryone ?? this.card().cover?.public ?? false
  );
  protected readonly gallery = $localize`Gallery`;

  /** The cover first, which the card can show before it knows the others. */
  protected readonly pictures = computed<Picture[]>(() => {
    const work = this.visible();
    if (work) {
      const cover = work.images[work.edition.coverIndex];
      return cover ? [cover, ...work.images.filter((image) => image !== cover)] : [];
    }
    const cover = this.card().cover;
    if (!cover) return [];
    const { full, preview = full } = cover.renditions;
    return [{ ...cover, previewUrl: preview.url, fullUrl: full.url, animated: full.animated }];
  });
  protected readonly lines = computed(() =>
    poemLines(this.visible()?.edition.text ?? this.visible()?.edition.excerpt ?? '')
  );
  protected readonly longest = computed(() =>
    Math.max(12, ...this.lines().map(({ text }) => text.length))
  );
  protected readonly index = linkedSignal<string, number>({
    source: this.gameId,
    computation: () => 0,
  });
  /** A graphic doesn't need more than its cover. */
  private readonly enough = computed(
    () => this.card().kind === 'image' && this.pictures().length > 0
  );
  protected readonly failed = computed(() => this.visible() === null && !this.enough());
  protected readonly waiting = computed(() => this.visible() === undefined && !this.enough());

  constructor() {
    effect(() => {
      this.gameId();
      const strip = this.strip()?.nativeElement;
      if (strip) strip.scrollLeft = 0;
    });
    effect(() => {
      if (this.failed()) this.stateChange.emit('error');
      else if (this.waiting()) this.stateChange.emit('loading');
      // A track says how it is getting on itself.
      else if (this.card().kind !== 'track') this.stateChange.emit('started');
    });
  }

  protected near(index: number): boolean {
    return Math.abs(index - this.index()) <= 1;
  }

  protected url(picture: Picture): string {
    const full = picture.animated ? !this.paused() : this.sharp();
    return full ? picture.fullUrl : picture.previewUrl;
  }

  protected scrolled(): void {
    const strip = this.strip()!.nativeElement;
    this.index.set(Math.round(strip.scrollLeft / (strip.clientWidth || 1)));
  }

  protected step(by: 1 | -1): void {
    const strip = this.strip()!.nativeElement;
    strip.scrollTo({
      left: (this.index() + by) * strip.clientWidth,
      behavior: this.reducedMotion() ? 'auto' : 'smooth',
    });
  }

  restart(): void {
    this.track()?.restart();
  }

  focus(): void {
    this.strip()?.nativeElement.focus({ preventScroll: true });
  }
}
