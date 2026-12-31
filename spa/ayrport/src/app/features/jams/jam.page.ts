import { HttpClient } from '@angular/common/http';
import { Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { type Observable, firstValueFrom } from 'rxjs';
import { AuthService } from '@jagveerllc/platform/auth';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';
import { PageTitle } from '@jagveerllc/platform/shell';
import { ConfirmService, LoadErrorComponent, ShareButton } from '@jagveerllc/platform/ui';
import { TitleName } from '@/shared/titles/title-name';
import { CatalogTile } from '../works/catalog-tile';
import { type Jam, type JamDetails, type JamEntry, entriesOf, votesOf, whenOf } from './jam';
import { JamForm } from './jam-form';

/** A work jam: its theme and dates, the works in it, and entering, voting or the result, by its phase. */
@Component({
  selector: 'app-jam',
  imports: [
    CatalogTile,
    JamForm,
    LoadErrorComponent,
    RegionDatePipe,
    RouterLink,
    ShareButton,
    TitleName,
  ],
  template: `
    <section class="page wrap-anywhere">
      <a class="back" routerLink="/jams" i18n>Game jams</a>
      @if (error(); as error) {
        <app-load-error class="mt-5 block" [message]="error" (retry)="load()" />
      } @else if (details(); as details) {
        @let jam = details.jam;
        <header class="mast">
          <div class="min-w-0 flex-1">
            <h1 class="heavy giant" [appTitleName]="jam.title">{{ jam.title }}</h1>
            <p class="mt-4 text-fg-3" data-testid="jam-when">{{ when(jam) }}</p>
            @if (jam.theme) {
              <p class="title-lead mt-1" data-testid="jam-theme" i18n>Theme: {{ jam.theme }}</p>
            }
            @if (jam.phase === 'upcoming') {
              <p class="page-subtitle" i18n>The theme shows when the jam starts.</p>
            }
          </div>
          <div class="flex flex-wrap gap-2">
            <app-share-button [title]="jam.title" [url]="'/jams/' + jam.id" />
            @if (details.canManage && !editing()) {
              <button type="button" class="btn btn-secondary" (click)="editing.set(true)" i18n>
                Edit
              </button>
              <button type="button" class="btn btn-ghost" (click)="remove(jam)" i18n>Delete</button>
            }
          </div>
        </header>
        @if (editing()) {
          <app-jam-form
            class="mb-6"
            [jam]="jam"
            (saved)="editing.set(false); load()"
            (cancelled)="editing.set(false)"
          />
        }
        @if (jam.description) {
          <p class="mb-5 max-w-prose whitespace-pre-line text-fg-2">{{ jam.description }}</p>
        }
        <dl class="mb-8 flex flex-wrap gap-x-10 gap-y-3">
          <div>
            <dt class="text-fg-3" i18n="game jam|">Starts</dt>
            <dd>{{ jam.startsAt | regionDate: 'dateTime' }}</dd>
          </div>
          <div>
            <dt class="text-fg-3" i18n>Entries close</dt>
            <dd>{{ jam.endsAt | regionDate: 'dateTime' }}</dd>
          </div>
          <div>
            <dt class="text-fg-3" i18n>Voting ends</dt>
            <dd>{{ jam.votingEndsAt | regionDate: 'dateTime' }}</dd>
          </div>
        </dl>
        @if (jam.phase === 'open') {
          <section class="panel mb-8 p-5" aria-labelledby="jam-enter" data-testid="jam-enter">
            <h2 class="section-title" id="jam-enter" i18n>Enter a game</h2>
            <p class="mt-2 mb-5 max-w-prose text-fg-2" i18n>
              Make a new game for the theme and publish it for everyone. A workspace has one entry,
              and entering another game replaces it.
            </p>
            @if (!auth.isAuthenticated()) {
              <button type="button" class="btn btn-primary" (click)="auth.login()" i18n>
                Sign in to enter
              </button>
            } @else if (enterable().length) {
              <form
                class="flex flex-wrap items-end gap-3"
                (submit)="$event.preventDefault(); enter(work.value)"
              >
                <label class="min-w-0 text-sm font-medium">
                  <ng-container i18n>Your game</ng-container>
                  <select #work class="select mt-1 block max-w-full">
                    @for (option of enterable(); track option.id) {
                      <option [value]="option.id">{{ option.title }}</option>
                    }
                  </select>
                </label>
                <button type="submit" class="btn btn-primary" [disabled]="busy()" i18n>
                  Enter
                </button>
              </form>
            } @else {
              <a class="btn btn-secondary" routerLink="/studio" i18n>Publish a game</a>
            }
          </section>
        }
        @if (jam.phase !== 'upcoming') {
          <section aria-labelledby="jam-entries">
            <div class="mb-4 flex flex-wrap items-center justify-between gap-3">
              <h2 class="section-title" id="jam-entries">
                @if (jam.phase === 'over') {
                  <ng-container i18n>Result</ng-container>
                } @else {
                  {{ entries(details.entries.length) }}
                }
              </h2>
              @if (jam.phase === 'voting') {
                @if (auth.isAuthenticated()) {
                  <p class="text-sm text-fg-2" role="status" data-testid="votes-left">
                    {{ votesLeft() }}
                  </p>
                } @else {
                  <button type="button" class="btn btn-primary" (click)="auth.login()" i18n>
                    Sign in to vote
                  </button>
                }
              }
            </div>
            @if (details.entries.length) {
              <div class="tiles">
                @for (entry of details.entries; track entry.work.id) {
                  <app-catalog-tile [work]="entry.work">
                    @if (jam.phase === 'over') {
                      <p class="text-sm font-semibold" data-testid="jam-votes">
                        {{ votes(entry.votes ?? 0) }}
                        @if (entry.votes && entry.votes === most()) {
                          <span class="badge badge-accent ml-2" i18n>Winner</span>
                        }
                      </p>
                    } @else if (entry.mine) {
                      <p class="text-sm text-fg-2" i18n>From your workspace</p>
                    } @else if (jam.phase === 'voting' && auth.isAuthenticated()) {
                      <button
                        type="button"
                        class="btn mt-2 w-full"
                        [class.btn-primary]="entry.voted"
                        [class.btn-secondary]="!entry.voted"
                        [attr.aria-pressed]="entry.voted"
                        [disabled]="busy() || (!entry.voted && !details.votesLeft)"
                        (click)="vote(entry)"
                      >
                        {{ voteWord(entry) }}
                        <span class="sr-only" [attr.lang]="entry.work.language"
                          >&ngsp;{{ entry.work.title }}</span
                        >
                      </button>
                    }
                    @if (canLeave(entry)) {
                      <button
                        type="button"
                        class="btn btn-ghost btn-sm mt-2"
                        [disabled]="busy()"
                        (click)="leave(entry)"
                      >
                        <ng-container i18n>Take out of the jam</ng-container>
                        <span class="sr-only" [attr.lang]="entry.work.language"
                          >&ngsp;{{ entry.work.title }}</span
                        >
                      </button>
                    }
                  </app-catalog-tile>
                }
              </div>
            } @else {
              <p class="text-fg-2" i18n>No game has been entered.</p>
            }
          </section>
        }
      } @else {
        <p class="mt-5 text-fg-2" role="status" i18n>Loading…</p>
      }
    </section>
  `,
})
export class JamPage {
  private readonly http = inject(HttpClient);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly confirm = inject(ConfirmService);
  private readonly title = inject(PageTitle);
  protected readonly auth = inject(AuthService);
  private readonly params = toSignal(this.route.paramMap, {
    initialValue: this.route.snapshot.paramMap,
  });
  private readonly url = computed(
    () => `/api/jams/${encodeURIComponent(this.params().get('jamId') ?? '')}`
  );
  protected readonly details = signal<JamDetails | null>(null);
  protected readonly error = signal('');
  protected readonly editing = signal(false);
  protected readonly busy = signal(false);
  protected readonly when = whenOf;
  protected readonly entries = entriesOf;
  protected readonly votes = votesOf;
  protected readonly voteWord = ({ voted }: JamEntry) =>
    voted ? $localize`Voted` : $localize`Vote`;
  /** What they can enter that isn't in it yet. */
  protected readonly enterable = computed(() => {
    const entered = new Set(this.details()?.entries.map((entry) => entry.work.id));
    return (this.details()?.enterable ?? []).filter((work) => !entered.has(work.id));
  });
  protected readonly votesLeft = computed(() => {
    const left = this.details()?.votesLeft ?? 0;
    if (left === 0) return $localize`You have used your votes.`;
    return left === 1
      ? $localize`You have 1 vote left.`
      : $localize`You have ${left}:count: votes left.`;
  });
  protected readonly most = computed(() =>
    Math.max(0, ...(this.details()?.entries.map((entry) => entry.votes ?? 0) ?? []))
  );
  private request = 0;

  constructor() {
    effect(() => {
      this.url();
      this.auth.userId();
      untracked(() => {
        this.details.set(null);
        this.editing.set(false);
        void this.load();
      });
    });
  }

  protected async load(): Promise<void> {
    const request = ++this.request;
    this.error.set('');
    try {
      const details = await firstValueFrom(this.http.get<JamDetails>(this.url(), inlineErrors()));
      if (request !== this.request) return;
      this.details.set(details);
      this.title.set(details.jam.title);
    } catch (failure) {
      if (request === this.request)
        this.error.set(
          errorMessage(failure, { 404: $localize`This game jam doesn’t exist any more.` })
        );
    }
  }

  /** An editor changes their entry while the jam takes entries; an operator can take any work out. */
  protected canLeave({ work }: JamEntry): boolean {
    const details = this.details()!;
    return details.canManage || details.enterable.some((mine) => mine.id === work.id);
  }

  protected enter(workId: string): Promise<void> {
    return this.change(this.http.put(`${this.url()}/entries/${workId}`, null));
  }

  protected leave({ work }: JamEntry): Promise<void> {
    return this.change(this.http.delete(`${this.url()}/entries/${work.id}`));
  }

  protected vote({ work, voted }: JamEntry): Promise<void> {
    const url = `${this.url()}/votes/${work.id}`;
    return this.change(voted ? this.http.delete(url) : this.http.put(url, null));
  }

  protected async remove(jam: Jam): Promise<void> {
    const confirmed = await this.confirm.ask({
      title: $localize`Delete this game jam?`,
      message: $localize`Its entries and votes are deleted too. The games stay.`,
      confirmLabel: $localize`Delete`,
    });
    if (!confirmed) return;
    try {
      await firstValueFrom(this.http.delete(`/api/jams/${jam.id}`));
      await this.router.navigateByUrl('/jams');
    } catch {
      /* The error interceptor says why. */
    }
  }

  private async change(request: Observable<unknown>): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    try {
      await firstValueFrom(request);
    } catch {
      /* The error interceptor says why; what changed meanwhile shows below. */
    }
    await this.load();
    this.busy.set(false);
  }
}
