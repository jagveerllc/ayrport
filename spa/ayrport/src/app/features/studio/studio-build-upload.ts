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
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { filter, firstValueFrom, tap } from 'rxjs';
import { UPLOAD_HTTP, errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { formatBytes } from '@jagveerllc/platform/i18n';
import { Instance } from '@/core/instance';
import { MIB } from '@/shared/utils/format-size';
import { poll } from '@/shared/utils/poll';
import { packageGuideUrl } from './package-guide';

export type UploadStatus = 'Pending' | 'Processing' | 'Ready' | 'Failed';

export interface WorkUpload {
  id: string;
  status: UploadStatus;
  bytes: number;
  /** The title and the version that it became, or that were there already. */
  workId: string | null;
  releaseId: string | null;
  version?: string | null;
  errorCode: string | null;
  /** Why it failed and what to change. */
  detail: string | null;
}

const MEDIA_TYPE = 'application/vnd.ayrport.ayr+zip';
const MAX_FILE = 256 * MIB;

/**
 * Chooses an `.ayr` file, uploads it, follows its check, and shows why it was refused. It becomes a version of `workId`, or
 * without one of the title that has the file's `id`, or a new private title. `validated` says which. An upload that is still
 * being checked when the page closes is picked up again from session storage.
 */
@Component({
  selector: 'app-studio-build-upload',
  template: `
    <div data-testid="build-upload">
      <p class="text-sm text-fg-2">
        Its title, credits, cover and everything else on its page come from the file. Nobody else
        sees it before you publish it.
        @if (guideUrl(); as guide) {
          <a class="link font-medium" [href]="guide" target="_blank" rel="noopener"
            >How to make an .ayr file</a
          >
        }
      </p>
      @if (!available()) {
        <p class="mt-5 text-sm text-fg-2">This Ayrport takes no uploads right now.</p>
      } @else {
        <label for="work-file" class="mt-5 block text-sm font-medium text-fg">.ayr file</label>
        <input
          #field
          id="work-file"
          type="file"
          accept=".ayr"
          (change)="chooseFile($event)"
          class="mt-2 block w-full text-sm text-fg-2 file:mr-4 file:min-h-11 file:rounded-full file:border-0 file:bg-surface-2 file:px-4 file:py-2 file:text-fg"
        />
        @if (selectedFile(); as file) {
          <p class="mt-2 text-xs text-fg-3">{{ file.name }} · {{ size(file.size) }}</p>
        }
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
              {{ current.status === 'Ready' ? 'Your file is ready.' : 'Checking your file…' }}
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
            <p class="font-medium">This file wasn’t accepted.</p>
            <p class="mt-1 text-sm">{{ failed.detail }}</p>
            @if (failed.guide; as guide) {
              <a
                class="mt-2 inline-block text-sm font-medium underline"
                [href]="guide"
                target="_blank"
                rel="noopener"
                >What to change</a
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
          [disabled]="!selectedFile() || uploading() || processing() || !canPublish()"
        >
          {{ uploading() ? 'Uploading…' : processing() ? 'Checking…' : 'Upload' }}
        </button>
      }
    </div>
  `,
})
export class StudioBuildUploadComponent implements OnInit, OnDestroy {
  readonly workspaceId = input.required<string>();
  /** The title that it has to be a version of. */
  readonly workId = input<string | null>(null);
  /** The workspace may publish now. */
  readonly canPublish = input(false);
  /** Storage and processing can take uploads (the `publishing` feature). */
  readonly available = input(true);
  /** The file is a version now. */
  readonly validated = output<WorkUpload>();

  private readonly http = inject(HttpClient);
  private readonly uploads = inject(UPLOAD_HTTP);
  private readonly document = inject(DOCUMENT);
  private readonly destroyRef = inject(DestroyRef);
  private readonly docs = inject(Instance).docs;

  hasEdits(): boolean {
    return !!this.selectedFile();
  }

  protected readonly selectedFile = signal<File | null>(null);
  private readonly field = viewChild<ElementRef<HTMLInputElement>>('field');
  protected readonly size = formatBytes;
  protected readonly uploading = signal(false);
  protected readonly uploadProgress = signal(0);
  protected readonly processing = signal(false);
  protected readonly upload = signal<WorkUpload | null>(null);
  protected readonly error = signal('');
  protected readonly guideUrl = computed(() => packageGuideUrl(this.docs));
  /** Why the last upload was refused, with the guide's section about it. */
  protected readonly refused = computed(() => {
    const upload = this.upload();
    if (upload?.status !== 'Failed') return null;
    return { detail: upload.detail, guide: packageGuideUrl(this.docs, upload.errorCode) };
  });
  private destroyed = false;

  private readonly url = computed(
    () => `/api/workspaces/${encodeURIComponent(this.workspaceId())}/uploads`
  );
  private readonly resumeKey = computed(
    () => `ayrport.pendingUpload.${this.workspaceId()}.${this.workId() ?? 'new'}`
  );

  focus(): void {
    this.field()?.nativeElement.focus();
  }

  ngOnInit(): void {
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

  protected chooseFile(event: Event): void {
    const file = (event.target as HTMLInputElement).files?.[0] ?? null;
    const fits = !!file?.size && file.size <= MAX_FILE && /\.ayr$/i.test(file.name);
    this.error.set(!file || fits ? '' : 'Choose an .ayr file of up to 256 MiB.');
    this.upload.set(null);
    this.selectedFile.set(fits ? file : null);
  }

  protected async uploadBuild(): Promise<void> {
    if (!this.selectedFile() || !this.canPublish()) return;
    if (this.uploading() || this.processing()) return;
    this.uploading.set(true);
    this.uploadProgress.set(0);
    this.error.set('');
    this.upload.set(null);
    try {
      const file = this.selectedFile();
      if (!file || this.destroyed) return;
      const response = await firstValueFrom(
        this.uploads
          .post<WorkUpload>(this.url(), file, {
            ...inlineErrors(),
            headers: { 'Content-Type': MEDIA_TYPE },
            params: this.workId() ? { work: this.workId()! } : {},
            observe: 'events',
            reportProgress: true,
          })
          .pipe(
            tap((event) => {
              if (event.type === HttpEventType.UploadProgress && event.total)
                this.uploadProgress.set(Math.round((100 * event.loaded) / event.total));
            }),
            filter(
              (event): event is HttpResponse<WorkUpload> => event.type === HttpEventType.Response
            ),
            takeUntilDestroyed(this.destroyRef)
          )
      );
      if (this.destroyed) return;
      const upload = response.body;
      if (!upload) throw new Error('Empty upload response');
      this.uploadProgress.set(100);
      this.upload.set(upload);
      this.selectedFile.set(null);
      // A field that keeps the file says nothing when the next export, with the same name, is chosen.
      const field = this.field()?.nativeElement;
      if (field) field.value = '';
      this.uploading.set(false);
      try {
        this.document.defaultView?.sessionStorage.setItem(this.resumeKey(), upload.id);
      } catch {
        /* Optional resume state. */
      }
      await this.follow(upload.id);
    } catch (error) {
      if (this.destroyed) return;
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
            this.http.get<WorkUpload>(
              `${this.url()}/${encodeURIComponent(uploadId)}`,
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
        this.error.set('The check is taking longer than usual. Look again in a few minutes.');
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
