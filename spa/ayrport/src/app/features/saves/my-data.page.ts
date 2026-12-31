import { Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { AuthService } from '@jagveerllc/platform/auth';
import { APP_CONFIG, Instance } from '@/core/instance';
import { problemCode } from '@jagveerllc/platform/http';
import { ToastService } from '@jagveerllc/platform/ui';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { ConfirmDialogComponent } from '@jagveerllc/platform/ui';
import type { DeletedData } from '@/api/types';
import { PlayerDataApi } from './player-data-api';
import { formatNumber } from '@jagveerllc/platform/i18n';

/**
 * `/me/data`: what Ayrport keeps about the signed-in person, and deleting all of it. The person types
 * their email address (or, without one, their user id) and confirms in the shared dialog. Only Ayrport's own data
 * goes: the account, workspaces and memberships are managed in the account center, which the page links.
 */
@Component({
  selector: 'app-my-data',
  imports: [FormsModule, RouterLink, ConfirmDialogComponent],
  template: `
    <section class="page">
      <div class="page-header">
        <div>
          <h1 class="page-title" i18n>Your Ayrport data</h1>
          <p class="page-subtitle" i18n>
            What {{ appName }} keeps about you, and how to delete it.
          </p>
        </div>
      </div>

      @if (done(); as result) {
        <div class="card" data-testid="data-deleted" role="status">
          <h2 class="section-title" i18n>Your {{ appName }} data was deleted</h2>
          <p class="mt-2 text-sm text-fg-2">{{ summary(result) }}</p>
          <p class="mt-3 text-sm text-fg-2" i18n>
            Your account, your workspaces and their members are managed in your account, not here.
            If you use {{ appName }} again, it starts afresh.
          </p>
          <div class="mt-5 flex flex-wrap gap-2">
            @if (workspaces.accountUrl('account'); as account) {
              <a [href]="account" class="btn btn-secondary" data-testid="account-link" i18n
                >Manage your account</a
              >
            }
            <button type="button" class="btn btn-primary" (click)="signOut()" i18n>Sign out</button>
            <a routerLink="/" class="btn btn-ghost" i18n>Back to home</a>
          </div>
        </div>
      } @else {
        @if (works) {
          <section class="card mb-6" aria-labelledby="names-title" data-testid="player-names">
            <h2 id="names-title" class="section-title" i18n>Your name in games</h2>
            <p class="mt-2 text-sm text-fg-2" i18n>
              A game can call you by your name, and show it beside your scores, only after you said
              yes to that game. Your answer is on its page, where you can change it. Without a yes
              you are Anonymous there.
            </p>
            <button
              type="button"
              class="btn btn-secondary mt-4 h-auto min-h-11 max-w-full py-2 whitespace-normal"
              [disabled]="takingBack()"
              (click)="takeNamesBack()"
              i18n
            >
              Take my name back everywhere
            </button>
          </section>
          <section class="card mb-6">
            <h2 class="section-title" i18n>Your saves</h2>
            <p class="mt-2 text-sm text-fg-2" i18n>
              Download or delete your cloud saves, per game or all at once, on
              <a routerLink="/me/saves" class="link">My saves</a>. Download them before deleting
              your data if you might want them back.
            </p>
          </section>
        }

        <section class="card border-danger-fg/25" aria-labelledby="delete-data-title">
          <h2 id="delete-data-title" class="section-title" i18n>Delete my {{ appName }} data</h2>
          <p class="mt-2 text-sm text-fg-2" i18n>This deletes, at once and for good:</p>
          <ul class="mt-2 list-disc space-y-1 pl-5 text-sm text-fg-2">
            @if (works) {
              <li i18n>
                your cloud saves, game preferences, scores and achievements, your likes, and the
                games you recently played
              </li>
            }
            <li i18n>your comments, bookmarks and collections, and the API keys you made</li>
            <li i18n>your answers about your name, and notification read history</li>
            <li i18n>your jam votes and completed Explore challenges</li>
            @if (works) {
              <li i18n>your place and your messages in game rooms</li>
            }
            <li i18n>titles shared with you, and invitations sent to you</li>
          </ul>
          <p class="mt-3 text-sm text-fg-2" i18n>
            Reports you sent and your settings belong to your account and stay when you clear this
            data. Your account, your workspaces and their members are managed in your account;
            delete them there.
          </p>
          @if (accountLink(); as href) {
            <a
              [href]="href"
              class="link mt-2 inline-block text-sm"
              data-testid="manage-account"
              i18n
              >Manage your account</a
            >
          }

          <form class="mt-6" (ngSubmit)="confirming.set(true)">
            <label for="confirm-identity" class="label">
              @if (email) {
                <ng-container i18n>To confirm, type your email address:</ng-container>&ngsp;
              } @else {
                <ng-container i18n>To confirm, type your user ID:</ng-container>&ngsp;
              }
              <span class="font-mono">{{ expected }}</span>
            </label>
            <input
              id="confirm-identity"
              name="confirm"
              type="text"
              class="input mt-2 max-w-md"
              autocomplete="off"
              spellcheck="false"
              [(ngModel)]="typed"
              [attr.aria-invalid]="mismatch() ? 'true' : null"
              aria-describedby="confirm-help"
            />
            <p id="confirm-help" class="mt-2 text-xs text-fg-3">
              @if (mismatch()) {
                <span class="text-danger-fg" role="alert">{{ mismatch() }}</span>
              } @else {
                <ng-container i18n>This can't be undone.</ng-container>
              }
            </p>
            <button
              type="submit"
              class="btn btn-danger mt-4"
              [disabled]="!matches() || busy()"
              data-testid="delete-my-data"
              i18n
            >
              Delete my data
            </button>
          </form>
        </section>
      }

      @if (confirming()) {
        <app-confirm-dialog
          [title]="question"
          message="Your saves, shares and anything else listed are deleted at once. This can't be undone."
          i18n-message
          confirmLabel="Delete my data"
          i18n-confirmLabel
          [busy]="busy()"
          (confirmed)="deleteData()"
          (cancelled)="confirming.set(false)"
        />
      }
    </section>
  `,
})
export class MyDataPage {
  private readonly auth = inject(AuthService);
  protected readonly workspaces = inject(WorkspaceService);
  private readonly api = inject(PlayerDataApi);
  private readonly instance = inject(Instance);
  protected readonly works = this.instance.opens;
  private readonly toast = inject(ToastService);

  protected readonly appName = inject(APP_CONFIG).app.name;
  protected readonly question = $localize`Delete all your ${this.appName}:appName: data?`;
  protected readonly accountLink = computed(() => this.workspaces.accountUrl('account'));
  protected readonly confirming = signal(false);
  protected readonly busy = signal(false);
  protected readonly takingBack = signal(false);
  protected readonly mismatch = signal('');
  protected readonly done = signal<DeletedData | null>(null);
  private readonly typedValue = signal('');

  protected get email(): string | null {
    return this.auth.email();
  }

  /** What the person types: their email address, else their user id (subject). */
  protected get expected(): string {
    return this.auth.email() ?? this.auth.userId() ?? '';
  }

  protected get typed(): string {
    return this.typedValue();
  }

  protected set typed(value: string) {
    this.typedValue.set(value);
    this.mismatch.set('');
  }

  protected readonly matches = computed(() => {
    const typed = this.typedValue().trim();
    const email = this.auth.email();
    return (
      typed.length > 0 &&
      ((email !== null && typed.toLowerCase() === email.toLowerCase()) ||
        typed === this.auth.userId())
    );
  });

  protected signOut(): void {
    void this.auth.logout();
  }

  protected async takeNamesBack(): Promise<void> {
    this.takingBack.set(true);
    try {
      await firstValueFrom(this.api.takeNamesBack());
      this.toast.success($localize`No game shows your name now.`);
    } catch {
      this.toast.error($localize`Your name could not be taken back. Please try again.`);
    } finally {
      this.takingBack.set(false);
    }
  }

  protected async deleteData(): Promise<void> {
    if (this.busy() || !this.matches()) return;
    this.busy.set(true);
    try {
      const result = await firstValueFrom(this.api.deleteMyData(this.typedValue().trim()));
      // What the app remembers of the old workspaces is gone with them; nothing is loaded again until the person
      // uses the studio, which then starts afresh.
      this.workspaces.clear();
      this.done.set(result);
      this.toast.success($localize`Your ${this.appName}:appName: data was deleted.`);
    } catch (error) {
      if (problemCode(error) === 'confirmation-mismatch') {
        this.mismatch.set($localize`That doesn’t match. Type it exactly as shown.`);
      } else {
        this.toast.error(
          $localize`Your data could not be deleted. Nothing was changed; please try again.`
        );
      }
    } finally {
      this.confirming.set(false);
      this.busy.set(false);
    }
  }

  protected summary({ deleted }: DeletedData): string {
    const parts = [
      deleted.saves && $localize`Saves removed: ${formatNumber(deleted.saves)}:count:.`,
      deleted.playGrants &&
        $localize`Titles no longer shared with you: ${formatNumber(deleted.playGrants)}:count:.`,
    ].filter(Boolean);
    return parts.join(' ') || $localize`Nothing was left to remove.`;
  }
}
