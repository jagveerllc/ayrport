import { HttpClient } from '@angular/common/http';
import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { Dialog } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import type { PreviewMode } from '@/features/explore/explore-card';
import { PreviewFrameComponent, type PreviewState } from '@/features/explore/preview-frame';
import { formatDuration } from '@/shared/utils/duration';
import { WorkPaused } from '@/features/works/work-paused';

interface StudioPreview {
  /** Its id in the work's file. */
  preview: string;
  mode: PreviewMode;
  title: string;
  objective?: string | null;
  seconds: number;
  /** Whether Explore and the title's page have it, once the title is public. */
  shown: boolean;
}

/** The previews of the chosen version. They come from its file; here they are tried, and turned off or on for Explore. */
@Component({
  selector: 'app-studio-previews',
  imports: [Dialog, PreviewFrameComponent, RouterLink, WorkPaused],
  template: `
    <section class="card" data-testid="studio-previews">
      <h2 class="section-title">Explore previews</h2>
      <p class="mt-1 text-sm text-fg-2">
        Short ways into your work: a challenge, or an excerpt to read, watch or hear. They come from
        <code>previews</code> in this version’s <code>ayr.json</code>. Explore shows them as soon as
        the version is live and the title is public.
      </p>
      @if (error()) {
        <p class="mt-3 text-sm text-danger-fg" role="alert">{{ error() }}</p>
      }
      @if (previews(); as list) {
        <ul class="mt-4 divide-y divide-line border-t border-line">
          @for (item of list; track item.preview) {
            <li class="flex flex-wrap items-center gap-3 py-3">
              <div class="min-w-0 flex-1 basis-56 wrap-anywhere">
                <p class="font-medium" dir="auto">{{ item.title }}</p>
                @if (item.objective) {
                  <p class="text-sm text-fg-2" dir="auto">{{ item.objective }}</p>
                }
                <p class="text-xs text-fg-2">
                  {{ item.mode === 'challenge' ? 'Challenge' : 'Excerpt' }} ·
                  {{ time(item.seconds) }} · <code>{{ item.preview }}</code>
                </p>
              </div>
              @if (canEdit()) {
                <label class="flex min-h-11 items-center gap-2 text-sm">
                  <input
                    type="checkbox"
                    [checked]="item.shown"
                    [disabled]="saving() === item.preview"
                    (change)="show(item, $any($event.target).checked)"
                  />
                  <span
                    >Show <span class="sr-only">{{ item.title }}</span> in Explore</span
                  >
                </label>
                <button
                  type="button"
                  class="btn btn-secondary min-h-11"
                  aria-haspopup="dialog"
                  (click)="play(item)"
                >
                  Try it <span class="sr-only">: {{ item.title }}</span>
                </button>
              }
              @if (inExplore() && item.shown) {
                <a
                  class="btn btn-ghost min-h-11"
                  routerLink="/explore"
                  [queryParams]="{ work: workId(), preview: item.preview }"
                  >Open in Explore <span class="sr-only">: {{ item.title }}</span></a
                >
              }
            </li>
          } @empty {
            <li class="py-3 text-sm text-fg-2">This version has none.</li>
          }
        </ul>
      } @else if (!error()) {
        <p role="status" class="mt-4 text-sm text-fg-2">Loading previews…</p>
      }
    </section>

    @if (playing(); as item) {
      <app-dialog
        [heading]="item.title"
        detail="Private preview · Nobody counts it, and a win isn’t saved"
        (closed)="playing.set(null)"
      >
        <div class="dialog-body min-h-0 overscroll-contain">
          <div
            class="relative mx-auto aspect-[9/16] w-full max-w-[min(35dvh,22rem)] overflow-hidden rounded-xl bg-black"
          >
            <app-preview-frame
              #frame
              [workId]="workId()"
              [preview]="item.preview"
              [title]="item.title"
              [workTitle]="workTitle()"
              [test]="true"
              [release]="release()"
              [paused]="paused()"
              [muted]="muted()"
              (stateChange)="state.set($event)"
              (left)="paused.set(true)"
            />
            @if (paused()) {
              <app-work-paused (resumed)="paused.set(false); frame.focus()" />
            }
          </div>
          @if (item.objective) {
            <p class="mt-3 text-center text-sm text-fg-2" dir="auto">{{ item.objective }}</p>
          }
        </div>
        <footer class="flex flex-wrap justify-center gap-2 border-t border-line p-3">
          <button
            type="button"
            class="btn btn-secondary min-h-11 px-3"
            [disabled]="state() !== 'ready' && !paused()"
            (click)="paused.set(!paused())"
          >
            {{ paused() ? 'Resume' : 'Pause' }}
          </button>
          <button
            type="button"
            class="btn btn-secondary min-h-11 px-3"
            (click)="muted.set(!muted())"
          >
            {{ muted() ? 'Unmute' : 'Mute' }}
          </button>
          <button
            type="button"
            class="btn btn-secondary min-h-11 px-3"
            [disabled]="state() === 'loading'"
            (click)="paused.set(false); frame.restart()"
          >
            Replay
          </button>
        </footer>
      </app-dialog>
    }
  `,
})
export class StudioPreviewsComponent {
  /** The title's address in the workspace's API. */
  readonly base = input.required<string>();
  readonly workId = input.required<string>();
  readonly workTitle = input.required<string>();
  /** The chosen version, live or not: another one has other previews. */
  readonly release = input.required<string>();
  readonly canEdit = input.required<boolean>();
  /** Explore has this version's previews now. */
  readonly inExplore = input.required<boolean>();

  private readonly http = inject(HttpClient);
  private readonly url = (preview = '') =>
    `${this.base()}/previews${preview && '/' + encodeURIComponent(preview)}?release=${this.release()}`;
  protected readonly previews = signal<StudioPreview[] | null>(null);
  protected readonly error = signal('');
  protected readonly saving = signal<string | null>(null);
  protected readonly playing = signal<StudioPreview | null>(null);
  protected readonly paused = signal(false);
  protected readonly muted = signal(true);
  protected readonly state = signal<PreviewState>('loading');
  protected readonly time = (seconds: number) => formatDuration(seconds, 'second');

  constructor() {
    effect((cleanup) => {
      const url = this.url();
      untracked(() => {
        this.previews.set(null);
        this.error.set('');
      });
      const request = this.http.get<StudioPreview[]>(url, inlineErrors()).subscribe({
        next: (previews) => this.previews.set(previews),
        error: (error) => this.error.set(errorMessage(error)),
      });
      cleanup(() => request.unsubscribe());
    });
  }

  protected play(item: StudioPreview): void {
    this.paused.set(false);
    this.state.set('loading');
    this.playing.set(item);
  }

  protected async show({ preview }: StudioPreview, shown: boolean): Promise<void> {
    this.saving.set(preview);
    this.error.set('');
    const mark = (value: boolean) =>
      this.previews.update(
        (list) =>
          list?.map((one) => (one.preview === preview ? { ...one, shown: value } : one)) ?? null
      );
    mark(shown);
    try {
      await firstValueFrom(this.http.put(this.url(preview), { shown }, inlineErrors()));
    } catch (error) {
      mark(!shown);
      this.error.set(errorMessage(error));
    } finally {
      this.saving.set(null);
    }
  }
}
