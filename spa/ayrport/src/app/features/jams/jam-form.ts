import { HttpClient } from '@angular/common/http';
import { Component, inject, input, linkedSignal, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import type { Jam } from './jam';

/** `2026-12-22T18:30`, as a `datetime-local` field has it: in the time zone of this device. */
function localTime(value: string | undefined): string {
  if (!value) return '';
  const date = new Date(value);
  return new Date(date.getTime() - date.getTimezoneOffset() * 60_000).toISOString().slice(0, 16);
}

/** An operator's form for a new work jam, or for the one it gets. */
@Component({
  selector: 'app-jam-form',
  imports: [FormsModule],
  host: { class: 'block' },
  template: `
    <form class="panel space-y-4 p-5" (ngSubmit)="save()" data-testid="jam-form">
      <label class="block text-sm font-medium">
        <ng-container i18n>Title</ng-container>
        <input
          class="input mt-1 w-full"
          name="title"
          required
          maxlength="80"
          [(ngModel)]="draft().title"
        />
      </label>
      <label class="block text-sm font-medium">
        <ng-container i18n>Theme</ng-container>
        <input
          class="input mt-1 w-full"
          name="theme"
          required
          maxlength="160"
          aria-describedby="jam-theme-hint"
          [(ngModel)]="draft().theme"
        />
      </label>
      <p id="jam-theme-hint" class="text-sm text-fg-2" i18n>
        Everyone else sees the theme when the jam starts.
      </p>
      <label class="block text-sm font-medium">
        <ng-container i18n>Rules and details (optional)</ng-container>
        <textarea
          class="input mt-1 min-h-28 w-full"
          name="description"
          maxlength="2000"
          [(ngModel)]="draft().description"
        ></textarea>
      </label>
      <div class="grid gap-4 sm:grid-cols-3">
        <label class="block text-sm font-medium">
          <ng-container i18n="game jam|">Starts</ng-container>
          <input
            class="input mt-1 w-full"
            type="datetime-local"
            name="startsAt"
            required
            aria-describedby="jam-zone"
            [(ngModel)]="draft().startsAt"
          />
        </label>
        <label class="block text-sm font-medium">
          <ng-container i18n>Entries close</ng-container>
          <input
            class="input mt-1 w-full"
            type="datetime-local"
            name="endsAt"
            required
            aria-describedby="jam-zone"
            [min]="draft().startsAt"
            [(ngModel)]="draft().endsAt"
          />
        </label>
        <label class="block text-sm font-medium">
          <ng-container i18n>Voting ends</ng-container>
          <input
            class="input mt-1 w-full"
            type="datetime-local"
            name="votingEndsAt"
            required
            aria-describedby="jam-zone"
            [min]="draft().endsAt"
            [(ngModel)]="draft().votingEndsAt"
          />
        </label>
      </div>
      <p id="jam-zone" class="text-sm text-fg-2" i18n>Times are in this time zone: {{ zone }}</p>
      <div class="flex flex-wrap gap-3">
        <button type="submit" class="btn btn-primary" [disabled]="busy()">
          @if (jam()) {
            <ng-container i18n>Save</ng-container>
          } @else {
            <ng-container i18n>Create game jam</ng-container>
          }
        </button>
        <button type="button" class="btn btn-ghost" (click)="cancelled.emit()" i18n>Cancel</button>
      </div>
    </form>
  `,
})
export class JamForm {
  private readonly http = inject(HttpClient);
  readonly jam = input<Jam | null>(null);
  readonly saved = output<Jam>();
  readonly cancelled = output<void>();
  protected readonly busy = signal(false);
  protected readonly zone = Intl.DateTimeFormat().resolvedOptions().timeZone;
  protected readonly draft = linkedSignal(() => {
    const jam = this.jam();
    return {
      title: jam?.title ?? '',
      theme: jam?.theme ?? '',
      description: jam?.description ?? '',
      startsAt: localTime(jam?.startsAt),
      endsAt: localTime(jam?.endsAt),
      votingEndsAt: localTime(jam?.votingEndsAt),
    };
  });

  protected async save(): Promise<void> {
    if (this.busy()) return;
    const { startsAt, endsAt, votingEndsAt, ...text } = this.draft();
    if (!startsAt || !endsAt || !votingEndsAt) return;
    this.busy.set(true);
    try {
      const body = {
        ...text,
        startsAt: new Date(startsAt).toISOString(),
        endsAt: new Date(endsAt).toISOString(),
        votingEndsAt: new Date(votingEndsAt).toISOString(),
      };
      const jam = this.jam();
      this.saved.emit(
        await firstValueFrom(
          jam
            ? this.http.put<Jam>(`/api/jams/${jam.id}`, body)
            : this.http.post<Jam>('/api/jams', body)
        )
      );
    } catch {
      /* The error interceptor says why. */
    } finally {
      this.busy.set(false);
    }
  }
}
