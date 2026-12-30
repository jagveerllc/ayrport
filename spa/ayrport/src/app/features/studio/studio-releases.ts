import { HttpClient } from '@angular/common/http';
import {
  Component,
  DOCUMENT,
  OnDestroy,
  OnInit,
  computed,
  inject,
  input,
  output,
  signal,
  viewChildren,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { errorMessage, inlineErrors, problemCode } from '@jagveerllc/platform/http';
import { LoadErrorComponent, ToastService } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import { ConfirmDialogComponent } from '@jagveerllc/platform/ui';
import {
  type GameRetention,
  type StudioGame,
  WORDS,
  isNative,
  previewOf,
  sameListing,
} from './studio-game';
import { StudioReleaseDetailsComponent, type GameRelease } from './studio-release-details';
import { StudioSale } from './studio-sale';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';

/** A title's versions: which one is live or goes live, and trying, downloading and deleting the others. */
@Component({
  selector: 'app-studio-releases',
  imports: [
    LoadErrorComponent,
    RegionDatePipe,
    RouterLink,
    ConfirmDialogComponent,
    StudioReleaseDetailsComponent,
  ],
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
          Nothing here yet. Each version you save is kept here, with a private preview.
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
                    @if (release.version) {
                      <strong class="break-words" data-testid="release-version">{{
                        release.version
                      }}</strong>
                      · {{ release.createdAt | regionDate }}
                    } @else {
                      <strong>{{ release.createdAt | regionDate: 'dateTime' }}</strong>
                    }
                    @if (game().isPublished && game().activeReleaseId === release.id) {
                      <span class="text-success-fg"> · Live</span>
                    } @else if (!game().isPublished && selectedId() === release.id) {
                      <span class="text-success-fg"> · Goes live when you publish</span>
                    }
                    @if (editing() === release.id) {
                      <span class="text-fg-2"> · In the editor</span>
                    }
                  </span>
                </span>
              </label>
              @if (!native()) {
                <app-studio-release-details
                  [base]="base()"
                  [release]="release"
                  [canEdit]="canPublish() && canWrite()"
                  [kind]="game().kind"
                  (saved)="releaseSaved($event)"
                />
              }
              @if (releaseRemoval(release.id); as removeAt) {
                <p class="mt-2 text-xs text-fg-2" data-testid="release-removal">
                  Kept until {{ removeAt | regionDate }}, or for good once you
                  {{ game().isPublished ? 'publish' : 'choose' }} it.
                </p>
              }
              <div class="mt-3 flex flex-wrap gap-4">
                @if (!native()) {
                  @if (!game().remixCredit) {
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
                  @if (isStory() && canWrite() && canPreview()) {
                    <a
                      class="text-xs font-medium text-accent-fg"
                      [routerLink]="['/w', workspaceSlug(), 'games', game().id, 'write']"
                      [queryParams]="{ release: release.id }"
                      >Open in the editor</a
                    >
                  }
                } @else if (canPublish() && canWrite() && editing() !== release.id) {
                  <button
                    type="button"
                    class="text-xs font-medium text-accent-fg"
                    (click)="edit.emit(release.id)"
                  >
                    Open in the editor
                  </button>
                }
                @if (canPreview()) {
                  @let preview = previewOf(game(), release.id, workspaceSlug());
                  <a
                    class="text-xs font-medium text-accent-fg"
                    data-testid="release-preview"
                    [routerLink]="preview.path"
                    [queryParams]="preview.query"
                    >Private preview</a
                  >
                }
                @if (game().activeReleaseId !== release.id) {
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
            A new version is reviewed before people who bought this {{ words().name }} get it.
            Nobody else can buy it during that review.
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
            {{ words().people }} still get the live version. Once you publish this one, everyone who
            opens the {{ words().name }} gets it.
            @if (isStory()) {
              Then review and publish its excerpts again.
            }
          </p>
          <button
            type="button"
            class="btn btn-primary mt-3"
            (click)="publishSelected()"
            [disabled]="busy() || !canWrite() || !canPublish() || !!sampleIssue()"
          >
            {{ busy() ? 'Working…' : 'Publish this version' }}
          </button>
        }
      }
      @if (actionError()) {
        <p class="mt-4 text-sm text-danger-fg" role="alert">{{ actionError() }}</p>
      }
    </div>

    @if (confirmDelete(); as release) {
      <app-confirm-dialog
        title="Delete this version?"
        [message]="
          (release.version
            ? 'Version ' + release.version
            : 'The version from ' + (release.createdAt | regionDate: 'dateTime')) +
          (native() ? ' will be deleted. ' : ' and its files will be deleted. ') +
          words().people +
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
  readonly game = input.required<StudioGame>();
  readonly sampleIssue = input('');
  readonly canPublish = input.required<boolean>();
  readonly canWrite = input.required<boolean>();
  readonly canPreview = input.required<boolean>();
  readonly workspaceSlug = input.required<string>();
  /** The release the page's address names, selected once the list is read. */
  readonly linkedRelease = input<string | null>(null);
  /** The version that is in the editor. */
  readonly editing = input<string | null>(null);
  /** Somebody wants this version in the editor. */
  readonly edit = output<string>();
  /** Reads the title again, for the page and all its cards. Null when a newer read replaced it. */
  readonly refreshGame = input.required<() => Promise<StudioGame | null>>();

  private readonly http = inject(HttpClient);
  private readonly document = inject(DOCUMENT);
  private readonly toast = inject(ToastService);
  private readonly editors = viewChildren(StudioReleaseDetailsComponent);

  protected readonly sale = inject(StudioSale);
  /** Buyers get only versions that a review approved. */
  protected readonly needsReview = computed(() => this.awaitsReview(this.selectedId()));
  protected readonly inReview = computed(() => {
    const offer = this.sale.offer();
    return offer?.state === 'pending' && offer.version === this.selectedId();
  });
  /** An earlier version is chosen in place of the live one. The page offers the newest one on top. */
  protected readonly replaces = computed(() => {
    const { isPublished, activeReleaseId } = this.game();
    const selected = this.selectedId();
    return (
      isPublished &&
      !!selected &&
      selected !== activeReleaseId &&
      selected !== this.releases()[0]?.id &&
      !this.needsReview()
    );
  });
  protected readonly isStory = computed(() => this.game().kind === 'story');
  protected readonly native = computed(() => isNative(this.game().kind));
  protected readonly words = computed(() => WORDS[this.game().kind]);
  protected readonly previewOf = previewOf;
  readonly releases = signal<GameRelease[]>([]);
  readonly loading = signal(true);
  readonly error = signal('');
  readonly selectedId = signal<string | null>(null);
  protected readonly missing = signal(false);
  readonly busy = signal(false);
  /** The publication card stays visible even when the Versions tab is closed. */
  readonly publicationError = signal('');
  protected readonly actionError = signal('');
  protected readonly confirmDelete = signal<GameRelease | null>(null);
  protected readonly deletingId = signal<string | null>(null);
  protected readonly downloadingId = signal<string | null>(null);
  readonly retention = signal<GameRetention | null>(null);
  /** The version that is selected: what publishing puts live. */
  readonly target = computed(() =>
    this.releases().find((release) => release.id === this.selectedId())
  );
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

  hasEdits(): boolean {
    return this.editors().some((editor) => editor.hasEdits());
  }

  /** Read the title before its releases, so that the active badge and the selection follow it. */
  async refreshAll(selectId?: string | null): Promise<boolean> {
    try {
      if (!(await this.refreshGame()())) return false;
      await this.load(selectId);
      return true;
    } catch (error) {
      this.error.set(errorMessage(error));
      return false;
    }
  }

  /** A release's version or notes were saved: show them in its place. */
  protected async releaseSaved(saved: GameRelease): Promise<void> {
    this.releases.update((list) =>
      list.map((release) => (release.id === saved.id ? saved : release))
    );
    this.toast.success('Version details saved.');
    // Editing the notes also advances the game's state token.
    try {
      await this.refreshGame()();
    } catch {
      this.error.set('Version details saved. Refresh before you change anything else.');
    }
  }

  /** This version can't go live before a review approves it. */
  awaitsReview(id: string | null): boolean {
    const { paid, activeReleaseId } = this.game();
    const approved = this.sale.offer()?.approved;
    return !!paid && !!approved && !!id && ![approved, activeReleaseId].includes(id);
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
        this.http.get<GameRelease[]>(`${this.base()}/releases`, inlineErrors())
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
      const preferred = this.game().isPublished ? releases[0]?.id : this.game().activeReleaseId;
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
        this.http.get<GameRetention>(`${this.base()}/retention`, inlineErrors())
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

  /** Downloads a release's files as a ZIP: the package as it was accepted, which can be uploaded again. */
  protected async downloadRelease(release: GameRelease): Promise<void> {
    if (this.game().remixCredit || this.downloadingId() !== null) return;
    this.downloadingId.set(release.id);
    try {
      const blob = await firstValueFrom(
        this.http.get(`${this.base()}/releases/${encodeURIComponent(release.id)}/package`, {
          ...inlineErrors(),
          responseType: 'blob',
        })
      );
      const view = this.document.defaultView;
      if (!view) throw new Error('Download unavailable');
      const url = view.URL.createObjectURL(blob);
      const link = this.document.createElement('a');
      link.href = url;
      link.download = `${this.game().slug}-${release.id.replace(/-/g, '').slice(0, 12)}.zip`;
      this.document.body.appendChild(link);
      link.click();
      link.remove();
      view.setTimeout(() => view.URL.revokeObjectURL(url), 1000);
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
  async publishSelected(game = this.game()): Promise<void> {
    if (await this.activate(game)) this.toast.success('This version is live.');
  }

  conflict(): null {
    this.publicationError.set(
      'It changed meanwhile. Check the version and audience before you publish again.'
    );
    return null;
  }

  async publicationFailed(error: unknown): Promise<void> {
    const code = problemCode(error);
    if (code === 'game-conflict' || code === 'publication-conflict') {
      this.conflict();
      await this.refreshAll();
    } else {
      this.publicationError.set(errorMessage(error));
    }
  }

  /** Makes the selected version the one that a published title shows. Null when that failed. */
  async activate(reviewed: StudioGame): Promise<StudioGame | null> {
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
      const game = await this.refreshGame()();
      if (!game) return this.conflict();
      await this.load();
      // Activation copies the reviewed listing live. Never publish a different editor's changes.
      if (
        this.error() ||
        this.loading() ||
        this.target()?.id !== releaseId ||
        game.activeReleaseId !== releaseId ||
        game.liveMetadataRevision !== reviewed.metadataRevision ||
        !sameListing(reviewed, game)
      )
        return this.conflict();
      return game;
    } catch (error) {
      await this.publicationFailed(error);
      return null;
    } finally {
      this.busy.set(false);
    }
  }

  protected async deleteRelease(release: GameRelease): Promise<void> {
    if (
      this.game().activeReleaseId === release.id ||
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
        this.selectedId.set(this.game().activeReleaseId ?? this.releases()[0]?.id ?? null);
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
