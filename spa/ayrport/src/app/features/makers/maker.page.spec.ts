import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideTestApp } from '@jagveerllc/platform/testing';
import { afterEach, describe, expect, it } from 'vitest';
import { provideTestInstance } from '@/core/instance.testing';
import { testCard } from '../collections/collections.testing';
import { MakerPage } from './maker.page';

const profile = {
  id: 'ws_1',
  kind: 'team',
  handle: 'moonlit',
  name: 'Moonlit',
  picture: null,
  bio: null,
  links: [],
  team: null,
  followers: 2,
  following: 0,
  youFollow: false,
  hidden: false,
  editUrl: null,
};
const poem = { id: 'p1', kind: 'poem', title: 'Tide', description: 'At sea', tags: [] };

describe('MakerPage', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  async function render(status = 200) {
    TestBed.configureTestingModule({
      imports: [MakerPage],
      providers: [provideTestApp(), provideTestInstance()],
    });
    const fixture = TestBed.createComponent(MakerPage);
    fixture.componentRef.setInput('handle', 'moonlit');
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    const settle = async () => {
      await fixture.whenStable();
      fixture.detectChanges();
    };
    const answer = http.expectOne('/api/profiles/moonlit');
    if (status === 200) answer.flush(profile);
    else answer.flush({}, { status, statusText: 'Not Found' });
    await Promise.resolve();
    fixture.detectChanges();
    return { http, element: fixture.nativeElement as HTMLElement, settle };
  }

  it('shows who it is with their titles and collections', async () => {
    const { http, element, settle } = await render();
    http.expectOne('/api/works?maker=ws_1').flush({ items: [poem], nextCursor: null });
    http
      .expectOne('/api/collections?maker=ws_1')
      .flush({ items: [testCard('c1', { title: 'Night songs' })], nextCursor: null });
    await settle();
    http.expectOne('/api/bookmarks').flush([]);
    http.expectOne('/api/bookmarks/collections').flush([]);
    expect(element.querySelector('h1')!.textContent).toBe('Moonlit');
    expect(element.querySelector('app-work-card h3 a')!.getAttribute('href')).toBe('/poetry/p1');
    const link = element.querySelector('[data-testid="maker-collections"] h3 a')!;
    expect(link.textContent.trim()).toBe('Night songs');
    expect(link.getAttribute('href')).toBe('/collections/c1');
  });

  it('asks for nothing else when there is nobody', async () => {
    const { element, settle } = await render(404);
    await settle();
    expect(element.querySelector('h1')!.textContent).toContain('There is no @moonlit here');
    expect(element.querySelector('app-maker-works')).toBeNull();
  });
});
