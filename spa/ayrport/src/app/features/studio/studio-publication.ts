import { HttpClient } from '@angular/common/http';
import { Component, DOCUMENT, computed, inject, input, output, signal } from '@angular/core';
import { Router, RouterLink, type Params } from '@angular/router';
import { errorMessage, inlineErrors, problemCode } from '@jagveerllc/platform/http';
import { ToastService, copyText } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import { Instance } from '@/core/instance';
import { audienceText, publishing, type StudioGame } from './studio-game';
import type { StudioMediaEditorComponent } from './studio-media-editor';
import type { StudioReleasesComponent } from './studio-releases';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';

interface Step {
  label: string;
  done: boolean;
  help: string;
  /** The part of the page where it is done. */
  section: string;
}

/** What is left before a title can go live, and its links and next steps once it is. */
@Component({
  selector: 'app-studio-publication',
  imports: [RegionDatePipe, RouterLink],
  template: `
    <section class="card" aria-labelledby="publication-title">
      @if (game().isPublished) {
        <h2 class="section-title" id="publication-title">This {{ label() }} is live</h2>
        <p class="mt-1 text-sm text-fg-2" data-testid="live-for">{{ audience() }}</p>
        @if (waiting(); as newer) {
          <div
            class="box mt-4 grid justify-items-start gap-3 p-4 text-sm text-fg-2"
            data-testid="newer-version"
          >
            <p>
              <strong>{{
                newer.version
                  ? 'Version ' + newer.version
                  : 'The version from ' + (newer.createdAt | regionDate: 'dateTime')
              }}</strong>
              is saved but not live. {{ isStory() ? 'Readers' : 'Players' }} still get the one you
              published.
            </p>
            <div class="flex flex-wrap gap-2">
              @if (!releases().awaitsReview(newer.id)) {
                <button
                  type="button"
                  class="btn btn-primary min-h-11"
                  [disabled]="!allowed() || releases().busy()"
                  (click)="releases().activate(newer.id)"
                >
                  Publish this version
                </button>
              }
              <button
                type="button"
                class="btn btn-secondary min-h-11"
                (click)="show.emit('releases')"
              >
                See your versions
              </button>
            </div>
          </div>
        }
      } @else {
        <h2 class="section-title" id="publication-title">Publish this {{ label() }}</h2>
        <ol class="mt-4 grid gap-x-8 gap-y-4 sm:grid-cols-2" data-testid="publish-steps">
          @for (step of steps(); track step.section) {
            <li class="flex gap-3">
              <span
                class="mt-0.5 grid size-6 shrink-0 place-items-center rounded-full border text-xs font-semibold"
                [class]="
                  step.done
                    ? 'border-success-fg/40 text-success-fg'
                    : 'border-line-strong text-fg-2'
                "
                aria-hidden="true"
                >{{ step.done ? '✓' : $index + 1 }}</span
              >
              <div class="min-w-0 text-sm">
                <button
                  type="button"
                  class="text-left font-medium text-fg underline decoration-line-strong underline-offset-4 hover:decoration-current"
                  (click)="show.emit(step.section)"
                >
                  {{ step.label }}
                  @if (step.done) {
                    <span class="sr-only">, done</span>
                  }
                </button>
                <p class="mt-0.5 text-fg-2">{{ step.help }}</p>
              </div>
            </li>
          }
        </ol>
        <p class="mt-5 text-sm text-fg-2">
          @if (!game().activeReleaseId) {
            {{ isStory() ? 'Write or upload' : 'Upload' }} it first.
          } @else if (issue()) {
            {{ issue() }}
          } @else if (releases().loading()) {
            Loading its versions…
          } @else if (target(); as release) {
            Ready to go live with
            {{
              release.version
                ? 'version ' + release.version
                : 'the version from ' + (release.createdAt | regionDate: 'dateTime')
            }}. {{ access() }}
            @if (detailsChanged()) {
              Your unsaved details are saved too.
            }
          } @else {
            Choose the version you want to publish.
          }
        </p>
      }

      <div class="mt-5 flex flex-wrap gap-2">
        @if (game().isPublished && previewable()) {
          <a
            class="btn btn-primary min-h-11"
            [routerLink]="[isStory() ? '/stories' : '/games', game().id]"
          >
            View live {{ label() }}
          </a>
          <button type="button" class="btn btn-secondary min-h-11" (click)="copyLiveLink()">
            Copy {{ isStory() ? 'reader' : 'player' }} link
          </button>
          @if (embeddable()) {
            <button type="button" class="btn btn-ghost min-h-11" (click)="copyEmbedCode()">
              Copy embed code
            </button>
          }
        }
        @if (!game().isPublished) {
          <button
            type="button"
            class="btn btn-primary min-h-11"
            (click)="toggle()"
            [disabled]="publishing() || saving() || !canPublish()"
          >
            {{ publishing() ? 'Updating…' : 'Publish ' + label() }}
          </button>
        }
        @if (previewable()) {
          <a
            class="btn btn-secondary min-h-11"
            [routerLink]="previewPath()"
            [queryParams]="previewParams()"
          >
            Open private preview
          </a>
          <button type="button" class="btn btn-ghost min-h-11" (click)="copyPreviewLink()">
            Copy preview link
          </button>
        }
        @if (game().isPublished) {
          <button
            type="button"
            class="btn btn-ghost min-h-11"
            (click)="toggle()"
            [disabled]="publishing() || saving()"
          >
            {{ publishing() ? 'Updating…' : 'Take ' + label() + ' offline' }}
          </button>
        }
      </div>
      @if (previewable()) {
        <p class="mt-2 text-xs text-fg-2">
          Only workspace editors can preview.
          {{
            isStory()
              ? 'Reading progress in previews is temporary.'
              : 'Previews share your saves and preferences.'
          }}
        </p>
      }
      @if (manualLink(); as link) {
        <label class="mt-3 block text-sm text-fg-2">
          Select and copy the {{ link.label }}
          <input
            class="input mt-2"
            readonly
            [value]="link.href"
            (focus)="$any($event.target).select()"
          />
        </label>
      }
      @if (error()) {
        <p class="mt-4 text-sm text-danger-fg" role="alert">{{ error() }}</p>
      }

      @if (game().isPublished && next().length) {
        <div class="mt-5 border-t border-line pt-4" data-testid="next-steps">
          <h3 class="text-sm font-medium text-fg">Next</h3>
          <ul class="mt-2 space-y-1 text-sm">
            @for (step of next(); track step.section) {
              <li>
                <button
                  type="button"
                  class="py-1 text-left text-accent-fg hover:underline"
                  (click)="show.emit(step.section)"
                >
                  {{ step.label }}
                </button>
              </li>
            }
          </ul>
        </div>
      }
    </section>
  `,
})
export class StudioPublicationComponent {
  readonly base = input.required<string>();
  readonly game = input.required<StudioGame>();
  /** The workspace may publish, and this kind can be written here. */
  readonly allowed = input.required<boolean>();
  readonly saving = input.required<boolean>();
  readonly detailsChanged = input.required<boolean>();
  /** Why the details keep it from being published. */
  readonly issue = input.required<string>();
  /** What it costs and who can open it, as the details have it. */
  readonly access = input.required<string>();
  /** Saves the details. Null when they weren't saved. */
  readonly saveDetails = input.required<() => Promise<StudioGame | null>>();
  readonly releases = input.required<StudioReleasesComponent>();
  readonly media = input.required<StudioMediaEditorComponent>();
  readonly canPreview = input.required<boolean>();
  readonly previewPath = input.required<string[]>();
  readonly workspaceSlug = input.required<string>();
  /** Stories can offer excerpts in Explore here. */
  readonly excerpts = input(false);
  readonly updated = output<StudioGame>();
  /** Opens a part of the page by its id. */
  readonly show = output<string>();

  private readonly http = inject(HttpClient);
  private readonly instance = inject(Instance);
  private readonly router = inject(Router);
  private readonly document = inject(DOCUMENT);
  private readonly toast = inject(ToastService);

  /** The version that goes live: the active one, once it is the one selected. */
  protected readonly target = computed(() => this.releases().publishTarget());
  /** The newest version, while an earlier one is live. */
  protected readonly waiting = computed(() => {
    const [newest] = this.releases().releases();
    return newest && this.game().isPublished && newest.id !== this.game().activeReleaseId
      ? newest
      : null;
  });
  protected readonly isStory = computed(() => this.game().kind === 'story');
  protected readonly label = computed(() => (this.isStory() ? 'story' : 'game'));
  protected readonly audience = computed(() => {
    const { paid, audience } = this.game();
    return paid
      ? `Everyone can find it. Only people who buy it can open the full ${this.label()}.`
      : audienceText(audience, this.game().kind);
  });
  protected readonly steps = computed((): Step[] => {
    const game = this.game();
    const people = this.isStory() ? 'readers' : 'players';
    return [
      {
        label: this.isStory() ? 'Write or upload it' : 'Upload your game',
        done: game.hasValidatedRelease,
        help: game.hasValidatedRelease
          ? `Try it in the private preview before ${people} do.`
          : this.isStory()
            ? 'Write the story here, or upload a ZIP of it.'
            : 'A ZIP of the finished web build.',
        section: 'upload',
      },
      {
        label: 'Describe it',
        done: !!game.description.trim(),
        help: this.isStory()
          ? 'Readers see this before they start. Check the author, the language and the minutes too.'
          : 'Players read this before they start, and search looks through it.',
        section: 'description',
      },
      {
        label: 'Add artwork',
        done: this.media().hasArtwork(),
        help: this.isStory()
          ? 'A cover for the catalog and shared links.'
          : 'A logo and a screenshot for the catalog and shared links.',
        section: 'media',
      },
      {
        label: 'Set the price and who can open it',
        done: !this.issue(),
        help: this.access(),
        section: 'audience',
      },
    ];
  });
  protected readonly next = computed((): Pick<Step, 'label' | 'section'>[] => {
    const open = this.game().audience === 'Public';
    if (this.isStory())
      return open && this.excerpts()
        ? [{ label: 'Offer an excerpt in Explore', section: 'excerpts' }]
        : [];
    return [
      ...(this.media().hasArtwork()
        ? []
        : [{ label: 'Add a logo and a screenshot', section: 'media' }]),
      { label: 'Set up scoreboards and achievements', section: 'scores' },
      ...(open ? [{ label: 'Offer a short challenge in Explore', section: 'gamelets' }] : []),
    ];
  });
  protected readonly previewable = computed(
    () => !!this.game().activeReleaseId && this.canPreview()
  );
  /** Other sites may show a card of it: what everyone may open, on a site everyone may browse. */
  protected readonly embeddable = computed(
    () =>
      this.instance.publicAccess &&
      this.game().audience === 'Public' &&
      this.game().suitability !== 'mature'
  );
  protected readonly previewParams = computed((): Params =>
    this.isStory()
      ? { preview: true, release: this.game().activeReleaseId, workspace: this.workspaceSlug() }
      : { preview: true }
  );
  readonly publishing = signal(false);
  protected readonly error = signal('');
  private readonly uncopied = signal<{ label: string; href: string; game: StudioGame } | null>(
    null
  );
  /** A link the browser wouldn't copy, until the title changes. */
  protected readonly manualLink = computed(() =>
    this.uncopied()?.game === this.game() ? this.uncopied() : null
  );
  protected readonly canPublish = computed(() => {
    const game = this.game();
    return (
      this.allowed() &&
      game.hasValidatedRelease &&
      !this.issue() &&
      !!this.target() &&
      !this.releases().loading() &&
      !this.releases().busy() &&
      !this.releases().error()
    );
  });

  protected async toggle(): Promise<void> {
    let game = this.game();
    if (this.publishing() || this.saving() || (!game.isPublished && !this.canPublish())) return;
    this.error.set('');
    if (!game.isPublished && (this.detailsChanged() || game.audience === 'Private')) {
      const saved = await this.saveDetails()();
      if (!saved) {
        this.error.set('The details couldn’t be saved, so nothing was published.');
        return;
      }
      game = saved;
    }
    this.publishing.set(true);
    try {
      const body = game.isPublished ? { published: false } : publishing(game);
      const updated = await firstValueFrom(
        this.http.put<StudioGame>(`${this.base()}/publication`, body, inlineErrors())
      );
      this.updated.emit(updated);
      this.toast.success(
        (this.isStory() ? 'Story' : 'Game') +
          (!updated.isPublished
            ? ' taken offline.'
            : updated.paid
              ? ' published. Its sale starts once it is approved.'
              : ' published.')
      );
    } catch (error) {
      if (problemCode(error) === 'publication-conflict' && !game.isPublished) {
        this.error.set('It changed meanwhile. Check it before you publish again.');
        void this.releases().refreshAll();
      } else {
        this.error.set(errorMessage(error));
      }
    } finally {
      this.publishing.set(false);
    }
  }

  protected copyLiveLink(): Promise<void> {
    const reader = this.isStory();
    return this.copy(
      this.address([reader ? '/stories' : '/games', this.game().id]),
      reader ? 'reader link' : 'player link',
      reader ? 'Reader link copied.' : 'Player link copied.'
    );
  }

  /** The code for another site's page. The card there opens the title here. */
  protected copyEmbedCode(): Promise<void> {
    const { id, title } = this.game();
    const frame = this.document.createElement('iframe');
    const attributes = {
      src: `${this.document.location.origin}/api/pages/titles/${id}/card`,
      title,
      width: '560',
      height: '200',
      loading: 'lazy',
      style: 'max-width:100%;border:0',
    };
    for (const [name, value] of Object.entries(attributes)) frame.setAttribute(name, value);
    return this.copy(
      frame.outerHTML,
      'embed code',
      'Embed code copied. Paste it into the HTML of your page.'
    );
  }

  protected copyPreviewLink(): Promise<void> {
    return this.copy(
      this.address(this.previewPath(), {
        ...this.previewParams(),
        release: this.game().activeReleaseId,
      }),
      'private preview link',
      'Private preview link copied. Only workspace editors can open it.'
    );
  }

  private address(path: string[], queryParams: Params = {}): string {
    return (
      this.document.location.origin +
      this.router.serializeUrl(this.router.createUrlTree(path, { queryParams }))
    );
  }

  private async copy(href: string, label: string, confirmation: string): Promise<void> {
    const game = this.game();
    this.uncopied.set(null);
    if (await copyText(href)) this.toast.success(confirmation);
    else this.uncopied.set({ label, href, game });
  }
}
