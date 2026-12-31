import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { provideStubAuth, StubAuthProvider } from '@jagveerllc/platform/testing';
import { provideTestInstance } from '@/core/instance.testing';
import { ToastService } from '@jagveerllc/platform/ui';
import { provideTestWorkspaces, testWorkspace } from '@/core/workspaces/workspace.testing';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { type AuthUser } from '@jagveerllc/platform/auth';
import { MyDataPage } from './my-data.page';

const deleted = {
  deleted: {
    saves: 3,
    preferences: 1,
    scores: 0,
    rooms: 0,
    playGrants: 1,
    invitations: 0,
    launches: 0,
    playHistory: 2,
    apiKeys: 0,
    likes: 1,
    achievements: 0,
  },
};

async function render(user: Partial<AuthUser> = {}) {
  TestBed.configureTestingModule({
    imports: [MyDataPage],
    providers: [
      provideRouter([]),
      provideHttpClient(),
      provideHttpClientTesting(),
      provideTestInstance(),
      provideStubAuth(new StubAuthProvider().signIn(user)),
      provideTestWorkspaces([testWorkspace({ kind: 'Personal', slug: 'ada' })]),
    ],
  });
  const fixture = TestBed.createComponent(MyDataPage);
  fixture.detectChanges();
  const settle = async () => {
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
  };
  await settle();
  return {
    fixture,
    settle,
    http: TestBed.inject(HttpTestingController),
    toast: TestBed.inject(ToastService),
    element: fixture.nativeElement as HTMLElement,
  };
}

async function type(element: HTMLElement, settle: () => Promise<void>, value: string) {
  const input = element.querySelector<HTMLInputElement>('#confirm-identity')!;
  input.value = value;
  input.dispatchEvent(new Event('input'));
  await settle();
}

const deleteButton = (element: HTMLElement) =>
  element.querySelector<HTMLButtonElement>('[data-testid="delete-my-data"]')!;

describe('MyDataPage', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('takes the name back from every title, and says when that failed', async () => {
    const { http, settle, element, toast } = await render();
    const success = vi.spyOn(toast, 'success');
    const error = vi.spyOn(toast, 'error');
    const button = element.querySelector<HTMLButtonElement>('[data-testid="player-names"] button')!;
    button.click();
    await settle();
    expect(button.disabled).toBe(true);
    http
      .expectOne({ method: 'DELETE', url: '/api/me/names' })
      .flush(null, { status: 503, statusText: 'Busy' });
    await settle();
    expect(error).toHaveBeenCalledOnce();
    button.click();
    http
      .expectOne({ method: 'DELETE', url: '/api/me/names' })
      .flush(null, { status: 204, statusText: 'No Content' });
    await settle();
    expect(success).toHaveBeenCalledWith('No game shows your name now.');
  });

  it('deletes only after the email is typed again and the dialog is confirmed', async () => {
    const { http, settle, element, toast } = await render();
    expect(element.textContent).toContain('your answers about your name');
    expect(element.textContent).toContain('your jam votes and completed Explore challenges');
    const success = vi.spyOn(toast, 'success');
    const clear = vi.spyOn(TestBed.inject(WorkspaceService), 'clear');
    expect(element.querySelector('label[for="confirm-identity"]')!.textContent).toContain(
      'ada@example.com'
    );
    expect(deleteButton(element).disabled).toBe(true);

    await type(element, settle, 'ada@example.org');
    expect(deleteButton(element).disabled).toBe(true);
    await type(element, settle, ' ADA@example.com ');
    expect(deleteButton(element).disabled).toBe(false);
    deleteButton(element).click();
    await settle();
    const dialog = element.querySelector('[role="alertdialog"]')!;
    expect(dialog.textContent).toContain('Delete all your Example data?');
    http.expectNone('/api/me/data/delete');

    dialog.querySelector<HTMLButtonElement>('[data-testid="confirm"]')!.click();
    await settle();
    const request = http.expectOne({ method: 'POST', url: '/api/me/data/delete' });
    expect(request.request.body).toEqual({ confirm: 'ADA@example.com' });
    request.flush(deleted);
    await settle();

    const done = element.querySelector('[data-testid="data-deleted"]')!;
    expect(done.textContent).toContain('Saves removed: 3. Titles no longer shared with you: 1.');
    expect(done.textContent).toContain('managed in your account');
    expect(done.querySelector('[data-testid="account-link"]')!.getAttribute('href')).toContain(
      'https://account.example.com/'
    );
    expect(element.querySelector('[role="alertdialog"]')).toBeNull();
    expect(success).toHaveBeenCalledWith('Your Example data was deleted.');
    expect(clear).toHaveBeenCalled();
  });

  it('says when the confirmation does not match on the server', async () => {
    const { http, settle, element } = await render();
    await type(element, settle, 'ada@example.com');
    deleteButton(element).click();
    await settle();
    element
      .querySelector<HTMLButtonElement>('[role="alertdialog"] [data-testid="confirm"]')!
      .click();
    await settle();
    http
      .expectOne('/api/me/data/delete')
      .flush({ code: 'confirmation-mismatch' }, { status: 400, statusText: 'Bad Request' });
    await settle();

    expect(element.querySelector('#confirm-help [role="alert"]')!.textContent).toContain(
      'doesn’t match'
    );
  });

  it('uses the user id when the person has no email address', async () => {
    const { settle, element } = await render({ email: null, sub: 'user-9' });
    expect(element.querySelector('label[for="confirm-identity"]')!.textContent).toContain(
      'user ID'
    );
    await type(element, settle, 'user-9');
    expect(deleteButton(element).disabled).toBe(false);
  });

  it('leaves the account and its workspaces to the account center, and links it', async () => {
    const { element } = await render();

    expect(element.textContent).toContain('members are managed in your account');
    expect(element.querySelector('[data-testid="manage-account"]')!.getAttribute('href')).toContain(
      'https://account.example.com/'
    );
  });
});
