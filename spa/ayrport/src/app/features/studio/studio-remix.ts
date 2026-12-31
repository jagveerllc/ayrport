import { HttpClient } from '@angular/common/http';
import { Component, OnChanges, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { ConfirmDialogComponent } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import { Instance } from '@/core/instance';
import { RemixOffer, type Offer } from '../remixes/offer';
import type { StudioWork } from './studio-work';

interface OwnerPreview {
  offer: Offer | null;
  /** The names of the files that a copy gets. */
  files?: string[] | null;
  /** May refer to a previous release, or one that is no longer eligible. */
  activeGrantId: string | null;
}

@Component({
  selector: 'app-studio-remix',
  imports: [ConfirmDialogComponent, FormsModule, RemixOffer],
  host: { class: 'card mb-6 block' },
  template: `
    <div class="flex flex-wrap items-center justify-between gap-3">
      <div>
        <h2 class="section-title">Community remixes</h2>
        <p class="mt-1 text-sm text-fg-2" role="status">
          @if (busy()) {
            Checking the offer…
          } @else if (withdrawn()) {
            Offer withdrawn. Authorized copies keep their terms.
          } @else if (hasGrant()) {
            This title has a remix offer. Only the approved release can be copied.
          } @else {
            You can invite other creators to adapt one published version.
          }
        </p>
      </div>
      @if (enabled || hasGrant()) {
        <button
          type="button"
          class="btn btn-secondary min-h-11"
          [disabled]="busy()"
          [attr.aria-expanded]="!!preview()"
          (click)="preview() ? clear() : check()"
        >
          {{ preview() ? 'Close review' : hasGrant() ? 'Manage offer' : 'Review remix offer' }}
        </button>
      }
    </div>
    @if (preview(); as data) {
      <div class="mt-4 grid max-w-2xl gap-4 border-t border-line pt-3">
        @if (data.offer; as item) {
          <p>
            <strong>{{ item.title }}</strong> · Current public release
          </p>
          <app-remix-offer [offer]="item" />
          @if (data.files; as files) {
            <details class="box px-4 text-sm">
              <summary class="cursor-pointer py-3 font-medium">Files that a copy gets</summary>
              <ul class="mb-4 grid gap-1 font-mono text-xs wrap-anywhere">
                @for (file of files; track file) {
                  <li>{{ file }}</li>
                }
              </ul>
            </details>
          }
          @if (!data.activeGrantId && !item.grantId && enabled) {
            <label class="text-sm font-medium">
              Required public credit
              <input
                type="text"
                class="input mt-2"
                maxlength="120"
                required
                [disabled]="busy()"
                [(ngModel)]="credit"
                (ngModelChange)="confirmed = false"
              />
            </label>
            <label class="flex min-h-11 items-start gap-3 text-sm">
              <input
                class="checkbox mt-0.5"
                type="checkbox"
                [disabled]="busy()"
                [(ngModel)]="confirmed"
              />
              I have the right to share every listed component under these terms. I understand that
              withdrawing this offer lets existing authorized copies continue.
            </label>
            <button
              type="button"
              class="btn btn-primary min-h-11 justify-self-start"
              [disabled]="busy() || !confirmed || !credit.trim()"
              (click)="invite()"
            >
              Offer this release in Explore
            </button>
          }
        } @else if (!data.activeGrantId) {
          <p class="text-sm text-fg-2">
            This release cannot be offered for remix. Only free public artifacts for general
            audiences with eligible source files may be shared.
          </p>
        }
        @if (data.activeGrantId) {
          @if (data.activeGrantId !== data.offer?.grantId) {
            <p class="text-sm text-fg-2">
              The existing offer is unavailable for new copies. Withdraw it before offering another
              release.
            </p>
          }
          <button
            type="button"
            class="btn btn-secondary min-h-11 justify-self-start"
            [disabled]="busy()"
            (click)="asking.set(true)"
          >
            Withdraw offer
          </button>
        }
      </div>
    }
    @if (error()) {
      <p class="mt-3 text-sm text-danger-fg" role="alert">{{ error() }}</p>
    }
    @if (asking()) {
      <app-confirm-dialog
        title="Withdraw the remix offer?"
        message="This stops new copies. Existing authorized copies remain available under the terms their editors accepted."
        confirmLabel="Withdraw offer"
        (confirmed)="withdraw()"
        (cancelled)="asking.set(false)"
      />
    }
  `,
})
export class StudioRemix implements OnChanges {
  readonly base = input.required<string>();
  readonly work = input.required<StudioWork>();
  private readonly http = inject(HttpClient);
  protected readonly enabled = inject(Instance).remixesEnabled;
  protected readonly preview = signal<OwnerPreview | null>(null);
  protected readonly busy = signal(false);
  protected readonly asking = signal(false);
  protected readonly hasGrant = signal(false);
  protected readonly withdrawn = signal(false);
  protected readonly error = signal('');
  protected credit = '';
  protected confirmed = false;

  ngOnChanges() {
    this.clear();
    this.hasGrant.set(!!this.work().hasRemixGrant);
    this.withdrawn.set(false);
  }

  protected clear() {
    this.asking.set(false);
    this.error.set('');
    this.confirmed = false;
    this.preview.set(null);
  }

  protected check() {
    return this.perform(() =>
      firstValueFrom(this.http.get<OwnerPreview>(this.base() + '/remix', inlineErrors()))
    );
  }

  protected invite() {
    const data = this.preview();
    const credit = this.credit.trim();
    if (
      !this.enabled ||
      !data?.offer ||
      data.activeGrantId ||
      data.offer.grantId ||
      !this.confirmed ||
      !credit
    )
      return;
    const { releaseId, digest, termsVersion, terms } = data.offer;
    return this.perform(() =>
      firstValueFrom(
        this.http.post<OwnerPreview>(
          this.base() + '/remix',
          { releaseId, digest, termsVersion, terms, credit, rightsConfirmed: true },
          inlineErrors()
        )
      )
    );
  }

  protected withdraw() {
    const grantId = this.preview()?.activeGrantId;
    if (!grantId || !this.asking()) return;
    return this.perform(async () => {
      await firstValueFrom(
        this.http.delete(this.base() + '/remix', { ...inlineErrors(), params: { grantId } })
      );
      return null;
    });
  }

  private async perform(action: () => Promise<OwnerPreview | null>) {
    if (this.busy()) return;
    const work = this.work();
    this.busy.set(true);
    this.clear();
    try {
      const result = await action();
      if (work !== this.work()) return;
      this.preview.set(result);
      this.hasGrant.set(!!result?.activeGrantId);
      this.withdrawn.set(!result);
      this.credit = result?.offer?.credit ?? '';
    } catch (error) {
      this.error.set(errorMessage(error) + ' Check the offer again before making changes.');
    } finally {
      this.busy.set(false);
    }
  }
}
