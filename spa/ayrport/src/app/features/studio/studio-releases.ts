import { HttpClient } from '@angular/common/http';
import {
  Component,
  DOCUMENT,
  OnDestroy,
  OnInit,
  computed,
  inject,
  input,
  signal,
  viewChildren,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { LoadErrorComponent, ToastService } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import { ConfirmDialogComponent } from '@jagveerllc/platform/ui';
import type { GameRetention, StudioGame } from './studio-game';
import { StudioReleaseDetailsComponent, type GameRelease } from './studio-release-details';
import { StudioSale } from './studio-sale';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';

/** A title's builds: which one is active, trying, downloading and removing the others. */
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
        <h2 class="section-title">Releases</h2>
        <button
          type="button"
          class="text-sm font-medium text-accent-fg"
          (click)="refreshAll()"
          [disabled]="loading()"
        >
          Refresh status
        </button>
      </div>
      @if (missing() && !selectedId()) {
        <p class="notice notice-info mt-4" role="status">
          The linked release isn't available for this {{ label() }}.
        </p>
      }
      @if (loading()) {
        <p class="mt-4 text-sm text-fg-2">Loading releases…</p>
      } @else if (error()) {
        <app-load-error class="mt-4" compact [message]="error()" (retry)="load()" />
      } @else if (releases().length === 0) {
        <p class="mt-4 text-sm text-fg-2">Upload your first validated build to create a release.</p>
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
                      <strong>{{ release.createdAt | regionDate }}</strong>
                    }
                    @if (game().activeReleaseId === release.id) {
                      <span class="text-success-fg"> · Active</span>
                    }
                  </span>
                </span>
              </label>
              <app-studio-release-details
                [base]="base()"
                [release]="release"
                [canEdit]="canPublish() && canWrite()"
                [story]="isStory()"
                (saved)="releaseSaved($event)"
              />
              @if (releaseRemoval(release.id); as removeAt) {
                <p class="mt-2 text-xs text-warning-fg" data-testid="release-removal">
                  Not in use: removed on {{ removeAt | regionDate }} unless you activate it.
                </p>
              }
              <div class="mt-3 flex flex-wrap gap-4">
                <button
                  type="button"
                  class="text-xs font-medium text-accent-fg"
                  data-testid="download-release"
                  (click)="downloadRelease(release)"
                  [disabled]="downloadingId() !== null"
                >
                  {{ downloadingId() === release.id ? 'Preparing download…' : 'Download package' }}
                </button>
                @if (game().activeReleaseId !== release.id) {
                  @if (canPreview()) {
                    <!-- Try a release privately before activating it; players keep the active one. -->
                    <a
                      class="text-xs font-medium text-accent-fg"
                      data-testid="release-preview"
                      [routerLink]="previewPath()"
                      [queryParams]="{
                        preview: true,
                        release: release.id,
                        workspace: isStory() ? workspaceSlug() : null,
                      }"
                      >Preview this release</a
                    >
                    <span class="text-xs text-fg-2">{{
                      isStory()
                        ? 'Reading progress in previews is temporary.'
                        : 'Previews share your saves and preferences.'
                    }}</span>
                  }
                  <button
                    type="button"
                    class="text-xs font-medium text-danger-fg"
                    (click)="confirmDelete.set(release)"
                    [disabled]="deletingId() !== null || busy()"
                  >
                    Remove release
                  </button>
                }
              </div>
            </div>
          }
        </div>
        @if (needsReview()) {
          <p class="mt-4 text-sm text-fg-2">
            A new release is reviewed before people who bought this {{ label() }} get it. Nobody
            else can buy it during that review.
          </p>
        }
        @if (game().isPublished && selectedId() && game().activeReleaseId !== selectedId()) {
          <p class="mt-4 text-sm text-fg-2">
            Activating this release makes it live for new
            {{ isStory() ? 'readers' : 'players' }} immediately.
            @if (isStory()) {
              Review and publish the excerpts again for this release.
            }
          </p>
        }
        @if (needsReview()) {
          <button
            type="button"
            class="btn btn-primary mt-3 mr-2"
            (click)="sale.send('offer', selectedId()!)"
            [disabled]="busy() || sale.busy() || inReview() || !canPublish()"
          >
            {{ inReview() ? 'In review' : 'Send for review' }}
          </button>
        }
        <button
          type="button"
          class="btn mt-3"
          [class]="needsReview() ? 'btn-secondary' : 'btn-primary'"
          (click)="activateRelease()"
          [disabled]="
            busy() ||
            !canWrite() ||
            !selectedId() ||
            game().activeReleaseId === selectedId() ||
            needsReview() ||
            !canPublish()
          "
        >
          {{ busy() ? 'Working…' : 'Activate selected release' }}
        </button>
      }
      @if (actionError()) {
        <p class="mt-4 text-sm text-danger-fg" role="alert">{{ actionError() }}</p>
      }
    </div>

    @if (confirmDelete(); as release) {
      <app-confirm-dialog
        title="Remove this release?"
        [message]="
          (release.version
            ? 'Release ' + release.version
            : 'The release from ' + (release.createdAt | regionDate)) +
          ' and its stored files will be removed. ' +
          (isStory() ? 'Readers' : 'Players') +
          ' can’t get it back.'
        "
        confirmLabel="Remove release"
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
  readonly canPublish = input.required<boolean>();
  readonly canWrite = input.required<boolean>();
  readonly canPreview = input.required<boolean>();
  readonly previewPath = input.required<string[]>();
  readonly workspaceSlug = input.required<string>();
  /** The release the page's address names, selected once the list is read. */
  readonly linkedRelease = input<string | null>(null);
  /** Reads the title again, for the page and all its cards. Null when a newer read replaced it. */
  readonly refreshGame = input.required<() => Promise<StudioGame | null>>();

  private readonly http = inject(HttpClient);
  private readonly document = inject(DOCUMENT);
  private readonly toast = inject(ToastService);
  private readonly editors = viewChildren(StudioReleaseDetailsComponent);

  protected readonly sale = inject(StudioSale);
  /** Buyers get only releases that a review approved. */
  protected readonly needsReview = computed(() => {
    const [approved, selected] = [this.sale.offer()?.approved, this.selectedId()];
    return (
      !!this.game().paid &&
      !!approved &&
      !!selected &&
      ![approved, this.game().activeReleaseId].includes(selected)
    );
  });
  protected readonly inReview = computed(() => {
    const offer = this.sale.offer();
    return offer?.state === 'pending' && offer.version === this.selectedId();
  });
  protected readonly isStory = computed(() => this.game().kind === 'story');
  protected readonly label = computed(() => (this.isStory() ? 'story' : 'game'));
  readonly releases = signal<GameRelease[]>([]);
  readonly loading = signal(false);
  readonly error = signal('');
  protected readonly selectedId = signal<string | null>(null);
  protected readonly missing = signal(false);
  readonly busy = signal(false);
  protected readonly actionError = signal('');
  protected readonly confirmDelete = signal<GameRelease | null>(null);
  protected readonly deletingId = signal<string | null>(null);
  protected readonly downloadingId = signal<string | null>(null);
  readonly retention = signal<GameRetention | null>(null);
  /** The active build, when it is the one selected: what publishing would put live. */
  readonly publishTarget = computed(() => {
    const active = this.game().activeReleaseId;
    return !this.missing() && this.selectedId() === active
      ? this.releases().find((release) => release.id === active)
      : undefined;
  });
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
    this.toast.success('Release details saved.');
    // Editing the notes also advances the game's state token.
    try {
      await this.refreshGame()();
    } catch {
      this.error.set('Release details saved. Refresh the status before editing the listing.');
    }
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
      this.selectedId.set(
        this.missing()
          ? null
          : (match?.id ?? this.game().activeReleaseId ?? releases[0]?.id ?? null)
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
    if (this.downloadingId() !== null) return;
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
      this.toast.error('The package could not be downloaded. Please try again.');
    } finally {
      this.downloadingId.set(null);
    }
  }

  /** Selects a release and makes it the active one. */
  activate(id: string): void {
    this.selectRelease(id);
    void this.activateRelease();
  }

  protected async activateRelease(): Promise<void> {
    const releaseId = this.selectedId();
    if (!releaseId || !this.canWrite() || !this.canPublish() || this.busy()) return;
    this.busy.set(true);
    this.actionError.set('');
    try {
      await firstValueFrom(
        this.http.put(`${this.base()}/active-release`, { releaseId }, inlineErrors())
      );
      const game = await this.refreshGame()();
      if (!game) return;
      await this.load(releaseId);
      this.toast.success(
        game.isPublished
          ? 'The selected release is now live.'
          : this.isStory()
            ? 'Release activated. Publish the story when you are ready for readers.'
            : 'Release activated. Publish the game when you are ready for players.'
      );
    } catch (error) {
      this.actionError.set(errorMessage(error));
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
      this.toast.success('Release removal queued. Stored usage will update after cleanup.');
    } catch (error) {
      this.confirmDelete.set(null);
      this.actionError.set(errorMessage(error));
    } finally {
      this.deletingId.set(null);
    }
  }
}
