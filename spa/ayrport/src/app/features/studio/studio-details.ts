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
import { ConfirmDialogComponent } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import { Instance } from '@/core/instance';
import { DISPLAY_MODES, INPUT_DEVICES, chosenOf } from '@/features/games/game-card';
import { type ListingForm, listingBody, listingEdits, listingForm } from './listing-form';
import { StudioColorComponent } from './studio-color';
import { StudioContentLabelComponent } from './studio-content-label';
import { type StudioGame, studioKind } from './studio-game';
import { StudioLabelsComponent } from './studio-labels';
import { StudioPriceComponent, accessText, priceIssue } from './studio-price';
import { StudioSale } from './studio-sale';
import {
  StudioWorkDetailsComponent,
  type WorkForm,
  workBody,
  workEdits,
  workForm,
  workIssue,
} from './studio-work-details';

/**
 * What a title's page says, what it costs and who may open it. The page saves it. When a colleague changes the same details
 * while somebody types, the form keeps what was typed and asks what to do with it.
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
    StudioWorkDetailsComponent,
  ],
  template: `
    <form id="details-form" class="card grid min-w-0 gap-5" (ngSubmit)="submitted.emit()">
      <div>
        <h2 class="section-title">Details, price and audience</h2>
        @if (game().isPublished) {
          <p class="mt-2 text-sm text-fg-2">What you save here is live at once.</p>
        }
      </div>
      <div>
        <label for="title" class="block text-sm font-medium text-fg">Title</label>
        <input
          id="title"
          name="title"
          [disabled]="saving()"
          required
          maxlength="200"
          [(ngModel)]="form.title"
          class="mt-2 input"
        />
      </div>
      <div>
        <label for="description" class="block text-sm font-medium text-fg">Description</label>
        <textarea
          id="description"
          name="description"
          [disabled]="saving()"
          rows="5"
          maxlength="2000"
          [(ngModel)]="form.description"
          class="mt-2 textarea"
        ></textarea>
      </div>
      <div id="audience" tabindex="-1" class="grid scroll-mt-24 gap-5 focus:outline-none">
        @if (!game().remixCredit) {
          <app-studio-price
            [item]="game()"
            [disabled]="saving()"
            [missing]="form.paid ? freePart() : ''"
            [(paid)]="form.paid"
            [(text)]="form.price"
          />
        }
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
      @if (!isGame()) {
        <app-studio-work-details
          [kind]="game().kind"
          [(fields)]="work"
          [disabled]="saving() || !canWrite()"
        />
      }
      <app-studio-content-label
        [kind]="game().kind"
        [disabled]="saving() || !canWrite()"
        [(suitability)]="form.suitability"
        [(notes)]="form.contentNotes"
      />
      <app-studio-labels
        [kind]="game().kind"
        [disabled]="saving() || !canWrite()"
        [(labels)]="form.labels"
      />
      @if (isGame()) {
        <fieldset [disabled]="saving()" data-testid="input-devices">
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
        <label class="flex items-center gap-2 text-sm text-fg-2">
          <input
            type="checkbox"
            class="checkbox"
            name="mobileFriendly"
            [disabled]="saving()"
            [(ngModel)]="form.mobileFriendly"
          />
          Works on phones (players can find it with the catalog's phone filter)
        </label>
        <div>
          <label for="controls" class="block text-sm font-medium text-fg"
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
        </div>
      }
      <details class="border-t border-line pt-3" data-testid="more-details">
        <summary class="cursor-pointer py-2 font-medium text-fg">
          More details
          <span class="block text-sm font-normal text-fg-2">{{
            game().remixCredit
              ? 'Tags, color and other details for your remix.'
              : isGame()
                ? 'Tags, a link to your page, the color of its page and the shape of the player.'
                : 'Tags, a link to your page, the color of its page, credits, license and accessibility.'
          }}</span>
        </summary>
        <div class="mt-3 grid min-w-0 gap-5">
          <div>
            <label for="tags" class="block text-sm font-medium text-fg">Tags</label>
            <input
              id="tags"
              name="tags"
              [disabled]="saving()"
              maxlength="340"
              [(ngModel)]="form.tags"
              [placeholder]="isGame() ? 'falling blocks, relaxing' : 'ghosts, small town'"
              class="mt-2 input"
              aria-describedby="tags-help"
            />
            <p id="tags-help" class="mt-1 text-xs text-fg-3">
              Up to 10, with commas between them. Use words people search for that aren't in the
              title or description. They appear on the {{ label() }}'s page.
            </p>
          </div>
          @if (!game().remixCredit) {
            <div>
              <label for="support-url" class="block text-sm font-medium text-fg"
                >Support link</label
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
                A shop or another page of yours. The {{ label() }}'s page links to it and names the
                site.
              </p>
            </div>
          }
          <app-studio-color
            class="block"
            [base]="base()"
            [title]="form.title"
            [kind]="game().kind"
            [disabled]="saving() || !canWrite()"
            [(color)]="form.color"
          />
          @if (isGame()) {
            <div>
              <label for="display-mode" class="block text-sm font-medium text-fg"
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
                Phones start with the game filling the player. Players can switch back to this
                frame.
              </p>
            </div>
          } @else {
            <app-studio-work-details
              [kind]="game().kind"
              [more]="true"
              [restricted]="!!game().remixCredit"
              [(fields)]="work"
              [disabled]="saving() || !canWrite()"
            />
          }
        </div>
      </details>
      @if (conflict()) {
        <div class="notice notice-info flex-col" role="alert">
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
        <p role="status" class="text-sm text-fg-2">{{ accessChange() }}</p>
      }
      @if (error()) {
        <p class="text-sm text-danger-fg" role="alert">{{ error() }}</p>
      }
    </form>
    @if (asking()) {
      <app-confirm-dialog
        title="Change who can open it?"
        [message]="accessChange()"
        confirmLabel="Save and change it"
        [destructive]="false"
        (confirmed)="answer(true)"
        (cancelled)="answer(false)"
      />
    }
  `,
})
export class StudioDetailsComponent implements OnChanges, OnDestroy {
  private readonly http = inject(HttpClient);
  private readonly instance = inject(Instance);
  readonly base = input.required<string>();
  /** The title as it is now. */
  readonly game = input.required<StudioGame>();
  /** The workspace is a Team, so its members can be the audience. */
  readonly team = input(false);
  readonly canChange = input(false);
  /** This Ayrport takes changes of this kind of title. */
  readonly canWrite = input(true);
  /** What the free part of it still misses before it can be sold. */
  readonly freePart = input('');
  /** Reads the title again. Null when something newer replaced the answer. */
  readonly reread = input.required<() => Promise<StudioGame | null>>();
  readonly saved = output<StudioGame>();
  /** Enter was pressed in the form. */
  readonly submitted = output();

  // What the form was filled from. The title that is shown can be newer.
  private readonly formBase = signal<StudioGame | null>(null);
  readonly conflict = computed(
    () => !!this.formBase() && this.formBase()!.stateToken !== this.game().stateToken
  );
  readonly saving = signal(false);
  protected readonly sale = inject(StudioSale);
  /** Waits for an answer: does this save change who can open a live title? */
  protected readonly asking = signal<((yes: boolean) => void) | null>(null);
  protected readonly error = signal('');
  protected readonly inputDevices = INPUT_DEVICES;
  protected readonly displayModes = DISPLAY_MODES;
  protected readonly isGame = computed(() => this.game().kind === 'game');
  protected readonly label = computed(() => studioKind(this.game().kind));
  private readonly labelsOf = (game: StudioGame | null) =>
    this.instance.labels(game?.kind ?? 'game');
  protected form = listingForm(null, this.labelsOf(null));
  protected work = workForm();
  private destroyed = false;

  ngOnChanges(): void {
    const [base, game] = [this.formBase(), this.game()];
    if (game === base) return;
    this.answer(false);
    if (!base || (!this.changedFrom(base) && !this.saving())) this.accept(game);
    // A version was saved, or something else that isn't in this form.
    else if (!this.differs(listingForm(game, this.labelsOf(game)), workForm(game.work), base))
      this.formBase.set(game);
  }

  ngOnDestroy(): void {
    this.destroyed = true;
    this.answer(false);
  }

  /** Something was typed, or somebody else changed the same details. */
  hasEdits(): boolean {
    return this.conflict() || this.changedFrom(this.game());
  }

  /** Fills the form from the title, over what was typed. */
  accept(game: StudioGame): void {
    this.error.set('');
    this.formBase.set(game);
    this.form = listingForm(game, this.labelsOf(game));
    this.work = workForm(game.work);
  }

  // Carry only fields the editor actually changed. Access always starts from the latest listing.
  protected reviewEdits(game: StudioGame): void {
    const base = this.formBase();
    if (!base) return;
    const { audience: _, ...edits } = listingEdits(this.form, base, this.labelsOf(base));
    const work = workEdits(this.work, base.work);
    this.accept(game);
    this.work = { ...this.work, ...work };
    this.form = { ...this.form, ...edits };
  }

  /** Why the form can't be saved, or nothing. */
  issue(): string {
    const { title, suitability, contentNotes, paid, price } = this.form;
    if (this.conflict()) return 'Somebody else changed it. Look at the details first.';
    if (!title.trim()) return 'Enter a title.';
    if (suitability === 'mature' && !contentNotes.trim())
      return 'Describe the mature themes in the content notes.';
    const issue =
      (!this.isGame() && workIssue(this.work, this.game().kind)) ||
      priceIssue(paid, price, this.sale);
    // What is live closes for everyone as soon as it has a price, so the sale has to be possible.
    return issue || !paid || this.game().paid || !this.game().isPublished
      ? issue
      : this.saleIssue();
  }

  /** Why it can't be published as the form has it. */
  publishIssue(): string {
    return this.issue() || (this.form.paid ? this.saleIssue() : '');
  }

  private saleIssue(): string {
    return this.sale.blocks() || this.freePart();
  }

  /** The listing as this editor has it, including changes still waiting to be saved. */
  review() {
    const { title, description, suitability, contentNotes, paid } = this.form;
    return { title, description, suitability, contentNotes, paid, credits: this.work.credits };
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
  protected answer(yes: boolean): void {
    this.asking()?.(yes);
    this.asking.set(null);
  }

  protected choose(device: string, checked: boolean): void {
    const devices = this.form.inputDevices.filter((chosen) => chosen !== device);
    this.form.inputDevices = chosenOf(INPUT_DEVICES, checked ? [...devices, device] : devices).map(
      ({ key }) => key
    );
  }

  /** Saves the form. Null when it wasn't saved. */
  async save(): Promise<StudioGame | null> {
    const allowed = () =>
      this.canChange() && !this.issue() && !this.saving() && (this.isGame() || this.canWrite());
    const base = this.formBase();
    if (!base?.stateToken || !allowed() || this.asking()) return null;
    if (this.changesAccess(base)) {
      const agreed = await new Promise<boolean>((answer) => this.asking.set(answer));
      if (!agreed || !allowed()) return null;
    }
    this.saving.set(true);
    this.error.set('');
    try {
      const game = await firstValueFrom(
        this.http.put<StudioGame>(
          this.base(),
          {
            stateToken: base.stateToken,
            kind: base.kind,
            ...(!this.isGame() && { work: workBody(this.work) }),
            ...listingBody(this.form, base),
          },
          inlineErrors()
        )
      );
      if (this.destroyed) return null;
      this.accept(game);
      this.saved.emit(game);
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
    return this.differs(this.form, this.work, game);
  }
  private differs(form: ListingForm, work: WorkForm, game: StudioGame): boolean {
    return (
      Object.keys(listingEdits(form, game, this.labelsOf(game))).length > 0 ||
      Object.keys(workEdits(work, game.work)).length > 0
    );
  }
}
