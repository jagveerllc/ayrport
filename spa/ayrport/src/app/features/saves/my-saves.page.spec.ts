import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { provideTestInstance } from '@/core/instance.testing';
import { provideStubAuth, StubAuthProvider } from '@jagveerllc/platform/testing';
import { ToastService } from '@jagveerllc/platform/ui';
import { MySavesPage } from './my-saves.page';

const save = {
  workId: 'g-1',
  workTitle: 'Space Rocks',
  slot: 'main',
  revision: '"r1"',
  updatedAt: '2026-11-01T12:00:00Z',
};
const extra = { ...save, slot: 'extra', revision: '"r2"', updatedAt: '2026-11-01T11:00:00Z' };
const other = {
  workId: 'g-2',
  workTitle: 'Moon Lander',
  slot: 'main',
  revision: '"r3"',
  updatedAt: '2026-11-03T09:00:00Z',
};

async function render() {
  TestBed.configureTestingModule({
    imports: [MySavesPage],
    providers: [
      provideRouter([]),
      provideHttpClient(),
      provideHttpClientTesting(),
      provideTestInstance(),
      provideStubAuth(new StubAuthProvider().signIn()),
    ],
  });
  const fixture = TestBed.createComponent(MySavesPage);
  fixture.detectChanges();
  const http = TestBed.inject(HttpTestingController);
  const toast = TestBed.inject(ToastService);
  const settle = async () => {
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();
  };
  await settle();
  return { fixture, http, toast, settle, element: fixture.nativeElement as HTMLElement };
}

function button(root: ParentNode, label: string): HTMLButtonElement {
  const found = Array.from(root.querySelectorAll<HTMLButtonElement>('button')).find(
    (b) => b.getAttribute('aria-label') === label || b.textContent?.trim() === label
  );
  if (!found) throw new Error(`No button "${label}"`);
  return found;
}

describe('MySavesPage', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    TestBed.inject(HttpTestingController).verify();
  });

  it('groups saves by game, the most recently saved game first, with labelled controls', async () => {
    const { http, settle, element } = await render();
    http.expectOne('/api/me/saves').flush([save, extra, other]);
    await settle();

    const works = Array.from(element.querySelectorAll('article'));
    expect(works.map((g) => g.querySelector('h3')?.textContent?.trim())).toEqual([
      'Moon Lander',
      'Space Rocks',
    ]);
    expect(
      Array.from(works[1].querySelectorAll('li')).map(
        (li) => li.querySelector('.font-mono')?.textContent
      )
    ).toEqual(['extra', 'main']);
    expect(button(works[1], 'Delete slot main of Space Rocks')).toBeTruthy();
    expect(button(works[1], 'Delete all saves for Space Rocks')).toBeTruthy();
    expect(button(works[1], 'Download saves for Space Rocks')).toBeTruthy();
    expect(element.querySelector('a[href="/me/data"]')).not.toBeNull();
    expect(element.querySelector('[data-testid="saves-cut"]')).toBeNull();
  });

  it('says when there are no saves, and offers nothing to delete', async () => {
    const { http, settle, element } = await render();
    http.expectOne('/api/me/saves').flush([]);
    await settle();

    expect(element.querySelector('[data-testid="no-saves"]')).not.toBeNull();
    expect(element.querySelector('[data-testid="delete-all"]')).toBeNull();
  });

  it('says that downloading or deleting everything includes older saves than the list shows', async () => {
    const { http, settle, element } = await render();
    const slots = Array.from({ length: 500 }, (_, i) => ({ ...save, slot: `slot-${i}` }));
    http.expectOne('/api/me/saves').flush(slots);
    await settle();
    expect(element.querySelector('[data-testid="saves-cut"]')).not.toBeNull();

    element.querySelector<HTMLButtonElement>('[data-testid="delete-all"]')!.click();
    await settle();
    expect(element.querySelector('[role="alertdialog"]')?.textContent).toContain(
      "includes older saves that the list doesn't show"
    );
  });

  it('shows a load failure and tries again', async () => {
    const { http, settle, element } = await render();
    http.expectOne('/api/me/saves').flush(null, { status: 500, statusText: 'Server Error' });
    await settle();
    expect(
      element.querySelector('[data-testid="saves-error"] [role="alert"]')?.textContent
    ).toContain('could not be loaded');

    button(element, 'Try again').click();
    await settle();
    http.expectOne('/api/me/saves').flush([save]);
    await settle();
    expect(element.textContent).toContain('Space Rocks');
  });

  it('deletes a slot only after the confirmation dialog, with its revision', async () => {
    const { http, settle, element, toast } = await render();
    const success = vi.spyOn(toast, 'success');
    http.expectOne('/api/me/saves').flush([save, other]);
    await settle();

    element.querySelector<HTMLButtonElement>('[data-testid="delete-g-1:main"]')!.click();
    await settle();
    const dialog = element.querySelector('[role="alertdialog"]')!;
    expect(dialog.textContent).toContain('Slot main of Space Rocks will be deleted permanently.');
    http.expectNone('/api/me/saves/g-1/main');

    dialog.querySelector<HTMLButtonElement>('[data-testid="confirm"]')!.click();
    await settle();
    const request = http.expectOne({ method: 'DELETE', url: '/api/me/saves/g-1/main' });
    expect(request.request.headers.get('If-Match')).toBe('"r1"');
    request.flush(null, { status: 204, statusText: 'No Content' });
    await settle();

    expect(element.querySelector('[role="alertdialog"]')).toBeNull();
    expect(element.textContent).not.toContain('Space Rocks');
    expect(element.textContent).toContain('Moon Lander');
    expect(success).toHaveBeenCalledWith('Deleted slot main of Space Rocks.');
  });

  it('keeps the save when the dialog is cancelled', async () => {
    const { http, settle, element } = await render();
    http.expectOne('/api/me/saves').flush([save]);
    await settle();

    element.querySelector<HTMLButtonElement>('[data-testid="delete-g-1:main"]')!.click();
    await settle();
    button(element.querySelector('[role="alertdialog"]')!, 'Cancel').click();
    await settle();

    expect(element.querySelector('[role="alertdialog"]')).toBeNull();
    expect(element.textContent).toContain('Space Rocks');
  });

  it('says a save changed elsewhere instead of deleting it', async () => {
    const { http, settle, element } = await render();
    http.expectOne('/api/me/saves').flush([save]);
    await settle();

    element.querySelector<HTMLButtonElement>('[data-testid="delete-g-1:main"]')!.click();
    await settle();
    element
      .querySelector<HTMLButtonElement>('[role="alertdialog"] [data-testid="confirm"]')!
      .click();
    await settle();
    http
      .expectOne('/api/me/saves/g-1/main')
      .flush({ code: 'save-conflict' }, { status: 412, statusText: 'Precondition Failed' });
    await settle();

    expect(element.querySelector('[role="alertdialog"]')).toBeNull();
    expect(element.querySelector('[role="alert"]')?.textContent).toContain('This save changed');
    expect(element.textContent).toContain('Space Rocks');
  });

  it("deletes one game's saves, leaving the others", async () => {
    const { http, settle, element, toast } = await render();
    const success = vi.spyOn(toast, 'success');
    http.expectOne('/api/me/saves').flush([save, extra, other]);
    await settle();

    button(element, 'Delete all saves for Space Rocks').click();
    await settle();
    const dialog = element.querySelector('[role="alertdialog"]')!;
    expect(dialog.textContent).toContain('Delete every save for Space Rocks?');
    expect(dialog.textContent).toContain('They will be deleted permanently.');
    dialog.querySelector<HTMLButtonElement>('[data-testid="confirm"]')!.click();
    await settle();
    http
      .expectOne({ method: 'DELETE', url: '/api/me/saves/g-1' })
      .flush(null, { status: 204, statusText: 'No Content' });
    await settle();

    expect(element.querySelectorAll('article')).toHaveLength(1);
    expect(element.textContent).toContain('Moon Lander');
    expect(success).toHaveBeenCalledWith('Deleted every save for Space Rocks.');
  });

  it('deletes every save after confirming, and reports a failure', async () => {
    const { http, settle, element, toast } = await render();
    const error = vi.spyOn(toast, 'error');
    http.expectOne('/api/me/saves').flush([save, other]);
    await settle();

    element.querySelector<HTMLButtonElement>('[data-testid="delete-all"]')!.click();
    await settle();
    expect(element.querySelector('[role="alertdialog"]')!.textContent).toContain(
      'Every artifact save'
    );
    element
      .querySelector<HTMLButtonElement>('[role="alertdialog"] [data-testid="confirm"]')!
      .click();
    await settle();
    http
      .expectOne({ method: 'DELETE', url: '/api/me/saves' })
      .flush(null, { status: 500, statusText: 'Server Error' });
    await settle();
    expect(error).toHaveBeenCalledWith('The saves could not be deleted. Please try again.');
    expect(element.querySelectorAll('article')).toHaveLength(2);

    element.querySelector<HTMLButtonElement>('[data-testid="delete-all"]')!.click();
    await settle();
    element
      .querySelector<HTMLButtonElement>('[role="alertdialog"] [data-testid="confirm"]')!
      .click();
    await settle();
    http
      .expectOne({ method: 'DELETE', url: '/api/me/saves' })
      .flush(null, { status: 204, statusText: 'No Content' });
    await settle();
    expect(element.querySelector('[data-testid="no-saves"]')).not.toBeNull();
  });

  it("downloads one game's saves as a file", async () => {
    const { http, settle, element } = await render();
    const created = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:saves');
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (
      this: HTMLAnchorElement
    ) {
      expect(this.download).toBe('ayrport-saves-g1.json');
    });
    http.expectOne('/api/me/saves').flush([{ ...save, workId: 'g-1' }]);
    await settle();

    button(element, 'Download saves for Space Rocks').click();
    await settle();
    const request = http.expectOne((r) => r.url === '/api/me/saves/export');
    expect(request.request.params.get('workId')).toBe('g-1');
    request.flush(new Blob(['{"saves":[]}']));
    await settle();

    expect(created).toHaveBeenCalled();
    expect(click).toHaveBeenCalledTimes(1);
  });

  it('reads one slot and downloads it as JSON', async () => {
    const { http, settle, element } = await render();
    let blob: Blob | null = null;
    vi.spyOn(URL, 'createObjectURL').mockImplementation((b: Blob | MediaSource) => {
      blob = b as Blob;
      return 'blob:slot';
    });
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);
    const names: string[] = [];
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (
      this: HTMLAnchorElement
    ) {
      names.push(this.download);
    });
    http.expectOne('/api/me/saves').flush([save]);
    await settle();

    button(element, 'Download slot main of Space Rocks').click();
    await settle();
    http
      .expectOne({ method: 'GET', url: '/api/me/saves/g-1/main' })
      .flush({ data: { level: 4 }, revision: '"r1"', updatedAt: save.updatedAt });
    await settle();

    expect(names).toEqual(['ayrport-save-g1-main.json']);
    const text = await new Promise<string>((resolve) => {
      const reader = new FileReader();
      reader.onload = () => resolve(reader.result as string);
      reader.readAsText(blob!);
    });
    expect(JSON.parse(text)).toEqual({
      workId: 'g-1',
      workTitle: 'Space Rocks',
      slot: 'main',
      revision: '"r1"',
      updatedAt: save.updatedAt,
      data: { level: 4 },
    });
  });
});
