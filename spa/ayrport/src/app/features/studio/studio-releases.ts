import { HttpClient } from '@angular/common/http';
import {
  Component,
  OnDestroy,
  OnInit,
  computed,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { errorMessage, inlineErrors, problemCode } from '@jagveerllc/platform/http';
import { ConfirmDialogComponent, LoadErrorComponent, ToastService } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import { downloadFile } from '@/shared/utils/download-file';
import {
  type StudioWork,
  WORDS,
  type WorkRelease,
  type WorkRetention,
  contentIssue,
  previewOf,
  sameAccess,
} from './studio-work';
import { StudioSale } from './studio-sale';
import { RegionDatePipe, formatBytes } from '@jagveerllc/platform/i18n';

/** A title's versions: which one is live or goes live, and trying, downloading and deleting the others. */
@Component({
  selector: 'app-studio-releases',
  imports: [ConfirmDialogComponent, LoadErrorComponent, RegionDatePipe, RouterLink],
  template: `
    <div class="card">
      <div class="flex items-center justify-between gap-3">
        <h2 class="section-title">Versions</h2>
        <button
          type="button"
          class="text-sm font-medium text-accent-fg"
          (click)="refreshAll()"
          [disabled]="loading()"
        >
          Refresh
        </button>
      </div>
      @if (missing() && !selectedId()) {
        <p class="notice notice-info mt-4" role="status">
          The version that this link names isn’t there any more.
        </p>
      }
      @if (loading()) {
        <p class="mt-4 text-sm text-fg-2">Loading versions…</p>
      } @else if (error()) {
        <app-load-error class="mt-4" compact [message]="error()" (retry)="load()" />
      } @else if (releases().length === 0) {
        <p class="mt-4 text-sm text-fg-2">
          Nothing here yet. Each version is kept here, with a private preview.
        </p>
      } @else {
        <div class="mt-5 space-y-3">
          @for (release of releases(); track release.id) {
            <div class="box p-4">
              <label class="block cursor-pointer">
                <span class="flex items-start gap-3">
                  <input
                    type="radio"
                    name="selectedRelease"
                    [value]="release.id"
                    [checked]="selectedId() === release.id"
                    (change)="selectRelease(release.id)"
                  />
                  <span class="min-w-0 text-sm text-fg">
                    <strong class="break-words" data-testid="release-version">{{
                      release.version
                    }}</strong>
                    · {{ release.createdAt | regionDate }} · {{ size(release.packageBytes) }}
                    @if (work().isPublished && work().activeReleaseId === release.id) {
                      <span class="text-success-fg"> · Live</span>
                    } @else if (!work().isPublished && selectedId() === release.id) {
                      <span class="text-success-fg"> · Goes live when you publish</span>
                    }
                  </span>
                </span>
              </label>
              @if (release.changes) {
                <p
                  class="mt-3 text-sm break-words whitespace-pre-line text-fg-2"
                  dir="auto"
                  data-testid="release-notes"
                  [textContent]="release.changes"
                ></p>
              }
              @if (releaseRemoval(release.id); as removeAt) {
                <p class="mt-2 text-xs text-fg-2" data-testid="release-removal">
                  Kept until {{ removeAt | regionDate }}, or for good once you
                  {{ work().isPublished ? 'publish' : 'choose' }} it.
                </p>
              }
              <div class="mt-3 flex flex-wrap gap-4">
                @if (!work().remixCredit) {
                  <button
                    type="button"
                    class="text-xs font-medium text-accent-fg"
                    data-testid="download-release"
                    (click)="downloadRelease(release)"
                    [disabled]="downloadingId() !== null"
                  >
                    {{ downloadingId() === release.id ? 'Preparing download…' : 'Download' }}
                  </button>
                }
                @if (canPreview()) {
                  @let preview = previewOf(work(), release.id);
                  <a
                    class="text-xs font-medium text-accent-fg"
                    data-testid="release-preview"
                    [routerLink]="preview.path"
                    [queryParams]="preview.query"
                    >Private preview</a
                  >
                }
                @if (canOpen()) {
                  <button
                    type="button"
                    class="text-xs font-medium text-accent-fg"
                    (click)="replacesDraft() ? confirmOpen.set(release) : opened.emit(release)"
                  >
                    Open in Make
                  </button>
                }
                @if (work().activeReleaseId !== release.id) {
                  <button
                    type="button"
                    class="text-xs font-medium text-danger-fg"
                    (click)="confirmDelete.set(release)"
                    [disabled]="deletingId() !== null || busy()"
                  >
                    Delete version
                  </button>
                }
              </div>
            </div>
          }
        </div>
        @if (needsReview()) {
          <p class="mt-4 text-sm text-fg-2">
            A new version is reviewed before people who bought this {{ words.name }} get it.
            Approval covers the complete version and its free previews, so check that these don’t
            give the rest away. Publishing replaces them together.
          </p>
          <button
            type="button"
            class="btn btn-primary mt-3"
            (click)="sale.send('offer', selectedId()!)"
            [disabled]="busy() || sale.busy() || inReview() || !canPublish() || !!sampleIssue()"
          >
            {{ inReview() ? 'In review' : 'Send for review' }}
          </button>
        }
        @if (replaces()) {
          <p class="mt-4 text-sm text-fg-2">
            @if (issue()) {
              {{ issue() }}
            } @else {
              {{ words.people }} still get the live version. Once you publish this one, everyone who
              opens the {{ words.name }} gets it.
            }
          </p>
          <button
            type="button"
            class="btn btn-primary mt-3"
            (click)="publishSelected()"
            [disabled]="busy() || !canWrite() || !canPublish() || !!sampleIssue() || !!issue()"
          >
            {{ busy() ? 'Working…' : 'Publish this version' }}
          </button>
        }
      }
      @if (actionError()) {
        <p class="mt-4 text-sm text-danger-fg" role="alert">{{ actionError() }}</p>
      }
    </div>

    @if (confirmOpen(); as release) {
      <app-confirm-dialog
        title="Replace the draft?"
        [message]="
          'The files of version ' +
          release.version +
          ' take the place of those in the draft. Save the draft as a version first if you want to keep it.'
        "
        confirmLabel="Replace the draft"
        (confirmed)="confirmOpen.set(null); opened.emit(release)"
        (cancelled)="confirmOpen.set(null)"
      />
    }
    @if (confirmDelete(); as release) {
      <app-confirm-dialog
        title="Delete this version?"
        [message]="
          'Version ' +
          release.version +
          ' and its files will be deleted. ' +
          words.people +
          ' can’t get it back.'
        "
        confirmLabel="Delete version"
        [busy]="deletingId() === release.id"
        (confirmed)="deleteRelease(release)"
        (cancelled)="confirmDelete.set(null)"
      />
    }
  `,
})
export class StudioReleasesComponent implements OnInit, OnDestroy {
  readonly base = input.required<string>();
  readonly work = input.required<StudioWork>();
  readonly sampleIssue = input('');
  readonly canPublish = input.required<boolean>();
  readonly canWrite = input.required<boolean>();
  readonly canPreview = input.required<boolean>();
  /** The release the page's address names, selected once the list is read. */
  readonly linkedRelease = input<string | null>(null);
  /** Its files can be edited here. */
  readonly canOpen = input(false);
  /** There is a draft, which an opened version takes the place of. */
  readonly replacesDraft = input(false);
  readonly opened = output<WorkRelease>();
  protected readonly confirmOpen = signal<WorkRelease | null>(null);
  readonly refreshWork = input.required<() => Promise<StudioWork | null>>();

  private readonly http = inject(HttpClient);
  private readonly toast = inject(ToastService);

  protected readonly sale = inject(StudioSale);
  /** Buyers get only versions that a review approved. */
  protected readonly needsReview = computed(() => this.awaitsReview(this.selectedId()));
  protected readonly inReview = computed(() => {
    const offer = this.sale.offer();
    return offer?.state === 'pending' && offer.version === this.selectedId();
  });
  /** An earlier version is chosen in place of the live one. The page offers the newest one on top. */
  protected readonly replaces = computed(() => {
    const { isPublished, activeReleaseId } = this.work();
    const selected = this.selectedId();
    return (
      isPublished &&
      !!selected &&
      selected !== activeReleaseId &&
      selected !== this.releases()[0]?.id &&
      !this.needsReview()
    );
  });
  protected readonly words = WORDS;
  protected readonly previewOf = previewOf;
  protected readonly size = formatBytes;
  readonly releases = signal<WorkRelease[]>([]);
  readonly loading = signal(true);
  readonly error = signal('');
  readonly selectedId = signal<string | null>(null);
  protected readonly missing = signal(false);
  readonly busy = signal(false);
  /** The publication card shows it. */
  readonly publicationError = signal('');
  protected readonly actionError = signal('');
  protected readonly confirmDelete = signal<WorkRelease | null>(null);
  protected readonly deletingId = signal<string | null>(null);
  protected readonly downloadingId = signal<string | null>(null);
  readonly retention = signal<WorkRetention | null>(null);
  /** The version that is selected: what publishing puts live. */
  readonly target = computed(() =>
    this.releases().find((release) => release.id === this.selectedId())
  );
  /** Why the selected version can't take the place of the live one. */
  readonly issue = computed(() => contentIssue(this.work().audience, this.target()));
  private linked: string | null = null;
  private destroyed = false;
  private read = 0;

  ngOnInit(): void {
    this.linked = this.linkedRelease();
    void this.load();
  }

  ngOnDestroy(): void {
    this.destroyed = true;
  }

  /** Read the title before its releases, so that the active badge and the selection follow it. */
  async refreshAll(selectId?: string | null): Promise<boolean> {
    try {
      if (!(await this.refreshWork()())) return false;
      await this.load(selectId);
      return true;
    } catch (error) {
      this.error.set(errorMessage(error));
      return false;
    }
  }

  /** This version can't go live before a review approves it. */
  awaitsReview(id: string | null): boolean {
    const { paid, activeReleaseId, isPublished } = this.work();
    const approved = this.sale.offer()?.approved;
    if (!paid || !id || id === activeReleaseId || id === approved) return false;
    return !!approved || isPublished;
  }

  protected selectRelease(id: string): void {
    this.linked = null;
    this.missing.set(false);
    this.selectedId.set(id);
  }

  async load(selectId?: string | null): Promise<void> {
    const request = ++this.read;
    this.loading.set(true);
    this.error.set('');
    try {
      const releases = await firstValueFrom(
        this.http.get<WorkRelease[]>(`${this.base()}/releases`, inlineErrors())
      );
      if (this.destroyed || request !== this.read) return;
      this.releases.set(releases);
      void this.loadRetention(request);
      const selected = selectId ?? this.linked ?? this.selectedId();
      const match = releases.find((release) => release.id === selected);
      // Never substitute another build for a missing deep link before a publish action.
      this.missing.set(!!this.linked && !match);
      if (match) this.linked = null;
      // The shortcut on a live title offers its newest version until another is chosen.
      const preferred = this.work().isPublished ? releases[0]?.id : this.work().activeReleaseId;
      this.selectedId.set(
        this.missing() ? null : (match?.id ?? preferred ?? releases[0]?.id ?? null)
      );
    } catch (error) {
      if (request === this.read) this.error.set(errorMessage(error));
    } finally {
      if (request === this.read) this.loading.set(false);
    }
  }

  /** The retention notice. It is a supplement: when it can't be read, the page shows none. */
  private async loadRetention(request: number): Promise<void> {
    try {
      const retention = await firstValueFrom(
        this.http.get<WorkRetention>(`${this.base()}/retention`, inlineErrors())
      );
      if (!this.destroyed && request === this.read) this.retention.set(retention);
    } catch {
      if (!this.destroyed && request === this.read) this.retention.set(null);
    }
  }

  protected releaseRemoval(releaseId: string): string | null {
    return (
      this.retention()?.releases.find((entry) => entry.releaseId === releaseId)?.removeAt ?? null
    );
  }

  /** Its file as it was uploaded, with the source that visitors don't get. */
  protected async downloadRelease(release: WorkRelease): Promise<void> {
    if (this.work().remixCredit || this.downloadingId() !== null) return;
    this.downloadingId.set(release.id);
    try {
      await downloadFile(
        this.http,
        `${this.base()}/releases/${encodeURIComponent(release.id)}/downloads`
      );
    } catch {
      this.toast.error('This version couldn’t be downloaded. Try again.');
    } finally {
      this.downloadingId.set(null);
    }
  }

  /** Selects a version and puts it live. */
  publish(id: string): void {
    this.selectRelease(id);
    void this.publishSelected();
  }
  async publishSelected(work = this.work()): Promise<void> {
    if (await this.activate(work)) this.toast.success('This version is live.');
  }

  conflict(): null {
    this.publicationError.set(
      'It changed meanwhile. Check the version and audience before you publish again.'
    );
    return null;
  }

  async publicationFailed(error: unknown): Promise<void> {
    const code = problemCode(error);
    if (code === 'work-conflict' || code === 'publication-conflict') {
      this.conflict();
      await this.refreshAll();
    } else {
      this.publicationError.set(errorMessage(error));
    }
  }

  /** Makes the selected version the one that a published title shows. Null when that failed. */
  async activate(reviewed: StudioWork): Promise<StudioWork | null> {
    const releaseId = this.selectedId();
    if (!releaseId || !this.canWrite() || !this.canPublish() || this.busy()) return null;
    const { stateToken } = reviewed;
    if (!stateToken || releaseId !== this.target()?.id) return this.conflict();
    this.busy.set(true);
    this.publicationError.set('');
    try {
      await firstValueFrom(
        this.http.put(`${this.base()}/active-release`, { releaseId, stateToken }, inlineErrors())
      );
      const work = await this.refreshWork()();
      if (!work) return this.conflict();
      await this.load();
      // Never publish to people that a different editor just chose.
      if (
        this.error() ||
        this.loading() ||
        this.target()?.id !== releaseId ||
        work.activeReleaseId !== releaseId ||
        !sameAccess(reviewed, work)
      )
        return this.conflict();
      return work;
    } catch (error) {
      await this.publicationFailed(error);
      return null;
    } finally {
      this.busy.set(false);
    }
  }

  protected async deleteRelease(release: WorkRelease): Promise<void> {
    if (
      this.work().activeReleaseId === release.id ||
      this.confirmDelete()?.id !== release.id ||
      this.deletingId()
    )
      return;
    this.deletingId.set(release.id);
    this.actionError.set('');
    try {
      await firstValueFrom(
        this.http.delete(
          `${this.base()}/releases/${encodeURIComponent(release.id)}`,
          inlineErrors()
        )
      );
      this.releases.update((releases) => releases.filter((entry) => entry.id !== release.id));
      if (this.selectedId() === release.id)
        this.selectedId.set(this.work().activeReleaseId ?? this.releases()[0]?.id ?? null);
      this.confirmDelete.set(null);
      this.toast.success('Version deleted. Your storage updates in a few minutes.');
    } catch (error) {
      this.confirmDelete.set(null);
      this.actionError.set(errorMessage(error));
    } finally {
      this.deletingId.set(null);
    }
  }
}
