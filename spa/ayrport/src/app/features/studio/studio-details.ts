import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  Component,
  OnChanges,
  OnDestroy,
  computed,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { ConfirmDialogComponent, ToastService } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import { Instance } from '@/core/instance';
import { DISPLAY_MODES, INPUT_DEVICES, chosenOf } from '@/features/games/game-card';
import { listingBody, listingEdits, listingForm } from './listing-form';
import { StudioColorComponent } from './studio-color';
import { StudioContentLabelComponent } from './studio-content-label';
import { publishing, type StudioGame } from './studio-game';
import { StudioLabelsComponent } from './studio-labels';
import { StudioPriceComponent, accessText, priceIssue } from './studio-price';
import { StudioSale } from './studio-sale';
import {
  StudioStoryDetailsComponent,
  metadata,
  storyEdits,
  storyError,
  storyForm,
} from './studio-story-details';

/**
 * What a game's or story's page says, and who may open it. The title can change while somebody types (a build, a cover, a
 * colleague): the form then keeps what was typed and asks what to do with it.
 */
@Component({
  selector: 'app-studio-details',
  imports: [
    ConfirmDialogComponent,
    FormsModule,
    StudioColorComponent,
    StudioContentLabelComponent,
    StudioLabelsComponent,
    StudioPriceComponent,
    StudioStoryDetailsComponent,
  ],
  template: `
    <form class="card" (ngSubmit)="save()" #detailsForm="ngForm">
      <h2 class="section-title">Details, price and audience</h2>
      @if (game().isPublished) {
        <p class="mt-2 text-sm text-fg-2">What you save here is live at once.</p>
      }
      <label for="title" class="mt-6 block text-sm font-medium text-fg">Title</label>
      <input
        id="title"
        name="title"
        [disabled]="saving()"
        required
        maxlength="200"
        [(ngModel)]="form.title"
        class="mt-2 input"
      />
      <label for="description" class="mt-5 block text-sm font-medium text-fg">Description</label>
      <textarea
        id="description"
        name="description"
        [disabled]="saving()"
        rows="5"
        maxlength="2000"
        [(ngModel)]="form.description"
        class="mt-2 textarea"
      ></textarea>
      <div id="audience" tabindex="-1" class="mt-5 grid scroll-mt-24 gap-5 focus:outline-none">
        <app-studio-price
          [item]="game()"
          [disabled]="saving()"
          [missing]="(form.paid && sale.offer()?.sampleIssue) || ''"
          [(paid)]="form.paid"
          [(text)]="form.price"
        />
        @if (form.paid) {
          <p class="text-sm text-fg-2">
            Everyone can find it. Only people who buy it can open the full {{ label() }}.
          </p>
        } @else {
          <div>
            <label for="who" class="block text-sm font-medium text-fg">Who can open it</label>
            <select
              id="who"
              name="audience"
              [disabled]="saving()"
              [(ngModel)]="form.audience"
              class="mt-2 select"
            >
              <option value="Public">Everyone</option>
              <option value="Unlisted">Anyone with the link, not listed</option>
              @if (team()) {
                <option value="Team">Your team</option>
              }
              <option value="People">Only people you invite</option>
            </select>
          </div>
        }
      </div>
      <label for="tags" class="mt-5 block text-sm font-medium text-fg">Tags</label>
      <input
        id="tags"
        name="tags"
        [disabled]="saving()"
        maxlength="340"
        [(ngModel)]="form.tags"
        [placeholder]="isStory() ? 'ghosts, small town' : 'falling blocks, relaxing'"
        class="mt-2 input"
        aria-describedby="tags-help"
      />
      <p id="tags-help" class="mt-1 text-xs text-fg-3">
        Up to 10, with commas between them. Use words people search for that aren't in the title or
        description. They appear on the {{ label() }}'s page.
      </p>
      <label for="support-url" class="mt-5 block text-sm font-medium text-fg"
        >Support link (optional)</label
      >
      <input
        id="support-url"
        name="supportUrl"
        type="url"
        [disabled]="saving()"
        maxlength="500"
        [(ngModel)]="form.supportUrl"
        placeholder="https://ko-fi.com/your-name"
        class="mt-2 input"
        aria-describedby="support-url-help"
      />
      <p id="support-url-help" class="mt-1 text-xs text-fg-3">
        A shop or another page of yours. The {{ label() }}'s page links to it and names the site.
      </p>
      <app-studio-color
        class="mt-5 block"
        [base]="base()"
        [title]="form.title"
        [kind]="label()"
        [disabled]="saving() || !canWrite()"
        [(color)]="form.color"
      />
      <app-studio-content-label
        class="mt-5"
        [story]="isStory()"
        [disabled]="saving() || !canWrite()"
        [(suitability)]="form.suitability"
        [(notes)]="form.contentNotes"
      />
      <app-studio-labels
        class="mt-5"
        [kind]="label()"
        [disabled]="saving() || !canWrite()"
        [(labels)]="form.labels"
      />
      @if (isStory()) {
        <app-studio-story-details [(fields)]="story" [disabled]="saving() || !canWrite()" />
      } @else {
        <fieldset class="mt-5" [disabled]="saving()" data-testid="input-devices">
          <legend class="block text-sm font-medium text-fg">Play with</legend>
          <div class="mt-3 grid grid-cols-2 gap-x-4 gap-y-2 sm:grid-cols-3">
            @for (option of inputDevices; track option.key) {
              <label class="flex items-center gap-2 text-sm text-fg-2">
                <input
                  type="checkbox"
                  class="checkbox"
                  [checked]="form.inputDevices.includes(option.key)"
                  (change)="choose(option.key, $any($event.target).checked)"
                />
                {{ option.label }}
              </label>
            }
          </div>
        </fieldset>
        <label for="controls" class="mt-5 block text-sm font-medium text-fg"
          >Controls and how to play</label
        >
        <textarea
          id="controls"
          name="controls"
          [disabled]="saving()"
          rows="4"
          maxlength="1000"
          [(ngModel)]="form.controls"
          placeholder="Arrow keys move. Space jumps."
          class="mt-2 textarea"
        ></textarea>
        <label class="mt-5 flex items-center gap-2 text-sm text-fg-2">
          <input
            type="checkbox"
            class="checkbox"
            name="mobileFriendly"
            [disabled]="saving()"
            [(ngModel)]="form.mobileFriendly"
          />
          Works on phones (players can find it with the catalog's phone filter)
        </label>
        <label for="display-mode" class="mt-5 block text-sm font-medium text-fg"
          >Player shape</label
        >
        <select
          id="display-mode"
          name="displayMode"
          [disabled]="saving()"
          [(ngModel)]="form.displayMode"
          class="mt-2 select"
          aria-describedby="display-mode-help"
        >
          @for (option of displayModes; track option.key) {
            <option [value]="option.key">{{ option.label }}</option>
          }
        </select>
        <p id="display-mode-help" class="mt-1 text-xs text-fg-3">
          Changes take effect immediately. Phones start with the game filling the player. Players
          can switch back to this frame.
        </p>
      }
      @if (conflict()) {
        <div class="notice notice-info mt-5 flex-col" role="alert">
          <p>
            <strong>This {{ label() }} changed.</strong> Your edits are still here.
          </p>
          <p>{{ game().title }} · {{ game().isPublished ? 'Published' : 'Draft' }}</p>
          <p>
            Keep your edited fields or discard them. Both options use the latest audience. Check who
            can open it before saving.
          </p>
          <div class="flex flex-wrap gap-2">
            <button
              type="button"
              class="btn btn-secondary"
              (click)="reviewEdits(game())"
              [disabled]="saving()"
            >
              Keep my edits
            </button>
            <button
              type="button"
              class="btn btn-ghost"
              (click)="accept(game())"
              [disabled]="saving()"
            >
              Discard my edits
            </button>
          </div>
        </div>
      } @else if (changesAccess(game())) {
        <p role="status" class="mt-4 text-sm text-fg-2">{{ accessChange() }}</p>
      }
      @if (issue(); as text) {
        <p class="mt-4 text-sm text-fg-2" data-testid="details-issue">{{ text }}</p>
      }
      @if (error()) {
        <p class="mt-4 text-sm text-danger-fg" role="alert">{{ error() }}</p>
      }
      <button
        type="submit"
        class="btn btn-primary mt-6"
        [disabled]="
          detailsForm.invalid ||
          incomplete() ||
          saving() ||
          publishing() ||
          conflict() ||
          !game().stateToken ||
          !canChange()
        "
      >
        {{ saving() ? 'Saving…' : 'Save details' }}
      </button>
    </form>
    @if (confirmAccess()) {
      <app-confirm-dialog
        title="Change who can open it?"
        [message]="accessChange()"
        confirmLabel="Save and change it"
        [destructive]="false"
        (confirmed)="save(true)"
        (cancelled)="confirmAccess.set(false)"
      />
    }
  `,
})
export class StudioDetailsComponent implements OnChanges, OnDestroy {
  private readonly http = inject(HttpClient);
  private readonly instance = inject(Instance);
  private readonly toast = inject(ToastService);
  readonly base = input.required<string>();
  /** The title as it is now. */
  readonly game = input.required<StudioGame>();
  /** The workspace is a Team, so its members can be the audience. */
  readonly team = input(false);
  readonly canChange = input(false);
  /** This Ayrport takes changes of a story. */
  readonly canWrite = input(true);
  readonly publishing = input(false);
  /** Reads the title again. Null when something newer replaced the answer. */
  readonly reread = input.required<() => Promise<StudioGame | null>>();
  readonly saved = output<StudioGame>();

  // What the form was filled from. The title that is shown can be newer.
  private readonly formBase = signal<StudioGame | null>(null);
  readonly conflict = computed(
    () => !!this.formBase() && this.formBase()!.stateToken !== this.game().stateToken
  );
  readonly saving = signal(false);
  protected readonly sale = inject(StudioSale);
  protected readonly confirmAccess = signal(false);
  protected readonly error = signal('');
  protected readonly inputDevices = INPUT_DEVICES;
  protected readonly displayModes = DISPLAY_MODES;
  protected readonly isStory = computed(() => this.game().kind === 'story');
  protected readonly label = computed(() => (this.isStory() ? 'story' : 'game'));
  private readonly labelsOf = (game: StudioGame | null) =>
    this.instance.labels(game?.kind ?? 'game');
  protected form = listingForm(null, this.labelsOf(null));
  protected story = storyForm();
  private destroyed = false;

  ngOnChanges(): void {
    const base = this.formBase();
    if (this.game() === base) return;
    this.confirmAccess.set(false);
    if (!base || (!this.changedFrom(base) && !this.saving())) this.accept(this.game());
  }

  ngOnDestroy(): void {
    this.destroyed = true;
  }

  /** Something was typed, or the title changed under it. */
  hasEdits(): boolean {
    return this.conflict() || this.changedFrom(this.game());
  }

  /** Fills the form from the title, over what was typed. */
  accept(game: StudioGame): void {
    this.error.set('');
    this.formBase.set(game);
    this.form = listingForm(game, this.labelsOf(game));
    this.story = storyForm(game.story);
  }

  // Carry only fields the editor actually changed. Access always starts from the latest listing.
  protected reviewEdits(game: StudioGame): void {
    const base = this.formBase();
    if (!base) return;
    const { audience: _, ...edits } = listingEdits(this.form, base, this.labelsOf(base));
    const story = storyEdits(this.story, base.story);
    this.accept(game);
    if (game.kind === 'story') this.story = { ...this.story, ...story };
    this.form = { ...this.form, ...edits };
  }

  /** Whether the details can't be saved as they are. */
  protected incomplete(): boolean {
    const { title, suitability, contentNotes } = this.form;
    return (
      !title.trim() ||
      (suitability === 'mature' && !contentNotes.trim()) ||
      (this.isStory() && (!this.canWrite() || !!storyError(this.story))) ||
      !!this.issue()
    );
  }

  /** Why the price can't be saved. */
  protected issue(): string {
    const { paid, price } = this.form;
    const issue = priceIssue(paid, price, this.sale);
    // What is live closes for everyone as soon as it has a price, so the sale has to be possible.
    return issue || !paid || this.game().paid || !this.game().isPublished
      ? issue
      : this.sale.step()?.blocks || this.sale.offer()?.sampleIssue || '';
  }

  /** Why it can't be published as the form has it. */
  publishIssue(): string {
    if (this.conflict()) return 'Somebody else changed it. Look at the details first.';
    if (this.issue()) return this.issue();
    if (this.incomplete()) return 'Complete the details first.';
    return (this.form.paid && (this.sale.step()?.blocks || this.sale.offer()?.sampleIssue)) || '';
  }

  /** What it costs and who can open it, as the form has it. */
  access(): string {
    const { paid, price, audience } = this.form;
    return accessText(this.game(), paid, price, audience);
  }

  protected changesAccess(game: StudioGame): boolean {
    return (
      game.isPublished &&
      (this.form.paid !== !!game.paid || (!this.form.paid && this.form.audience !== game.audience))
    );
  }
  protected accessChange(): string {
    return `This changes as soon as you save. ${this.access()}`;
  }

  protected choose(device: string, checked: boolean): void {
    const devices = this.form.inputDevices.filter((chosen) => chosen !== device);
    this.form.inputDevices = chosenOf(INPUT_DEVICES, checked ? [...devices, device] : devices).map(
      ({ key }) => key
    );
  }

  /** Saves the form. Null when it wasn't saved. */
  async save(confirmed = false): Promise<StudioGame | null> {
    const base = this.formBase();
    this.confirmAccess.set(false);
    if (
      !this.canChange() ||
      this.incomplete() ||
      this.saving() ||
      this.publishing() ||
      this.conflict() ||
      !base?.stateToken
    )
      return null;
    if (this.changesAccess(base) && !confirmed) {
      this.confirmAccess.set(true);
      return null;
    }
    this.saving.set(true);
    this.error.set('');
    try {
      let game = await firstValueFrom(
        this.http.put<StudioGame>(
          this.base(),
          {
            stateToken: base.stateToken,
            ...(this.isStory() ? { kind: 'story', story: metadata(this.story) } : {}),
            ...listingBody(this.form, base),
          },
          inlineErrors()
        )
      );
      if (this.destroyed) return null;
      this.accept(game);
      this.saved.emit(game);
      // Opening a live title to more people takes it offline until it is published again.
      if (base.isPublished && !game.isPublished) {
        game = await firstValueFrom(
          this.http.put<StudioGame>(`${this.base()}/publication`, publishing(game), inlineErrors())
        );
        if (this.destroyed) return null;
        this.accept(game);
        this.saved.emit(game);
      }
      this.toast.success(this.isStory() ? 'Story details saved.' : 'Game details saved.');
      return game;
    } catch (error) {
      if (
        error instanceof HttpErrorResponse &&
        error.status === 409 &&
        error.error?.code === 'game-conflict'
      ) {
        try {
          const latest = await this.reread()();
          if (latest?.stateToken === base.stateToken)
            this.error.set('Your edits are still here. Check the listing before saving again.');
        } catch {
          this.error.set(
            'The latest listing could not be loaded. Your edits are still here. Check access and try again.'
          );
        }
      } else if (error instanceof HttpErrorResponse && [403, 404].includes(error.status)) {
        this.error.set(
          `You no longer have access to edit this ${this.label()}. Your changes have not been saved.`
        );
      } else {
        this.error.set(errorMessage(error));
      }
    } finally {
      this.saving.set(false);
    }
    return null;
  }

  private changedFrom(game: StudioGame): boolean {
    return (
      Object.keys(listingEdits(this.form, game, this.labelsOf(game))).length > 0 ||
      (game.kind === 'story' && Object.keys(storyEdits(this.story, game.story)).length > 0)
    );
  }
}
