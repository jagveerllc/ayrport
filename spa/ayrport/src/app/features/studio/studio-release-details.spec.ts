import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, describe, expect, it } from 'vitest';
import { StudioReleaseDetailsComponent, type GameRelease } from './studio-release-details';

const base = '/api/workspaces/ws_1/games/g-1';

function release(overrides: Partial<GameRelease> = {}): GameRelease {
  return {
    id: 'rel-1',
    createdAt: '2026-11-01T00:00:00Z',
    sha256: 'a'.repeat(64),
    version: null,
    notes: null,
    ...overrides,
  };
}

describe('StudioReleaseDetailsComponent', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  function render(value: GameRelease, canEdit = true) {
    TestBed.configureTestingModule({
      imports: [StudioReleaseDetailsComponent],
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const fixture = TestBed.createComponent(StudioReleaseDetailsComponent);
    fixture.componentRef.setInput('base', base);
    fixture.componentRef.setInput('release', value);
    fixture.componentRef.setInput('canEdit', canEdit);
    const saved: GameRelease[] = [];
    fixture.componentInstance.saved.subscribe((item) => saved.push(item));
    fixture.detectChanges();
    return {
      fixture,
      element: fixture.nativeElement as HTMLElement,
      http: TestBed.inject(HttpTestingController),
      saved,
    };
  }

  function type(element: HTMLElement, selector: string, value: string): void {
    const field = element.querySelector<HTMLInputElement | HTMLTextAreaElement>(selector)!;
    field.value = value;
    field.dispatchEvent(new Event('input'));
  }

  const button = (element: HTMLElement, text: string) =>
    [...element.querySelectorAll('button')].find((b) => b.textContent?.includes(text))!;

  it('shows the notes as plain text with their line breaks', () => {
    const { element } = render(release({ notes: 'Faster.\n<i>New</i> level.' }), false);
    const notes = element.querySelector('[data-testid="release-notes"]')!;
    expect(notes.textContent).toBe('Faster.\n<i>New</i> level.');
    expect(notes.querySelector('i')).toBeNull();
    expect(notes.className).toContain('whitespace-pre-line');
    // Without publishing access there's nothing to edit.
    expect(element.querySelector('[data-testid="edit-release-details"]')).toBeNull();
  });

  it('saves a version and notes and announces the saved release', async () => {
    const { fixture, element, http, saved } = render(release({ version: '1.0' }));
    const edit = element.querySelector<HTMLButtonElement>('[data-testid="edit-release-details"]')!;
    expect(edit.textContent?.trim()).toBe('Edit version and notes');
    edit.click();
    fixture.detectChanges();
    const version = element.querySelector<HTMLInputElement>('#release-version-rel-1')!;
    expect(version.value).toBe('1.0');
    expect(version.maxLength).toBe(40);
    expect(element.querySelector<HTMLTextAreaElement>('#release-notes-rel-1')!.maxLength).toBe(
      2000
    );
    type(element, '#release-version-rel-1', '1.1');
    type(element, '#release-notes-rel-1', 'Two new levels.');
    button(element, 'Save').click();

    const patch = http.expectOne({ method: 'PATCH', url: `${base}/releases/rel-1` });
    expect(patch.request.body).toEqual({ version: '1.1', notes: 'Two new levels.' });
    patch.flush(release({ version: '1.1', notes: 'Two new levels.' }));
    await fixture.whenStable();
    fixture.detectChanges();

    expect(saved.map((item) => [item.version, item.notes])).toEqual([['1.1', 'Two new levels.']]);
    expect(element.querySelector('#release-version-rel-1')).toBeNull();
  });

  it('explains a game put on hold meanwhile, and keeps the form', async () => {
    const { fixture, element, http, saved } = render(release());
    element.querySelector<HTMLButtonElement>('[data-testid="edit-release-details"]')!.click();
    fixture.detectChanges();
    type(element, '#release-notes-rel-1', 'Late change.');
    button(element, 'Save').click();

    http
      .expectOne(`${base}/releases/rel-1`)
      .flush(
        { code: 'game-suspended', detail: 'This title is on a moderation hold.' },
        { status: 409, statusText: 'Conflict' }
      );
    await fixture.whenStable();
    fixture.detectChanges();

    expect(saved).toEqual([]);
    expect(element.querySelector('[role="alert"]')!.textContent).toContain('moderation hold');
    expect(element.querySelector<HTMLTextAreaElement>('#release-notes-rel-1')!.value).toBe(
      'Late change.'
    );
  });
});
