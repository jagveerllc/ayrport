import { TestBed } from '@angular/core/testing';
import { HttpTestingController } from '@angular/common/http/testing';
import { ActivatedRoute, convertToParamMap, provideRouter, Router } from '@angular/router';
import { provideTestInstance, type TestInstance } from '@/core/instance.testing';
import { provideStubAuth, provideTestApi, StubAuthProvider } from '@jagveerllc/platform/testing';
import { ToastService } from '@jagveerllc/platform/ui';
import type { ReceivedShareInvitation, SharedTitle } from '@/api/types';
import { ShareInvitationsPage } from './share-invitations.page';

const invitation: ReceivedShareInvitation = {
  id: 'share-1',
  kind: 'game',
  gameId: 'g-1',
  gameTitle: 'Rocket Run',
  email: 'ada@example.com',
  status: 'Pending',
  invitedBy: 'Grace',
  createdAt: '2026-11-18T10:00:00Z',
  expiresAt: '2026-11-25T10:00:00Z',
  accessExpiresAt: null,
  askedAt: null,
};

interface Options {
  signedIn?: boolean;
  invitationId?: string;
  fragment?: string | null;
  config?: TestInstance;
}

async function render({
  signedIn = true,
  invitationId,
  fragment = null,
  config = {},
}: Options = {}) {
  const stub = new StubAuthProvider();
  if (signedIn) {
    stub.signIn();
  }
  TestBed.configureTestingModule({
    imports: [ShareInvitationsPage],
    providers: [
      provideRouter([]),
      provideTestApi(),
      provideTestInstance(config),
      provideStubAuth(stub),
      {
        provide: ActivatedRoute,
        useValue: {
          snapshot: {
            paramMap: convertToParamMap(invitationId ? { invitationId } : {}),
            fragment,
          },
        },
      },
    ],
  });
  const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  const opened = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
  const fixture = TestBed.createComponent(ShareInvitationsPage);
  fixture.detectChanges();
  const settle = async () => {
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
  };
  await settle();
  const http = TestBed.inject(HttpTestingController);
  /** Answers the page's two lists. */
  const lists = async (invitations: ReceivedShareInvitation[], shared: SharedTitle[] = []) => {
    http.expectOne('/api/share-invitations').flush(invitations);
    http.expectOne('/api/me/shares').flush(shared);
    await settle();
  };
  return {
    stub,
    http,
    lists,
    settle,
    navigate,
    opened,
    element: fixture.nativeElement as HTMLElement,
    toast: TestBed.inject(ToastService),
  };
}

describe('ShareInvitationsPage', () => {
  afterEach(() => {
    sessionStorage.clear();
    TestBed.inject(HttpTestingController).verify();
  });

  it('announces the loading state once while invitations are pending', async () => {
    const { element, lists } = await render();
    const statuses = element.querySelectorAll('[role="status"]');
    expect(statuses).toHaveLength(1);
    expect(statuses[0].textContent).toContain('Loading');
    expect(statuses[0].querySelector('.spinner')?.getAttribute('aria-hidden')).toBe('true');
    await lists([]);
    expect(element.querySelector('[role="status"]')).toBeNull();
  });

  it('takes a link’s token out of the address bar and asks a signed-out visitor to sign in back here', async () => {
    const { stub, navigate, element } = await render({
      signedIn: false,
      invitationId: 'share-1',
      fragment: 'token=secret-token',
    });
    const login = vi.spyOn(stub, 'login');

    expect(navigate).toHaveBeenCalledWith(['/shares', 'share-1'], { replaceUrl: true });
    expect(sessionStorage.getItem('ayrport.share.share-1')).toBe('secret-token');
    expect(element.querySelector('[data-testid="share-sign-in"]')!.textContent).toContain(
      'email address the invitation was sent to'
    );
    element.querySelector<HTMLButtonElement>('[data-testid="share-sign-in"] button')!.click();
    expect(login).toHaveBeenCalledWith('/shares/share-1');
  });

  it('accepts the linked invitation with its token, then opens the game', async () => {
    sessionStorage.setItem('ayrport.share.share-1', 'secret-token');
    const { http, settle, element, toast, lists, opened } = await render({
      invitationId: 'share-1',
    });
    const success = vi.spyOn(toast, 'success');
    await lists([invitation]);

    const row = element.querySelector('[data-testid="share-share-1"]')!;
    expect(row.textContent).toContain('Rocket Run');
    expect(row.textContent).toContain('From Grace');
    row.querySelector<HTMLButtonElement>('[data-testid="accept"]')!.click();
    await settle();
    const request = http.expectOne({
      method: 'POST',
      url: '/api/share-invitations/share-1/accept',
    });
    expect(request.request.body).toEqual({ token: 'secret-token' });
    request.flush({ gameId: 'g-1', kind: 'game', expiresAt: null });
    await settle();

    expect(success).toHaveBeenCalledWith('You can now open Rocket Run.');
    expect(opened).toHaveBeenCalledWith('/artifacts/g-1');
    expect(sessionStorage.getItem('ayrport.share.share-1')).toBeNull();
  });

  it('opens an accepted artifact on its own page', async () => {
    sessionStorage.setItem('ayrport.share.share-1', 'secret-token');
    const { http, settle, element, lists, opened } = await render({ invitationId: 'share-1' });
    await lists([{ ...invitation, kind: 'game' }]);
    element.querySelector<HTMLButtonElement>('[data-testid="accept"]')!.click();
    await settle();
    http
      .expectOne('/api/share-invitations/share-1/accept')
      .flush({ gameId: 's', kind: 'game', expiresAt: null });
    await settle();
    expect(opened).toHaveBeenCalledWith('/artifacts/s');
  });

  it('asks once for a new invitation in place of an expired one', async () => {
    sessionStorage.setItem('ayrport.share.share-1', 'secret-token');
    const { http, settle, element, toast, lists } = await render({ invitationId: 'share-1' });
    const success = vi.spyOn(toast, 'success');
    await lists([{ ...invitation, status: 'Expired' }]);

    const row = element.querySelector('[data-testid="share-share-1"]')!;
    expect(row.textContent).toContain('Expired');
    expect(element.querySelector('[data-testid="link-not-listed"]')).toBeNull();
    const buttons = [...row.querySelectorAll('button')];
    expect(buttons.map((b) => b.getAttribute('aria-label'))).toEqual([
      'Ask for a new invitation to Rocket Run',
    ]);
    buttons[0].click();
    await settle();
    http.expectOne({ method: 'POST', url: '/api/share-invitations/share-1/ask' }).flush(null);
    await settle();

    expect(success).toHaveBeenCalledWith('You asked for a new invitation to Rocket Run.');
    expect(row.querySelector('[data-testid="asked"]')).not.toBeNull();
    expect(row.querySelector('button')).toBeNull();
    // The link that opened the page stays with the tab: it works again once somebody renews the invitation.
    expect(sessionStorage.getItem('ayrport.share.share-1')).toBe('secret-token');
  });

  it('without the link, offers only to decline', async () => {
    const { http, settle, element, toast, lists } = await render();
    const success = vi.spyOn(toast, 'success');
    await lists([invitation]);

    expect(element.querySelector('[data-testid="accept"]')).toBeNull();
    expect(element.querySelector('[data-testid="needs-link"]')).not.toBeNull();
    element
      .querySelector<HTMLButtonElement>(
        'button[aria-label="Decline the invitation to Rocket Run"]'
      )!
      .click();
    await settle();
    const request = http.expectOne('/api/share-invitations/share-1/decline');
    expect(request.request.body).toEqual({ token: null });
    request.flush(null, { status: 204, statusText: 'No Content' });
    await settle();

    expect(success).toHaveBeenCalledWith('You declined Rocket Run.');
    expect(element.querySelector('[data-testid="no-shares"]')).not.toBeNull();
  });

  it('keeps accepted titles listed, with who shared them and when access ends', async () => {
    const { lists, element } = await render();
    await lists(
      [],
      [
        {
          gameId: 'g-1',
          gameTitle: 'Rocket Run',
          kind: 'game',
          sharedBy: 'Grace',
          expiresAt: '2027-01-15T12:00:00Z',
        },
        { gameId: 'p-1', gameTitle: 'Tide', kind: 'game', sharedBy: null, expiresAt: null },
      ]
    );

    const rows = element.querySelectorAll('[data-testid="shared-titles"] li');
    expect(rows[0].textContent).toMatch(/From Grace ·\s+Access until Jan 15, 2027/);
    expect(rows[0].querySelector('a')?.getAttribute('href')).toBe('/artifacts/g-1');
    expect(rows[1].textContent).toContain('No end date');
    expect(rows[1].querySelector('a')?.getAttribute('href')).toBe('/artifacts/p-1');
    expect(element.querySelector('[data-testid="no-shares"]')).toBeNull();
  });

  it('says when a link isn’t for the signed-in person, and lets the server say why', async () => {
    const { http, settle, element, toast, lists } = await render({
      invitationId: 'share-9',
      fragment: 'token=other-token',
    });
    const error = vi.spyOn(toast, 'error');
    await lists([]);

    const card = element.querySelector('[data-testid="link-not-listed"]')!;
    expect(card.textContent).toContain("you're signed in as ada@example.com");
    card.querySelector<HTMLButtonElement>('button')!.click();
    await settle();
    http.expectOne('/api/share-invitations/share-9/accept').flush(
      {
        code: 'invitation-recipient-mismatch',
        detail:
          'This invitation is for someone else. Sign in with the email address it was sent to.',
      },
      { status: 403, statusText: 'Forbidden' }
    );
    await settle();
    await lists([]);

    expect(error).toHaveBeenCalledWith(
      'This invitation is for someone else. Sign in with the email address it was sent to.'
    );
  });
});
