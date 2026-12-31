import {
  Component,
  DOCUMENT,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
  untracked,
} from '@angular/core';
import { MediaSrcDirective } from './work-media';
import type { WorkView } from './work-view';

/** When the page says that a first time takes a while, and when a person may look whether the work is there anyway. */
const PATIENCE_MS = 5_000;
const LATE_MS = 30_000;

/** What lies over a work until it says that it is ready: its picture, its name and how much of it has loaded. */
@Component({
  selector: 'app-player-cover',
  imports: [MediaSrcDirective],
  host: { class: 'contents' },
  template: `
    @if (covering()) {
      <div class="player-splash absolute z-10" (mousedown)="$event.preventDefault()">
        @if (picture(); as art) {
          <img
            #artwork
            class="player-picture"
            data-testid="work-illustration"
            [class.opacity-0]="!drawn()"
            [appMediaSrc]="(art.renditions.preview ?? art.renditions.full).url"
            [mediaPublic]="art.public"
            [mediaOptional]="true"
            alt=""
            draggable="false"
            decoding="async"
            (load)="drawn.set(!!artwork.src)"
          />
        }
        <div class="player-starting" role="status" data-testid="work-starting">
          @if (work(); as work) {
            <strong class="heavy"
              ><bdi [attr.lang]="work.language">{{ work.title }}</bdi></strong
            >
          }
          <span class="inline-flex items-center gap-2 font-semibold">
            <span class="spinner spinner-sm motion-reduce:animate-none" aria-hidden="true"></span>
            <ng-container i18n>Opening…</ng-container>
          </span>
          @if (turn()) {
            <p class="basis-full" i18n>It is made for a wide screen. Turn your phone.</p>
          } @else if (slow()) {
            <p class="basis-full" i18n>The first time can take a while.</p>
          }
          @if (progress() !== null) {
            <div
              class="player-progress"
              role="progressbar"
              aria-label="Loading the artifact"
              i18n-aria-label
              aria-valuemin="0"
              aria-valuemax="100"
              [attr.aria-valuenow]="percent()"
              data-testid="work-progress"
            >
              <div [style.width.%]="percent()"></div>
            </div>
          }
        </div>
        @if (late()) {
          <button
            class="player-show-work btn btn-secondary"
            type="button"
            data-testid="show-work"
            (click)="uncovered.emit()"
            i18n
          >
            Show artifact
          </button>
        }
      </div>
    }
  `,
})
export class PlayerCover {
  private readonly view = inject(DOCUMENT).defaultView!;
  readonly work = input<WorkView | null>(null);
  readonly covering = input(false);
  /** How much of the work has loaded, from 0 to 1. Null when it hasn't said. */
  readonly progress = input<number | null>(null);
  /** The person looks at the work, although it never said that it is ready. */
  readonly uncovered = output();

  protected readonly percent = computed(() => Math.round((this.progress() ?? 0) * 100));
  protected readonly picture = computed(() => {
    const gallery = this.work()?.media?.gallery;
    return gallery?.find(({ kind }) => kind === 'illustration') ?? gallery?.[0];
  });
  protected readonly drawn = signal(false);
  protected readonly slow = signal(false);
  protected readonly late = signal(false);
  protected readonly turn = computed(
    () =>
      this.work()?.layout === 'wide' &&
      !!this.view.matchMedia?.('(orientation: portrait) and (max-width: 40rem)').matches
  );

  constructor() {
    const after = (time: number, state: ReturnType<typeof signal<boolean>>) => {
      const timer = setTimeout(() => state.set(true), time);
      return () => {
        clearTimeout(timer);
        untracked(() => state.set(false));
      };
    };
    effect((onCleanup) => {
      if (this.covering()) onCleanup(after(PATIENCE_MS, this.slow));
    });
    // A work that still loads says so.
    effect((onCleanup) => {
      this.progress();
      if (this.covering()) onCleanup(after(LATE_MS, this.late));
    });
  }
}
