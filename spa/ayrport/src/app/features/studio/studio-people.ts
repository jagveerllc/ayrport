import {
  Component,
  OnDestroy,
  computed,
  effect,
  inject,
  input,
  signal,
  untracked,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { errorMessage } from '@jagveerllc/platform/http';
import { CopyField, ToastService } from '@jagveerllc/platform/ui';
import { firstValueFrom, forkJoin } from 'rxjs';
import type {
  CreatedShareInvitation,
  PersonShare,
  PublicationKind,
  ShareInvitation,
} from '@/api/types';
import { SharingApi } from '@/features/shares/sharing-api';
import { isNative } from './studio-game';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';

/** Who may open a title for named people, and the invitations they haven't accepted yet. */
@Component({
  selector: 'app-studio-people',
  imports: [CopyField, FormsModule, RegionDatePipe],
  template: `
    <div class="card" data-testid="people">
      <h2 class="section-title">People with access</h2>
      <p class="mt-2 text-sm text-fg-2">
        Invite {{ words().people }} by email. Whoever opens the link in it and signs in with that
        verified address can {{ words().use }}, with their own free account. A link works once, for
        seven days. Editors have access through their role. Access for others starts when the
        {{ words().title }} is published.
      </p>
      <form
        class="mt-6 grid gap-3 sm:grid-cols-[1fr_auto]"
        (ngSubmit)="addPerson()"
        #personForm="ngForm"
      >
        <div>
          <label for="person" class="block text-sm font-medium text-fg">{{ words().email }}</label>
          <input
            id="person"
            name="person"
            required
            [(ngModel)]="personInput"
            type="email"
            maxlength="254"
            class="mt-2 input"
            placeholder="name@example.com"
          />
        </div>
        <button
          type="submit"
          class="btn btn-secondary self-end"
          [disabled]="personForm.invalid || sharing() || !canEdit()"
        >
          {{ sharing() ? 'Inviting…' : 'Invite' }}
        </button>
      </form>
      <label for="share-expiry" class="mt-4 block text-sm font-medium text-fg"
        >Access ends (optional)</label
      >
      <input
        id="share-expiry"
        type="date"
        [(ngModel)]="personExpiry"
        name="personExpiry"
        class="mt-2 box px-3 py-2 text-fg"
      />
      @if (createdInvitation(); as created) {
        <div class="notice notice-info mt-5 flex-col" role="status" data-testid="share-link">
          <p class="text-sm">
            @if (created.emailed) {
              We emailed this link to {{ created.email }}. You can also send it yourself.
            } @else {
              No email went to {{ created.email }}. Send them this link yourself.
            }
            It is shown only this once, works once, and expires
            {{ created.expiresAt | regionDate }}.
          </p>
          <app-copy-field
            class="w-full"
            label="Invitation link"
            [text]="created.link"
            testId="share-link"
          />
          <button type="button" class="btn btn-ghost btn-sm" (click)="createdInvitation.set(null)">
            Done
          </button>
        </div>
      }
      @if (error()) {
        <p class="mt-4 text-sm text-danger-fg" role="alert">{{ error() }}</p>
      } @else if (loading()) {
        <p class="mt-5 text-sm text-fg-3" role="status">Checking access…</p>
      } @else if (people().length === 0 && invitations().length === 0) {
        <p class="mt-5 text-sm text-fg-3">No {{ words().people }} added yet.</p>
      }
      @if (people().length > 0) {
        <h3 class="eyebrow mt-6">{{ words().heading }}</h3>
        <ul class="mt-2 divide-y divide-line">
          @for (person of people(); track person.id) {
            <li class="flex flex-wrap items-center justify-between gap-3 py-3">
              <span class="min-w-0 break-all text-sm text-fg"
                >{{ person.email }}
                @if (person.expiresAt) {
                  <span class="text-xs text-fg-3">
                    · until {{ person.expiresAt | regionDate }}</span
                  >
                }
              </span>
              <button
                type="button"
                class="text-sm font-medium text-danger-fg"
                (click)="removePerson(person)"
                [disabled]="sharing()"
                [attr.aria-label]="'Remove access for ' + person.email"
              >
                Remove
              </button>
            </li>
          }
        </ul>
      }
      @if (invitations().length > 0) {
        <h3 class="eyebrow mt-6">Invited, not yet accepted</h3>
        <ul class="mt-2 divide-y divide-line" data-testid="share-invitations">
          @for (invitation of invitations(); track invitation.id) {
            <li class="flex flex-wrap items-center justify-between gap-3 py-3">
              <span class="min-w-0 break-all text-sm text-fg"
                >{{ invitation.email }}
                @if (invitation.status === 'Expired') {
                  <span class="text-xs text-fg-2">
                    · asks for a new invitation, the link expired
                    {{ invitation.expiresAt | regionDate }}</span
                  >
                } @else {
                  <span class="text-xs text-fg-3">
                    · link expires {{ invitation.expiresAt | regionDate }}</span
                  >
                }
              </span>
              <span class="flex gap-4">
                @if (invitation.status === 'Expired') {
                  <button
                    type="button"
                    class="text-sm font-medium text-accent-fg"
                    (click)="renewInvitation(invitation)"
                    [disabled]="sharing() || !canEdit()"
                    [attr.aria-label]="'Renew the invitation to ' + invitation.email"
                  >
                    Renew
                  </button>
                }
                <button
                  type="button"
                  class="text-sm font-medium text-danger-fg"
                  (click)="withdrawInvitation(invitation)"
                  [disabled]="sharing()"
                  [attr.aria-label]="'Withdraw the invitation to ' + invitation.email"
                >
                  Withdraw
                </button>
              </span>
            </li>
          }
        </ul>
      }
    </div>
  `,
})
export class StudioPeopleComponent implements OnDestroy {
  readonly base = input.required<string>();
  /** The listing as last read. Access is read again with each one. */
  readonly game = input.required<{ kind: PublicationKind }>();
  readonly canEdit = input.required<boolean>();

  private readonly toast = inject(ToastService);
  private readonly sharingApi = inject(SharingApi);

  protected readonly words = computed(() => {
    const { kind } = this.game();
    if (isNative(kind))
      return {
        title: 'work',
        people: 'people',
        heading: 'People',
        email: 'Email address',
        use: 'open the work',
      };
    return kind === 'story'
      ? {
          title: 'story',
          people: 'readers',
          heading: 'Readers',
          email: 'Reader email',
          use: 'read',
        }
      : {
          title: 'game',
          people: 'players',
          heading: 'Players',
          email: 'Player email',
          use: 'play',
        };
  });
  protected readonly people = signal<PersonShare[]>([]);
  protected readonly invitations = signal<ShareInvitation[]>([]);
  /** The invitation just created: its link is shown once. */
  protected readonly createdInvitation = signal<CreatedShareInvitation | null>(null);
  protected readonly loading = signal(false);
  protected readonly error = signal('');
  protected readonly sharing = signal(false);
  protected personInput = '';
  protected personExpiry = '';
  private destroyed = false;
  private read = 0;

  constructor() {
    effect(() => {
      this.game();
      untracked(() => void this.load());
    });
  }

  ngOnDestroy(): void {
    this.destroyed = true;
  }

  hasEdits(): boolean {
    return !!(this.personInput || this.personExpiry);
  }

  private async load(): Promise<void> {
    const request = ++this.read;
    this.loading.set(true);
    this.error.set('');
    try {
      const [people, invitations] = await firstValueFrom(
        forkJoin([this.sharingApi.shares(this.base()), this.sharingApi.invitations(this.base())])
      );
      if (this.destroyed || request !== this.read) return;
      this.people.set(people);
      this.invitations.set(invitations);
    } catch (error) {
      if (!this.destroyed && request === this.read) this.error.set(errorMessage(error));
    } finally {
      if (request === this.read) this.loading.set(false);
    }
  }

  /** An email address becomes an invitation, the same whether or not the address has an account. */
  protected async addPerson(): Promise<void> {
    const input = this.personInput.trim();
    if (!input || !this.canEdit() || this.sharing()) return;
    this.sharing.set(true);
    this.error.set('');
    this.createdInvitation.set(null);
    try {
      const expiresAt = this.personExpiry
        ? new Date(`${this.personExpiry}T23:59:59`).toISOString()
        : null;
      const created = await firstValueFrom(this.sharingApi.invite(this.base(), input, expiresAt));
      if (this.destroyed) return;
      this.createdInvitation.set(created);
      this.toast.success(
        created.emailed
          ? `${created.email} is invited by email.`
          : `${created.email} is invited. Copy the link and send it to them.`
      );
      this.personInput = '';
      this.personExpiry = '';
      await this.load();
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.sharing.set(false);
    }
  }

  protected async removePerson(person: PersonShare): Promise<void> {
    if (this.sharing()) return;
    this.sharing.set(true);
    this.error.set('');
    try {
      await firstValueFrom(this.sharingApi.revoke(this.base(), person.id));
      this.read++;
      this.loading.set(false);
      this.people.update((people) => people.filter((entry) => entry.id !== person.id));
      this.toast.success(`Removed direct access for ${person.email}.`);
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.sharing.set(false);
    }
  }

  protected async renewInvitation(invitation: ShareInvitation): Promise<void> {
    if (this.sharing()) return;
    this.sharing.set(true);
    this.error.set('');
    try {
      const renewed = await firstValueFrom(this.sharingApi.renew(this.base(), invitation.id));
      this.read++;
      this.loading.set(false);
      this.invitations.update((list) => list.map((i) => (i.id === renewed.id ? renewed : i)));
      this.toast.success(
        `The link that ${renewed.email} was sent works for seven more days. Let them know.`
      );
    } catch (error) {
      this.error.set(errorMessage(error));
      void this.load();
    } finally {
      this.sharing.set(false);
    }
  }

  protected async withdrawInvitation(invitation: ShareInvitation): Promise<void> {
    if (this.sharing()) return;
    this.sharing.set(true);
    this.error.set('');
    try {
      await firstValueFrom(this.sharingApi.withdraw(this.base(), invitation.id));
      this.read++;
      this.loading.set(false);
      this.invitations.update((list) => list.filter((entry) => entry.id !== invitation.id));
      if (this.createdInvitation()?.id === invitation.id) this.createdInvitation.set(null);
      this.toast.success(
        `The invitation to ${invitation.email} was withdrawn; its link no longer works.`
      );
    } catch (error) {
      this.error.set(errorMessage(error));
      void this.load();
    } finally {
      this.sharing.set(false);
    }
  }
}
