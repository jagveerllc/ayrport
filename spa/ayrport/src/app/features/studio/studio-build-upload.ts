import { HttpClient, HttpErrorResponse, HttpEventType, HttpResponse } from '@angular/common/http';
import {
  DOCUMENT,
  Component,
  DestroyRef,
  ElementRef,
  OnDestroy,
  OnInit,
  computed,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { Router } from '@angular/router';
import { AuthService } from '@jagveerllc/platform/auth';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { filter, firstValueFrom, tap } from 'rxjs';
import { UPLOAD_HTTP, errorMessage, inlineErrors, problemCode } from '@jagveerllc/platform/http';
import { Instance } from '@/core/instance';
import { formatSize } from '@/shared/utils/format-size';
import { poll } from '@/shared/utils/poll';
import { StudioStart, zipProblem } from './studio-start';
import { packageGuideUrl } from './package-guide';
import { MAX_RELEASE_VERSION } from './studio-release-details';

export type UploadStatus = 'Pending' | 'Processing' | 'Ready' | 'Failed';

export interface GameUpload {
  id: string;
  gameId: string;
  status: UploadStatus;
  archiveBytes: number;
  releaseId: string | null;
  errorCode: string | null;
  /** Why it failed and what to change. */
  detail: string | null;
}

/**
 * The studio's browser build card: choose a ZIP, upload it, follow its processing, and show why it was refused.
 * A validated upload is announced through `validated`; the page rereads the game
 * and its releases. An upload still processing when the page closes is picked up again from session storage.
 */
@Component({
  selector: 'app-studio-build-upload',
  template: `
    <div class="card" data-testid="build-upload">
      <h2 class="section-title">{{ make() ? 'Save a version' : 'Upload a version' }}</h2>
      @if (make()) {
        <p class="mt-2 text-sm text-fg-2">
          @if (story()) {
            This keeps the story in your workspace, with its pictures and sounds. Only editors see a
            version until you publish it.
          } @else {
            This uploads a playable ZIP and keeps a private copy of the project for this version.
            Review it before publishing.
          }
        </p>
      } @else {
        <p class="mt-2 text-sm text-fg-2">
          @if (story()) {
            Upload the ZIP the Story tools made, or a custom web story with
            <code>index.html</code> at the top. Include all artwork and scripts. To offer Explore
            excerpts, declare them in <code>ayrport-game.json</code> with their destinations.
          } @else {
            ZIP your game’s web export: <code>index.html</code> at the top of the ZIP, or inside a
            single folder that holds everything, with all its scripts and assets. No manifest is
            needed.
          }
        </p>
        <p class="mt-2 text-xs text-fg-3">
          Use a self-contained, single-threaded web build with uncompressed asset files. External
          services are unavailable. Preview each version before you publish it.
          @if (guideUrl(); as guide) {
            <a
              class="font-medium text-accent-fg underline"
              [href]="guide"
              target="_blank"
              rel="noopener"
              >Packaging guide</a
            >
          }
        </p>
      }
      @if (!available()) {
        <p class="mt-5 text-sm text-fg-2">This Ayrport takes no uploads right now.</p>
      } @else {
        @if (!make()) {
          <label for="game-zip" class="mt-6 block text-sm font-medium text-fg"
            >Web {{ story() ? 'story' : 'game' }} ZIP</label
          >
          <input
            #zip
            id="game-zip"
            type="file"
            accept=".zip,application/zip"
            (change)="chooseFile($event)"
            class="mt-2 block w-full text-sm text-fg-2 file:mr-4 file:rounded-full file:border-0 file:bg-surface-2 file:px-4 file:py-2 file:text-fg"
          />
          @if (selectedFile(); as file) {
            <p class="mt-2 text-xs text-fg-3">{{ file.name }} · {{ size(file.size) }}</p>
          }
        }
        <label for="build-version" class="mt-4 block text-sm font-medium text-fg"
          >Version number <span class="font-normal text-fg-3">(optional)</span></label
        >
        <input
          id="build-version"
          class="input mt-2 max-w-xs"
          autocomplete="off"
          placeholder="1.2.0"
          [maxLength]="maxVersion"
          [value]="version()"
          (input)="version.set($any($event.target).value)"
        />
        @if (uploading()) {
          <div class="mt-5">
            <div class="flex justify-between text-sm text-fg-2">
              <span>Uploading</span><span>{{ uploadProgress() }}%</span>
            </div>
            <progress
              class="mt-2 w-full accent-[var(--color-accent)]"
              max="100"
              [value]="uploadProgress()"
            ></progress>
          </div>
        }
        @if (upload(); as current) {
          @if (current.status !== 'Failed') {
            <p class="mt-4 text-sm text-fg-2" role="status">
              {{ current.status === 'Ready' ? 'Your version is ready.' : 'Checking your version…' }}
            </p>
          }
          @if ((current.status === 'Pending' || current.status === 'Processing') && !processing()) {
            <button
              type="button"
              class="mt-2 text-sm font-medium text-accent-fg"
              (click)="resume()"
            >
              Check again
            </button>
          }
        }
        @if (refused(); as failed) {
          <div class="notice notice-danger mt-5" role="alert" data-testid="upload-problem">
            <p class="font-medium">This version wasn’t accepted.</p>
            <p class="mt-1 text-sm">{{ failed.detail }}</p>
            @if (failed.guide; as guide) {
              <a
                class="mt-2 inline-block text-sm font-medium underline"
                [href]="guide"
                target="_blank"
                rel="noopener"
                >How to package a {{ story() ? 'story' : 'game' }}</a
              >
            }
          </div>
        }
        @if (error()) {
          <p class="mt-4 text-sm text-danger-fg" role="alert">{{ error() }}</p>
        }
        <button
          type="button"
          class="btn btn-primary mt-5"
          (click)="uploadBuild()"
          [disabled]="!(make() || selectedFile()) || uploading() || processing() || !canPublish()"
        >
          {{
            uploading()
              ? 'Uploading…'
              : processing()
                ? 'Checking…'
                : make()
                  ? 'Save version'
                  : 'Upload version'
          }}
        </button>
      }
    </div>
  `,
})
export class StudioBuildUploadComponent implements OnInit, OnDestroy {
  /** The game's studio route, `/api/workspaces/{workspaceId}/games/{gameId}`. */
  readonly story = input(false);
  readonly base = input.required<string>();
  /** The session storage key of an upload still being processed, to pick it up again. */
  readonly resumeKey = input.required<string>();
  /** Makes the ZIP. Without it, people choose one of their own. */
  readonly make = input<() => Promise<File>>();
  /** A kit build is tied to one saved draft. Never attach these headers to an external ZIP. */
  readonly conditions = input<(file: File) => Record<string, string>>();
  /** The workspace may publish now. */
  readonly canPublish = input(false);
  /** Storage and processing can take uploads (the `publishing` feature). */
  readonly available = input(true);
  /** An upload was validated: its release exists (and may be active). */
  readonly validated = output<GameUpload>();
  /** Bind each generated ZIP to its own upload, including when another upload is resumed. */
  readonly accepted = output<{ id: string; file: File }>();
  /** The server rejected the draft conditions attached to this ZIP. */
  readonly draftConflict = output<File>();

  private readonly http = inject(HttpClient);
  private readonly uploads = inject(UPLOAD_HTTP);
  private readonly document = inject(DOCUMENT);
  private readonly destroyRef = inject(DestroyRef);
  private readonly docs = inject(Instance).docs;

  hasEdits(): boolean {
    return !!(this.selectedFile() || this.version());
  }

  protected readonly selectedFile = signal<File | null>(null);
  private readonly zip = viewChild<ElementRef<HTMLInputElement>>('zip');
  /** The new release's version label, sent as `?version=`. */
  protected readonly version = signal('');
  protected readonly size = formatSize;
  protected readonly maxVersion = MAX_RELEASE_VERSION;
  protected readonly uploading = signal(false);
  protected readonly uploadProgress = signal(0);
  protected readonly processing = signal(false);
  protected readonly upload = signal<GameUpload | null>(null);
  protected readonly error = signal('');
  protected readonly guideUrl = computed(() => packageGuideUrl(this.docs));
  /** Why the last upload was refused, with the guide's section about it. */
  protected readonly refused = computed(() => {
    const upload = this.upload();
    if (upload?.status !== 'Failed') return null;
    return { detail: upload.detail, guide: packageGuideUrl(this.docs, upload.errorCode) };
  });
  private destroyed = false;

  private readonly router = inject(Router);
  private readonly auth = inject(AuthService);

  ngOnInit(): void {
    const info = this.router.lastSuccessfulNavigation()?.extras.info;
    if (!this.make() && info instanceof StudioStart) {
      const file = info.takeZip(this.auth.userId(), this.base());
      if (file) this.selectFile(file);
    }
    try {
      const pendingId = this.document.defaultView?.sessionStorage.getItem(this.resumeKey());
      if (pendingId && /^[0-9a-f-]{36}$/i.test(pendingId)) void this.follow(pendingId);
    } catch {
      // Storage is a convenience; releases are always read from the API.
    }
  }

  ngOnDestroy(): void {
    this.destroyed = true;
  }

  private uploadUrl(): string {
    const version = this.version().trim();
    return `${this.base()}/uploads` + (version ? `?version=${encodeURIComponent(version)}` : '');
  }

  protected chooseFile(event: Event): void {
    this.selectFile((event.target as HTMLInputElement).files?.[0] ?? null);
  }

  private selectFile(file: File | null): void {
    const problem = file && zipProblem(file);
    this.error.set(problem || '');
    this.selectedFile.set(problem ? null : file);
  }

  protected async uploadBuild(): Promise<void> {
    const make = this.make();
    if (!(make || this.selectedFile()) || !this.canPublish()) return;
    if (this.uploading() || this.processing()) return;
    this.uploading.set(true);
    this.uploadProgress.set(0);
    this.error.set('');
    this.upload.set(null);
    let file: File | null = null;
    try {
      file = make ? await make() : this.selectedFile();
      if (!file || this.destroyed) return;
      const response = await firstValueFrom(
        this.uploads
          .post<GameUpload>(this.uploadUrl(), file, {
            ...inlineErrors(),
            headers: { 'Content-Type': 'application/zip', ...(make && this.conditions()?.(file)) },
            observe: 'events',
            reportProgress: true,
          })
          .pipe(
            tap((event) => {
              if (event.type === HttpEventType.UploadProgress && event.total)
                this.uploadProgress.set(Math.round((100 * event.loaded) / event.total));
            }),
            filter(
              (event): event is HttpResponse<GameUpload> => event.type === HttpEventType.Response
            ),
            takeUntilDestroyed(this.destroyRef)
          )
      );
      if (this.destroyed) return;
      const upload = response.body;
      if (!upload) throw new Error('Empty upload response');
      this.accepted.emit({ id: upload.id, file });
      this.uploadProgress.set(100);
      this.upload.set(upload);
      this.selectedFile.set(null);
      // A field that keeps the file says nothing when the next export, with the same name, is chosen.
      const field = this.zip()?.nativeElement;
      if (field) field.value = '';
      this.version.set('');
      this.uploading.set(false);
      try {
        this.document.defaultView?.sessionStorage.setItem(this.resumeKey(), upload.id);
      } catch {
        /* Optional resume state. */
      }
      await this.follow(upload.id);
    } catch (error) {
      if (this.destroyed) return;
      if (file && make && this.conditions() && problemCode(error) === 'draft-conflict')
        this.draftConflict.emit(file);
      this.error.set(errorMessage(error));
    } finally {
      this.uploading.set(false);
    }
  }

  protected resume(): void {
    const upload = this.upload();
    if (upload && !this.processing()) void this.follow(upload.id);
  }

  private async follow(uploadId: string): Promise<void> {
    this.processing.set(true);
    try {
      const checked = await poll(
        () =>
          firstValueFrom(
            this.http.get<GameUpload>(
              `${this.base()}/uploads/${encodeURIComponent(uploadId)}`,
              inlineErrors()
            )
          ),
        (upload) => {
          this.upload.set(upload);
          return upload.status === 'Ready' || upload.status === 'Failed';
        },
        { deadlineMs: 10 * 60 * 1000, active: () => !this.destroyed }
      );
      if (checked) {
        this.forgetPending();
        if (checked.status === 'Ready') this.validated.emit(checked);
      } else if (!this.destroyed) {
        this.error.set(
          'Package validation is taking longer than expected. Check its status later.'
        );
      }
    } catch (error) {
      if (error instanceof HttpErrorResponse && error.status === 404) this.forgetPending();
      this.error.set(errorMessage(error));
    } finally {
      this.processing.set(false);
    }
  }

  private forgetPending(): void {
    try {
      this.document.defaultView?.sessionStorage.removeItem(this.resumeKey());
    } catch {
      /* Optional resume state. */
    }
  }
}
