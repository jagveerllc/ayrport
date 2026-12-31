import { Component, DOCUMENT, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { errorMessage } from '@jagveerllc/platform/http';
import { firstValueFrom, forkJoin } from 'rxjs';
import { AuthService } from '@jagveerllc/platform/auth';
import { LoadErrorComponent, ToastService } from '@jagveerllc/platform/ui';
import type { ReceivedShareInvitation, SharedTitle } from '@/api/types';
import { workPath } from '@/features/works/work-view';
import { SharingApi } from './sharing-api';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';

/** Where a link's token waits for the person to sign in, per invitation: this tab only. */
const TOKEN_KEY = 'ayrport.share.';

/**
 * `/shares`: titles that someone shared with the signed-in person: invitations to their verified email address, to
 * accept or decline, and what they accepted. It is also where a share link lands, `/shares/:invitationId#token=…`:
 * the token is in the fragment, so it never reaches a server log; the page keeps it in this tab's session storage,
 * takes it out of the address bar, and asks signed-out visitors to sign in before they answer. Accepting needs the
 * link and that verified address; the person then plays the work with their own account.
 */
@Component({
  selector: 'app-share-invitations-page',
  standalone: true,
  imports: [LoadErrorComponent, RegionDatePipe, RouterLink],
  template: `
    <div class="page">
      <div class="page-narrow">
        <div class="page-header">
          <div>
            <h1 class="page-title" i18n>Shared with you</h1>
            <p class="page-subtitle" i18n>
              Titles people shared with you, and invitations waiting.
            </p>
          </div>
        </div>

        @if (auth.loading() || loading()) {
          <div class="flex justify-center py-12" role="status">
            <div class="spinner text-accent-fg" aria-hidden="true"></div>
            <span class="sr-only" i18n>Loading…</span>
          </div>
        } @else if (!auth.isAuthenticated()) {
          <div class="card" data-testid="share-sign-in">
            <p class="text-fg-2">
              @if (invitationId()) {
                <ng-container i18n
                  >Sign in to open this invitation. Use the account with the email address the
                  invitation was sent to; if you don't have one yet, create it when you sign
                  in.</ng-container
                >
              } @else {
                <ng-container i18n>Sign in to see what people shared with you.</ng-container>
              }
            </p>
            <button type="button" class="btn btn-primary mt-5" (click)="signIn()" i18n>
              Sign in
            </button>
          </div>
        } @else if (error(); as message) {
          <app-load-error [message]="message" (retry)="load()" />
        } @else {
          @if (invitationId() && !linked()) {
            <div class="card mb-6" data-testid="link-not-listed">
              <h2 class="section-title" i18n>This invitation isn't waiting for you</h2>
              <p class="mt-2 text-sm text-fg-2" i18n>
                It may have been sent to another email address{{ signedInAs() }}, or it was already
                used, withdrawn, or has expired. Sign in with the verified address it was sent to,
                or ask for a new link.
              </p>
              @if (token()) {
                <button
                  type="button"
                  class="btn btn-secondary mt-4"
                  [disabled]="busy()"
                  (click)="acceptLinked()"
                  i18n
                >
                  Try it anyway
                </button>
              }
            </div>
          }
          @if (invitations().length === 0 && shared().length === 0) {
            <div class="panel empty-state" data-testid="no-shares">
              <p class="empty-title" i18n>Nothing shared with you yet</p>
              <p class="empty-text" i18n>
                When someone shares a title with you, open the link they send you. Invitations sent
                to your verified email address also show up here.
              </p>
            </div>
          }
          @if (invitations().length) {
            <h2 class="section-title mb-3" i18n>Invitations</h2>
            <div class="card-flush mb-8">
              @for (invitation of invitations(); track invitation.id) {
                <div
                  class="list-row flex-wrap justify-between"
                  [class.ring-1]="invitation.id === invitationId()"
                  [class.ring-accent-fg]="invitation.id === invitationId()"
                  [attr.data-testid]="'share-' + invitation.id"
                >
                  <div class="min-w-0">
                    <p class="text-sm text-fg" i18n>
                      An invitation to
                      <span class="font-semibold" [attr.lang]="invitation.language">{{
                        invitation.workTitle
                      }}</span>
                    </p>
                    <p class="text-xs text-fg-3">
                      @if (invitation.invitedBy) {
                        <ng-container i18n>From {{ invitation.invitedBy }}</ng-container> ·
                      }
                      <ng-container i18n>Sent to {{ invitation.email }}</ng-container> ·
                      @if (expired(invitation)) {
                        <ng-container i18n
                          >Expired {{ invitation.expiresAt | regionDate }}</ng-container
                        >
                      } @else {
                        <ng-container i18n
                          >Expires {{ invitation.expiresAt | regionDate }}</ng-container
                        >
                      }
                      @if (invitation.accessExpiresAt) {
                        ·
                        <ng-container i18n
                          >Access until {{ invitation.accessExpiresAt | regionDate }}</ng-container
                        >
                      }
                    </p>
                    @if (expired(invitation)) {
                      @if (invitation.askedAt) {
                        <p class="mt-1 text-xs text-fg-2" data-testid="asked" i18n>
                          You asked for a new invitation. When it is renewed, the link you were sent
                          works again.
                        </p>
                      }
                    } @else if (!tokenFor(invitation)) {
                      <p class="mt-1 text-xs text-fg-3" data-testid="needs-link" i18n>
                        To accept, open the invitation link you were sent.
                      </p>
                    }
                  </div>
                  <div class="flex items-center gap-2 empty:hidden">
                    @if (expired(invitation)) {
                      @if (!invitation.askedAt) {
                        <button
                          type="button"
                          class="btn btn-sm btn-secondary"
                          [disabled]="busy()"
                          (click)="ask(invitation)"
                          [attr.aria-label]="askLabel(invitation)"
                          data-testid="ask"
                          i18n
                        >
                          Ask for a new invitation
                        </button>
                      }
                    } @else {
                      <button
                        type="button"
                        class="btn btn-sm btn-ghost"
                        [disabled]="busy()"
                        (click)="decline(invitation)"
                        [attr.aria-label]="declineLabel(invitation)"
                        i18n
                      >
                        Decline
                      </button>
                      @if (tokenFor(invitation)) {
                        <button
                          type="button"
                          class="btn btn-sm btn-primary"
                          [disabled]="busy()"
                          (click)="accept(invitation)"
                          [attr.aria-label]="acceptLabel(invitation)"
                          data-testid="accept"
                          i18n
                        >
                          Accept
                        </button>
                      }
                    }
                  </div>
                </div>
              }
            </div>
          }
          @if (shared().length) {
            <h2 class="section-title mb-3" i18n>Yours to open</h2>
            <ul class="card-flush" data-testid="shared-titles">
              @for (title of shared(); track title.workId) {
                <li class="list-row flex-wrap">
                  <a
                    class="min-w-0 truncate text-sm font-semibold text-fg hover:text-accent-fg"
                    [routerLink]="path(title)"
                    [attr.lang]="title.language"
                    >{{ title.workTitle }}</a
                  >
                  <span class="text-xs text-fg-3">
                    @if (title.sharedBy) {
                      <ng-container i18n>From {{ title.sharedBy }}</ng-container> ·
                    }
                    @if (title.expiresAt) {
                      <ng-container i18n
                        >Access until {{ title.expiresAt | regionDate }}</ng-container
                      >
                    } @else {
                      <ng-container i18n>No end date</ng-container>
                    }
                  </span>
                </li>
              }
            </ul>
          }
        }
      </div>
    </div>
  `,
})
export class ShareInvitationsPage implements OnInit {
  readonly auth = inject(AuthService);
  private readonly api = inject(SharingApi);
  private readonly toast = inject(ToastService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly document = inject(DOCUMENT);

  readonly invitations = signal<ReceivedShareInvitation[]>([]);
  readonly shared = signal<SharedTitle[]>([]);
  readonly loading = signal(true);
  readonly error = signal<string | null>(null);
  readonly busy = signal(false);
  /** The invitation whose link opened this page, and its token. */
  readonly invitationId = signal<string | null>(null);
  readonly token = signal<string | null>(null);
  readonly linked = computed(() => this.invitations().some((i) => i.id === this.invitationId()));
  readonly signedInAs = computed(() => {
    const email = this.auth.email();
    return email ? $localize` (you're signed in as ${email}:email:)` : '';
  });

  ngOnInit(): void {
    const id = this.route.snapshot.paramMap.get('invitationId');
    if (id) {
      this.invitationId.set(id);
      const token = new URLSearchParams(this.route.snapshot.fragment ?? '').get('token');
      if (token) {
        this.store(id, token);
        // Out of the address bar, the history entry and the router's URL (which a sign-in would carry along as its
        // return URL), before anything else happens on this page.
        void this.router.navigate(['/shares', id], { replaceUrl: true });
      }
      this.token.set(token ?? this.stored(id));
    }
    void this.load();
  }

  signIn(): void {
    const id = this.invitationId();
    void this.auth.login(id ? `/shares/${encodeURIComponent(id)}` : '/shares');
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    await this.auth.init();
    if (!this.auth.isAuthenticated()) {
      this.loading.set(false);
      return;
    }
    try {
      const { invitations, shared } = await firstValueFrom(
        forkJoin({ invitations: this.api.mine(), shared: this.api.sharedWithMe() })
      );
      this.invitations.set(invitations);
      this.shared.set(shared);
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.loading.set(false);
    }
  }

  path(title: Pick<SharedTitle, 'workId'>): string {
    return workPath({ id: title.workId });
  }

  accept(invitation: ReceivedShareInvitation): void {
    this.respondAccept(invitation.id, this.tokenFor(invitation), invitation.workTitle);
  }

  /** The link's invitation isn't in the list: let the server say why. */
  acceptLinked(): void {
    const id = this.invitationId();
    if (id) {
      this.respondAccept(id, this.token(), null);
    }
  }

  decline(invitation: ReceivedShareInvitation): void {
    this.busy.set(true);
    this.api.decline(invitation.id, this.tokenFor(invitation)).subscribe({
      next: () => {
        this.forget(invitation.id);
        this.invitations.update((list) => list.filter((i) => i.id !== invitation.id));
        this.busy.set(false);
        this.toast.success($localize`You declined ${invitation.workTitle}:gameTitle:.`);
      },
      error: () => {
        this.busy.set(false);
        void this.load();
      },
    });
  }

  /** The people who edit the title see that the person asks, and can make the same link work again. */
  ask(invitation: ReceivedShareInvitation): void {
    this.busy.set(true);
    this.api.ask(invitation.id).subscribe({
      next: () => {
        const askedAt = new Date().toISOString();
        this.invitations.update((list) =>
          list.map((i) => (i.id === invitation.id ? { ...i, askedAt } : i))
        );
        this.busy.set(false);
        this.toast.success(
          $localize`You asked for a new invitation to ${invitation.workTitle}:title:.`
        );
      },
      error: () => {
        this.busy.set(false);
        void this.load();
      },
    });
  }

  protected expired(invitation: ReceivedShareInvitation): boolean {
    return invitation.status === 'Expired';
  }

  protected askLabel({ workTitle }: ReceivedShareInvitation): string {
    return $localize`Ask for a new invitation to ${workTitle}:title:`;
  }

  protected acceptLabel({ workTitle }: ReceivedShareInvitation): string {
    return $localize`Accept the invitation to ${workTitle}:title:`;
  }

  protected declineLabel({ workTitle }: ReceivedShareInvitation): string {
    return $localize`Decline the invitation to ${workTitle}:title:`;
  }

  tokenFor(invitation: ReceivedShareInvitation): string | null {
    return invitation.id === this.invitationId() ? this.token() : this.stored(invitation.id);
  }

  private respondAccept(id: string, token: string | null, title: string | null): void {
    this.busy.set(true);
    this.api.accept(id, token).subscribe({
      next: (share) => {
        this.forget(id);
        this.toast.success(
          title ? $localize`You can now open ${title}:title:.` : $localize`Invitation accepted.`
        );
        void this.router.navigateByUrl(this.path(share));
      },
      error: () => {
        this.busy.set(false);
        void this.load();
      },
    });
  }

  private store(id: string, token: string): void {
    try {
      this.document.defaultView?.sessionStorage.setItem(TOKEN_KEY + id, token);
    } catch {
      // Without storage the token still lives in this page until it is answered or reloaded.
    }
  }

  private stored(id: string): string | null {
    try {
      return this.document.defaultView?.sessionStorage.getItem(TOKEN_KEY + id) ?? null;
    } catch {
      return null;
    }
  }

  private forget(id: string): void {
    if (id === this.invitationId()) {
      this.token.set(null);
    }
    try {
      this.document.defaultView?.sessionStorage.removeItem(TOKEN_KEY + id);
    } catch {
      // Nothing stored.
    }
  }
}
