import { HttpClient, HttpErrorResponse, HttpEventType } from '@angular/common/http';
import { DOCUMENT, Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute } from '@angular/router';
import { skip, takeUntil } from 'rxjs';
import { UPLOAD_HTTP, errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { LoadErrorComponent } from '@jagveerllc/platform/ui';

/** A file that a work from a chat still needs, and what became of it on this page. */
interface WorkFile {
  kind: 'picture' | 'recording' | 'build';
  /** What a picture of a title's listing is for. */
  role?: 'logo' | 'illustration' | 'screenshot' | null;
  /** What the assistant says the picture shows. */
  description: string | null;
  received: boolean;
}

interface PendingWork {
  title: string;
  kind: string;
  /** Pictures for the listing of a title, not a draft of it. */
  artwork?: boolean;
  files: WorkFile[];
}

interface FileKind {
  name: string;
  types: string;
  accept: string;
}

const PHOTOS = 'image/png,image/jpeg,image/webp';
const DRAWINGS = {
  types: $localize`PNG, JPEG, WebP or SVG, up to 16 MiB.`,
  accept: PHOTOS + ',image/svg+xml,.svg',
};

const KINDS: Record<WorkFile['kind'] | 'graphic' | NonNullable<WorkFile['role']>, FileKind> = {
  picture: {
    name: $localize`Picture`,
    types: $localize`PNG, JPEG or WebP, up to 16 MiB.`,
    accept: PHOTOS,
  },
  graphic: { name: $localize`Picture`, ...DRAWINGS },
  logo: {
    name: $localize`Logo`,
    types: $localize`PNG, JPEG or WebP, up to 16 MiB. The middle is cut to a square.`,
    accept: PHOTOS,
  },
  illustration: { name: $localize`Illustration`, ...DRAWINGS },
  screenshot: { name: $localize`Screenshot`, ...DRAWINGS },
  recording: {
    name: $localize`Recording`,
    types: $localize`MP3 or WAV, up to 15 minutes and 96 MiB.`,
    accept: '.mp3,.wav,audio/mpeg,audio/wav',
  },
  build: {
    name: $localize`Build`,
    types: $localize`A ZIP with index.html at the top, up to 256 MiB.`,
    accept: '.zip,application/zip',
  },
};

/**
 * `/send#ayrport_send_…`: where a person adds the files that their chatbot couldn't hand over. The link in the fragment,
 * which never reaches a server's log, is all it needs. It opens one private draft for an hour, and nothing else.
 */
@Component({
  selector: 'app-send-page',
  imports: [LoadErrorComponent],
  template: `
    <div class="page">
      <div class="page-narrow">
        <div class="page-header">
          <div>
            <h1 class="page-title" i18n>Add your files</h1>
            @if (work(); as work) {
              <p class="page-subtitle">
                <bdi>{{ work.title }}</bdi>
              </p>
              @if (work.artwork) {
                <p i18n>Everyone who can open this title sees its pictures.</p>
              } @else {
                <p i18n>Only your workspace sees this draft until you publish it.</p>
              }
            }
          </div>
        </div>
        @if (ended()) {
          <div class="panel empty-state" data-testid="send-ended">
            <p class="empty-title" i18n>This link has ended</p>
            <p class="empty-text" i18n>
              A link works for an hour. Go back to your chat and ask for a new one.
            </p>
          </div>
        } @else if (error(); as message) {
          <app-load-error [message]="message" (retry)="load()" />
        } @else if (work(); as work) {
          <ul class="space-y-4">
            @for (file of work.files; track $index) {
              @let kind = kindOf(file, work);
              @let sending = progress()[$index];
              <li
                class="card"
                [class.border-accent-fg]="over() === $index"
                (dragover)="$event.preventDefault(); over.set($index)"
                (dragleave)="over.set(null)"
                (drop)="drop($event, $index)"
              >
                @if (file.role && file.description) {
                  <p class="text-sm text-fg-3">{{ kind.name }}</p>
                }
                <label class="block font-medium text-fg" [for]="'file-' + $index" dir="auto">{{
                  file.description || kind.name
                }}</label>
                @if (file.received) {
                  <p class="mt-2 text-sm text-success-fg" role="status" i18n>Arrived</p>
                } @else {
                  <p class="mt-1 text-sm text-fg-3" [id]="'types-' + $index">{{ kind.types }}</p>
                  <input
                    type="file"
                    [id]="'file-' + $index"
                    [accept]="kind.accept"
                    [attr.aria-describedby]="'types-' + $index"
                    [disabled]="sending !== undefined"
                    (change)="choose($event, $index)"
                    class="mt-3 block w-full text-sm text-fg-2 file:mr-4 file:rounded-full file:border-0 file:bg-surface-2 file:px-4 file:py-2 file:text-fg"
                  />
                  @if (sending !== undefined) {
                    <progress
                      class="mt-3 w-full accent-[var(--color-accent)]"
                      max="100"
                      aria-label="Sending"
                      i18n-aria-label
                      [value]="sending"
                    ></progress>
                  }
                  @if (problems()[$index]; as problem) {
                    <p class="mt-3 text-sm text-danger-fg" role="alert">{{ problem }}</p>
                  }
                }
              </li>
            }
          </ul>
          @if (done()) {
            <div class="notice notice-success mt-6" role="status" data-testid="send-done">
              <p class="font-medium" i18n>Everything has arrived.</p>
              @if (work.artwork) {
                <p class="mt-1 text-sm" i18n>
                  The pictures appear on the title once they have been checked.
                </p>
              } @else {
                <p class="mt-1 text-sm" i18n>Return to your chat and ask for a preview.</p>
              }
            </div>
          }
        } @else {
          <div class="flex justify-center py-12" role="status">
            <div class="spinner text-accent-fg" aria-hidden="true"></div>
            <span class="sr-only" i18n>Loading…</span>
          </div>
        }
      </div>
    </div>
  `,
})
export class SendPage {
  private readonly document = inject(DOCUMENT);
  private readonly http = inject(HttpClient);
  private readonly uploads = inject(UPLOAD_HTTP);
  private readonly destroyed = inject(DestroyRef);
  private readonly link = inject(ActivatedRoute).fragment;
  private headers: Record<string, string> = {};

  protected readonly work = signal<PendingWork | null>(null);
  protected readonly ended = signal(false);
  protected readonly error = signal('');
  /** The slot that a dragged file is over. */
  protected readonly over = signal<number | null>(null);
  /** By slot: how much was sent, in percent, and why it wasn't taken. */
  protected readonly progress = signal<Record<number, number | undefined>>({});
  protected readonly problems = signal<Record<number, string>>({});
  protected readonly done = computed(() => this.work()?.files.every((file) => file.received));

  constructor() {
    // Another link opened in the same tab changes only the fragment.
    this.link.pipe(takeUntilDestroyed()).subscribe((link) => {
      const view = this.document.defaultView;
      if (view && link?.startsWith('ayrport_send_') && view.location.hash === '#' + link)
        view.history.replaceState(
          view.history.state,
          '',
          view.location.pathname + view.location.search
        );
      this.headers = { 'X-Upload-Link': link ?? '' };
      this.work.set(null);
      this.ended.set(false);
      this.progress.set({});
      this.problems.set({});
      this.load();
    });
  }

  protected load(): void {
    this.error.set('');
    this.http
      .get<PendingWork>('/api/upload-links', { ...inlineErrors(), headers: this.headers })
      .pipe(takeUntil(this.link.pipe(skip(1))), takeUntilDestroyed(this.destroyed))
      .subscribe({
        next: (work) => this.work.set(work),
        error: (error) => this.fail(error, () => this.error.set(errorMessage(error))),
      });
  }

  protected kindOf(file: WorkFile, work: PendingWork): FileKind {
    const graphic = file.kind === 'picture' && work.kind === 'image';
    return KINDS[file.role ?? (graphic ? 'graphic' : file.kind)];
  }

  protected choose(event: Event, index: number): void {
    const input = event.target as HTMLInputElement;
    this.send(input.files?.[0], index);
    input.value = '';
  }

  protected drop(event: DragEvent, index: number): void {
    event.preventDefault();
    this.over.set(null);
    if (!this.work()?.files[index].received && this.progress()[index] === undefined)
      this.send(event.dataTransfer?.files[0], index);
  }

  private send(file: File | undefined, index: number): void {
    if (!file) return;
    const progress = (value?: number) =>
      this.progress.update((all) => ({ ...all, [index]: value }));
    const problem = (text: string) => this.problems.update((all) => ({ ...all, [index]: text }));
    progress(0);
    problem('');
    this.uploads
      .post<PendingWork>(`/api/upload-links/files/${index}`, file, {
        ...inlineErrors(),
        headers: { ...this.headers, 'Content-Type': 'application/octet-stream' },
        observe: 'events',
        reportProgress: true,
      })
      .pipe(takeUntil(this.link.pipe(skip(1))), takeUntilDestroyed(this.destroyed))
      .subscribe({
        next: (event) => {
          if (event.type === HttpEventType.UploadProgress && event.total)
            progress(Math.round((100 * event.loaded) / event.total));
          else if (event.type === HttpEventType.Response) {
            progress(undefined);
            // Two files can be on their way at once, so an answer may not know of the other yet.
            this.work.update(
              (work) =>
                work && {
                  ...work,
                  files: work.files.map((slot, i) =>
                    i === index ? { ...slot, received: true } : slot
                  ),
                }
            );
          }
        },
        error: (error) => {
          progress(undefined);
          this.fail(error, () => problem(errorMessage(error)));
        },
      });
  }

  private fail(error: unknown, otherwise: () => void): void {
    if (error instanceof HttpErrorResponse && error.status === 404) this.ended.set(true);
    else otherwise();
  }
}
