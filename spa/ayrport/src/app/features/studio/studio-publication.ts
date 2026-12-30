import { PublicationReview, type ListingReview } from './publication-review';
import { HttpClient } from '@angular/common/http';
import { Component, DOCUMENT, computed, inject, input, output, signal } from '@angular/core';
import { Router, RouterLink, type Params } from '@angular/router';
import { errorMessage, inlineErrors, problemCode } from '@jagveerllc/platform/http';
import { ToastService, copyText } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import type { PublicationKind } from '@/api/types';
import { Instance } from '@/core/instance';
import {
  WORDS,
  audienceText,
  isNative,
  previewOf,
  publishing,
  type StudioGame,
} from './studio-game';
import type { StudioMediaEditorComponent } from './studio-media-editor';
import type { StudioReleasesComponent } from './studio-releases';
import type { StudioWorkComponent } from './studio-work';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';

interface Step {
  label: string;
  done: boolean;
  help: string;
  /** The part of the page where it is done. */
  section: string;
}

/** The first step of each kind: what to do, and with what. */
const MAKE: Record<PublicationKind, { label: string; help: string }> = {
  game: { label: 'Upload your game', help: 'A ZIP of the finished web build.' },
  story: { label: 'Write or upload it', help: 'Write the story here, or upload a ZIP of it.' },
  poem: { label: 'Write it', help: 'Write or paste the poem.' },
  image: { label: 'Add your graphics', help: 'One or more pictures, still or animated.' },
  track: { label: 'Add the recording', help: 'One MP3 or WAV file.' },
};

/** What is left before a title can go live, and its links and next steps once it is. */
@Component({
  selector: 'app-studio-publication',
  imports: [RegionDatePipe, RouterLink, PublicationReview],
  template: `
    <section class="card" aria-labelledby="publication-title">
      @if (game().isPublished) {
        <h2 class="section-title" id="publication-title">This {{ words().name }} is live</h2>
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
              is saved but not live. {{ words().people }} still get the one you published.
              @if (game().kind === 'story' && excerpts()) {
                Once you publish it, review and publish its excerpts again.
              }
            </p>
            <div class="flex flex-wrap gap-2">
              @if (!releases().awaitsReview(newer.id)) {
                <button
                  type="button"
                  class="btn btn-primary min-h-11"
                  [disabled]="!allowed() || releases().busy() || !!blocked()"
                  (click)="releases().publishSelected()"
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
        <h2 class="section-title" id="publication-title">Publish this {{ words().name }}</h2>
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
        <p class="mt-5 text-sm text-fg-2" data-testid="publish-state">
          @if (blocked(); as reason) {
            {{ reason }}
          } @else if (unsavedVersion()) {
            Ready to go live. What you changed is saved first. {{ access() }}
          } @else {
            @let release = releases().target()!;
            Ready to go live with
            {{
              release.version
                ? 'version ' + release.version
                : 'the version from ' + (release.createdAt | regionDate: 'dateTime')
            }}. {{ access() }}
            @if (unsaved()) {
              Your unsaved details are saved too.
            }
          }
        </p>
      }

      <app-publication-review
        [listing]="listing()"
        [game]="game()"
        [edited]="unsavedVersion()"
        [release]="releases().target()"
        [issue]="releases().error() || blocked()"
        [preview]="editor()?.publicationSample()?.preview"
        [access]="access()"
      />
      <div class="mt-5 flex flex-wrap gap-2">
        @if (game().isPublished && canPreview()) {
          <a
            class="btn min-h-11"
            [class]="waiting() ? 'btn-secondary' : 'btn-primary'"
            [routerLink]="livePath()"
          >
            View live {{ words().name }}
          </a>
          <button type="button" class="btn btn-secondary min-h-11" (click)="copyLiveLink()">
            Copy link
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
            [disabled]="publishing() || busy() || !canPublish()"
          >
            {{ publishing() ? 'Publishing…' : 'Publish ' + words().name }}
          </button>
        }
        @if (preview(); as private) {
          <a
            class="btn btn-secondary min-h-11"
            [routerLink]="private.path"
            [queryParams]="private.query"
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
            [disabled]="publishing() || busy()"
          >
            {{ publishing() ? 'Working…' : 'Take ' + words().name + ' offline' }}
          </button>
        }
      </div>
      @if (preview()) {
        <p class="mt-2 text-xs text-fg-2">
          Only workspace editors can preview. {{ previewNote() }}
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
  readonly listing = input<ListingReview>();
  readonly base = input.required<string>();
  readonly game = input.required<StudioGame>();
  /** The workspace may publish, and this kind can be written here. */
  readonly allowed = input.required<boolean>();
  /** Something on the page is being saved. */
  readonly busy = input.required<boolean>();
  /** The details or the editor have changes that aren't saved. */
  readonly unsaved = input.required<boolean>();
  /** Why the page keeps it from being published. */
  readonly issue = input.required<string>();
  /** What it costs and who can open it, as the details have it. */
  readonly access = input.required<string>();
  /** Saves what is on the page. Null when something wasn't saved. */
  readonly save = input.required<() => Promise<StudioGame | null>>();
  readonly releases = input.required<StudioReleasesComponent>();
  /** Where a poem, graphic or track is made. */
  readonly editor = input<StudioWorkComponent>();
  /** The artwork of a game or story. */
  readonly media = input<StudioMediaEditorComponent>();
  readonly canPreview = input.required<boolean>();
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

  protected readonly words = computed(() => WORDS[this.game().kind]);
  /** The newest version, while an earlier one is live. */
  protected readonly waiting = computed(() => {
    const [newest] = this.releases().releases();
    return newest &&
      newest.id === this.releases().selectedId() &&
      this.game().isPublished &&
      newest.id !== this.game().activeReleaseId
      ? newest
      : null;
  });
  protected readonly audience = computed(() => {
    const { paid, audience, kind } = this.game();
    return paid
      ? `Everyone can find it. Only people who buy it can open the full ${this.words().name}.`
      : audienceText(audience, kind);
  });
  private readonly firstStep = computed(() => {
    const game = this.game();
    if (game.kind !== 'game') return MAKE[game.kind];
    if (game.remixCredit)
      return {
        label: 'Build in the designer',
        help: this.instance.projectsEnabled
          ? 'Test and build this remix from your project.'
          : 'Game design is paused on this installation.',
      };
    return this.instance.projectsEnabled
      ? { label: 'Build or upload your game', help: 'Design it here or upload your own web build.' }
      : MAKE.game;
  });
  protected readonly steps = computed((): Step[] => {
    const { kind, hasValidatedRelease, description } = this.game();
    const { people } = this.words();
    const story = kind === 'story';
    const media = this.media();
    return [
      {
        label: this.firstStep().label,
        done: hasValidatedRelease || (this.unsavedVersion() && !this.editor()!.issue()),
        help: hasValidatedRelease
          ? `Try it in the private preview before ${people.toLowerCase()} do.`
          : this.firstStep().help,
        section:
          isNative(kind) ||
          (kind === 'game' && (this.instance.projectsEnabled || !!this.game().remixCredit))
            ? 'work'
            : 'upload',
      },
      {
        label: 'Describe it',
        done: !!description.trim(),
        help:
          kind === 'game'
            ? 'Players read this before they start, and search looks through it.'
            : `${people} see this first. Check the byline${story ? ', the language and the minutes' : ' and the language'} too.`,
        section: 'description',
      },
      ...(media
        ? [
            {
              label: 'Add artwork',
              done: media.hasArtwork(),
              help: story
                ? 'A cover for the catalog and shared links.'
                : 'A logo and a screenshot for the catalog and shared links.',
              section: 'media',
            },
          ]
        : []),
      {
        label: 'Set the price and who can open it',
        done: !this.issue(),
        help: this.access(),
        section: 'audience',
      },
    ];
  });
  protected readonly next = computed((): Pick<Step, 'label' | 'section'>[] => {
    const { kind, audience } = this.game();
    const open = audience === 'Public';
    if (kind === 'story')
      return open && this.excerpts()
        ? [{ label: 'Offer an excerpt in Explore', section: 'excerpts' }]
        : [];
    if (kind !== 'game') return [];
    return [
      ...(this.media()?.hasArtwork()
        ? []
        : [{ label: 'Add a logo and a screenshot', section: 'media' }]),
      { label: 'Set up scoreboards and achievements', section: 'scores' },
      ...(open ? [{ label: 'Offer a short challenge in Explore', section: 'gamelets' }] : []),
    ];
  });
  /** What is in the editor becomes the version that goes live. */
  protected readonly unsavedVersion = computed(() => !!this.editor()?.publishesDraft());
  /** Why it can't be published right now. */
  protected readonly blocked = computed((): string => {
    const releases = this.releases();
    const id = this.unsavedVersion() ? 'new' : releases.selectedId();
    if (this.issue()) return this.issue();
    if (releases.awaitsReview(id))
      return 'People may have bought it, so a new version is reviewed first. Save it, then send it for review.';
    if (this.unsavedVersion()) return '';
    if (releases.loading()) return 'Loading its versions…';
    if (!releases.releases().length) return `${this.firstStep().label} first.`;
    return releases.target() ? '' : 'Choose the version you want to publish.';
  });
  protected readonly canPublish = computed(
    () => this.allowed() && !this.blocked() && !this.releases().busy() && !this.releases().error()
  );
  /** The private preview of the version that goes live. Once it is live, people see it on its page. */
  protected readonly preview = computed(() => {
    const release = !this.game().isPublished && this.releases().selectedId();
    return release && this.canPreview()
      ? previewOf(this.game(), release, this.workspaceSlug())
      : null;
  });
  protected readonly previewNote = computed(
    () =>
      ({
        game: 'Previews share your saves and preferences.',
        story: 'Reading progress in previews is temporary.',
      })[this.game().kind as string] ?? ''
  );
  protected readonly livePath = computed(() => [this.words().page, this.game().id]);
  /** Other sites may show a card of it: what everyone may open, on a site everyone may browse. */
  protected readonly embeddable = computed(
    () =>
      this.instance.publicAccess &&
      this.game().audience === 'Public' &&
      this.game().suitability !== 'mature'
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

  protected async toggle(): Promise<void> {
    const wasLive = this.game().isPublished;
    if (this.publishing() || this.busy() || (!wasLive && !this.canPublish())) return;
    this.error.set('');
    this.publishing.set(true);
    try {
      const game = wasLive ? this.game() : await this.ready();
      if (!game) {
        this.error.set('Something couldn’t be saved, so nothing was published.');
        return;
      }
      const updated = await firstValueFrom(
        this.http.put<StudioGame>(
          `${this.base()}/publication`,
          wasLive ? { published: false } : publishing(game),
          inlineErrors()
        )
      );
      this.updated.emit(updated);
      this.toast.success(
        !updated.isPublished
          ? 'It is offline. Only editors of this workspace can open it.'
          : updated.paid
            ? 'Published. Its sale starts once it is approved.'
            : 'Published.'
      );
    } catch (error) {
      if (problemCode(error) === 'publication-conflict' && !wasLive) {
        this.error.set('It changed meanwhile. Check it before you publish again.');
        void this.releases().refreshAll();
      } else {
        this.error.set(errorMessage(error));
      }
    } finally {
      this.publishing.set(false);
    }
  }

  /** Saves the page and makes the selected version the one to publish. */
  private async ready(): Promise<StudioGame | null> {
    const game = await this.save()();
    return game && this.releases().selectedId() !== game.activeReleaseId
      ? this.releases().activate()
      : game;
  }

  protected copyLiveLink(): Promise<void> {
    return this.copy(this.address(this.livePath()), 'link', 'Link copied.');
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
    const { path, query } = this.preview()!;
    return this.copy(
      this.address(path, query),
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
