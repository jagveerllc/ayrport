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
import { type ListingForm, listingBody, listingEdits, listingForm } from './listing-form';
import { type Audience, type StudioWork, WORDS } from './studio-work';
import { StudioLabelsComponent } from './studio-labels';
import { StudioPriceComponent, accessText, priceIssue } from './studio-price';
import { StudioSale } from './studio-sale';

/**
 * Who may open a title, what it costs and what else Ayrport keeps about it. The page saves it. When a colleague changes the same details
 * while somebody types, the form keeps what was typed and asks what to do with it.
 */
@Component({
  selector: 'app-studio-details',
  imports: [ConfirmDialogComponent, FormsModule, StudioLabelsComponent, StudioPriceComponent],
  template: `
    <form id="details-form" class="card grid min-w-0 gap-5" (ngSubmit)="submitted.emit()">
      <div>
        <h2 class="section-title">Price and audience</h2>
        @if (work().isPublished && !work().isHidden) {
          <p class="mt-2 text-sm text-fg-2">What you save here is live at once.</p>
        }
      </div>
      <div id="audience" tabindex="-1" class="grid scroll-mt-24 gap-5 focus:outline-none">
        @if (!work().remixCredit) {
          <app-studio-price
            [item]="work()"
            [disabled]="saving()"
            [missing]="form.paid ? freePart() : ''"
            [(paid)]="form.paid"
            [(text)]="form.price"
          />
        }
        @if (form.paid) {
          <p class="text-sm text-fg-2">
            Everyone can find it. Only people who buy it can open the full {{ label }}.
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
      <app-studio-labels [disabled]="saving() || !canWrite()" [(labels)]="form.labels" />
      @if (!work().remixCredit) {
        <div>
          <label for="support-url" class="block text-sm font-medium text-fg">Support link</label>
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
            A shop or another page of yours. The {{ label }}'s page links to it and names the site.
          </p>
        </div>
      }
      @if (conflict()) {
        <div class="notice notice-info flex-col" role="alert">
          <p>
            <strong>This {{ label }} changed.</strong> Your edits are still here.
          </p>
          <p>{{ work().title }} · {{ work().isPublished ? 'Published' : 'Draft' }}</p>
          <p>
            Keep your edited fields or discard them. Both options use the latest audience. Check who
            can open it before saving.
          </p>
          <div class="flex flex-wrap gap-2">
            <button
              type="button"
              class="btn btn-secondary"
              (click)="reviewEdits(work())"
              [disabled]="saving()"
            >
              Keep my edits
            </button>
            <button
              type="button"
              class="btn btn-ghost"
              (click)="accept(work())"
              [disabled]="saving()"
            >
              Discard my edits
            </button>
          </div>
        </div>
      } @else if (changesAccess(work())) {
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
  readonly work = input.required<StudioWork>();
  /** The workspace is a Team, so its members can be the audience. */
  readonly team = input(false);
  readonly canChange = input(false);
  /** This Ayrport takes changes of this kind of title. */
  readonly canWrite = input(true);
  /** What the free part of it still misses before it can be sold. */
  readonly freePart = input('');
  /** Reads the title again. Null when something newer replaced the answer. */
  readonly reread = input.required<() => Promise<StudioWork | null>>();
  readonly saved = output<StudioWork>();
  /** Enter was pressed in the form. */
  readonly submitted = output();

  // What the form was filled from. The title that is shown can be newer.
  private readonly formBase = signal<StudioWork | null>(null);
  readonly conflict = computed(
    () => !!this.formBase() && this.formBase()!.stateToken !== this.work().stateToken
  );
  readonly saving = signal(false);
  protected readonly sale = inject(StudioSale);
  /** Waits for an answer: does this save change who can open a live title? */
  protected readonly asking = signal<((yes: boolean) => void) | null>(null);
  protected readonly error = signal('');
  protected readonly label = WORDS.name;
  private readonly known = this.instance.labels;
  form = listingForm(null, this.known);
  private destroyed = false;

  ngOnChanges(): void {
    const [base, work] = [this.formBase(), this.work()];
    if (work === base) return;
    this.answer(false);
    if (!base || (!this.changedFrom(base) && !this.saving())) this.accept(work);
    // A version was saved, or something else that isn't in this form.
    else if (!this.differs(listingForm(work, this.known), base)) this.formBase.set(work);
  }

  ngOnDestroy(): void {
    this.destroyed = true;
    this.answer(false);
  }

  /** Something was typed, or somebody else changed the same details. */
  hasEdits(): boolean {
    return this.conflict() || this.changedFrom(this.work());
  }

  /** Fills the form from the title, over what was typed. */
  accept(work: StudioWork): void {
    this.error.set('');
    this.formBase.set(work);
    this.form = listingForm(work, this.known);
  }

  // Carry only fields the editor actually changed. Access always starts from the latest listing.
  protected reviewEdits(work: StudioWork): void {
    const base = this.formBase();
    if (!base) return;
    const { audience: _, ...edits } = listingEdits(this.form, base, this.known);
    this.accept(work);
    this.form = { ...this.form, ...edits };
  }

  /** Why the form can't be saved, or nothing. */
  issue(): string {
    const { paid, price } = this.form;
    if (this.conflict()) return 'Somebody else changed it. Look at the details first.';
    const issue = priceIssue(paid, price, this.sale);
    // What is live closes for everyone as soon as it has a price, so the sale has to be possible.
    return issue || !paid || this.work().paid || !this.work().isPublished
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

  /** Who can open it as the form has it. A sale is open to everyone, and only buyers get all of it. */
  audience(): Audience {
    return this.form.paid ? 'Public' : this.form.audience;
  }

  /** What it costs and who can open it, as the form has it. */
  access(): string {
    const { paid, price, audience } = this.form;
    return accessText(paid, price, audience);
  }

  protected changesAccess(work: StudioWork): boolean {
    return (
      work.isPublished &&
      (this.form.paid !== !!work.paid || (!this.form.paid && this.form.audience !== work.audience))
    );
  }
  protected accessChange(): string {
    return `This changes as soon as you save. ${this.access()}`;
  }
  protected answer(yes: boolean): void {
    this.asking()?.(yes);
    this.asking.set(null);
  }

  /** Saves the form. Null when it wasn't saved. */
  async save(): Promise<StudioWork | null> {
    const allowed = () => this.canChange() && !this.issue() && !this.saving() && this.canWrite();
    const base = this.formBase();
    if (!base?.stateToken || !allowed() || this.asking()) return null;
    if (this.changesAccess(base)) {
      const agreed = await new Promise<boolean>((answer) => this.asking.set(answer));
      if (!agreed || !allowed()) return null;
    }
    this.saving.set(true);
    this.error.set('');
    try {
      const work = await firstValueFrom(
        this.http.put<StudioWork>(
          this.base(),
          {
            stateToken: base.stateToken,
            ...listingBody(this.form, base),
          },
          inlineErrors()
        )
      );
      if (this.destroyed) return null;
      this.accept(work);
      this.saved.emit(work);
      return work;
    } catch (error) {
      if (
        error instanceof HttpErrorResponse &&
        error.status === 409 &&
        error.error?.code === 'work-conflict'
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
          `You no longer have access to edit this ${this.label}. Your changes have not been saved.`
        );
      } else {
        this.error.set(errorMessage(error));
      }
    } finally {
      this.saving.set(false);
    }
    return null;
  }

  private changedFrom(work: StudioWork): boolean {
    return this.differs(this.form, work);
  }
  private differs(form: ListingForm, work: StudioWork): boolean {
    return Object.keys(listingEdits(form, work, this.known)).length > 0;
  }
}
