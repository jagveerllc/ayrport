import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideTestApp, StubAuthProvider } from '@jagveerllc/platform/testing';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { Instance } from '@/core/instance';
import { provideTestInstance } from '@/core/instance.testing';
import { provideTestWorkspaces } from '@/core/workspaces/workspace.testing';
import type { Card } from '../works/works';
import { testCard, testWork } from './collections.testing';
import { SavedCollections } from './collections';
import { SavedPage } from './saved.page';

const ID = 'aff972fd-1103-4925-be27-497fa16bfcbb';

describe('SavedPage', () => {
  beforeEach(() => localStorage.clear());
  afterEach(() => {
    localStorage.clear();
    TestBed.inject(HttpTestingController).verify();
  });

  function setUp(auth: StubAuthProvider, inBrowser: string[] = [], bought: Card[] | null = []) {
    TestBed.configureTestingModule({
      providers: [
        provideTestApp({ auth }),
        provideTestInstance({ kinds: ['game'] }),
        provideTestWorkspaces(auth.isAuthenticated() ? undefined : []),
      ],
    });
    const key = `ayrport.${TestBed.inject(Instance).id}.guest-collections`;
    localStorage.setItem(key, JSON.stringify(inBrowser));
    const fixture = TestBed.createComponent(SavedPage);
    fixture.detectChanges();
    const settle = async () => {
      await new Promise((resolve) => setTimeout(resolve));
      await fixture.whenStable();
      fixture.detectChanges();
    };
    const element = fixture.nativeElement as HTMLElement;
    const http = TestBed.inject(HttpTestingController);
    // What they bought is asked for once, whatever happens to what they saved.
    if (auth.isAuthenticated() && bought) http.expectOne('/api/purchases').flush(bought);
    return { element, http, settle, stored: () => JSON.parse(localStorage.getItem(key)!) };
  }

  it('shows what this browser keeps, and saves and forgets a collection without an account', async () => {
    const { element, http, settle, stored } = setUp(new StubAuthProvider(), [ID, 'nonsense']);
    const asked = http.expectOne('/api/collections/resolve');
    expect(asked.request.body).toEqual([ID]);
    asked.flush([testCard(ID)]);
    await settle();
    expect(element.textContent).toContain('This stays in this browser');
    expect(element.querySelector('app-collection-card h3')!.textContent).toContain(ID);
    const saves = TestBed.inject(SavedCollections);
    await saves.toggle(testCard('2'));
    expect(stored()).toEqual(['2', ID]);
    await saves.toggle(testCard(ID));
    expect(stored()).toEqual(['2']);
    await settle();
    expect(element.querySelectorAll('app-collection-card')).toHaveLength(1);
  });

  it('has collections and titles of an account, and brings along what the browser kept', async () => {
    const { element, http, settle, stored } = setUp(new StubAuthProvider().signIn(), [ID]);
    http.expectOne('/api/bookmarks').flush([testWork('w')]);
    http.expectOne('/api/bookmarks/collections').flush([testCard('1')]);
    await settle();
    expect(element.querySelectorAll('app-collection-card')).toHaveLength(1);
    expect(element.querySelectorAll('app-work-card')).toHaveLength(1);
    expect(element.textContent).not.toContain('Purchased');
    const button = [...element.querySelectorAll('button')].find((b) =>
      b.textContent.includes('Import')
    )!;
    expect(button.textContent).toContain('(1)');
    button.click();
    await settle();
    const put = http.expectOne('/api/bookmarks/collections/' + ID);
    expect(put.request.method).toBe('PUT');
    put.flush(null);
    await settle();
    http.expectOne('/api/bookmarks/collections').flush([testCard(ID), testCard('1')]);
    await settle();
    expect(stored()).toEqual([]);
    expect(element.querySelectorAll('app-collection-card')).toHaveLength(2);
    expect(element.textContent).not.toContain('Import saves');
  });

  const sections = (element: HTMLElement) =>
    [...element.querySelectorAll('h2')].map((h) => h.textContent.trim());
  const titles = (element: Element) =>
    [...element.querySelectorAll('app-work-card h3')].map((h) => h.textContent.trim());

  it('has what the person bought without saving it, and again among the titles once they save it', async () => {
    const bought = [testWork('new'), testWork('old')];
    const { element, http, settle } = setUp(new StubAuthProvider().signIn(), [], bought);
    http.expectOne('/api/bookmarks').flush([testWork('w')]);
    http.expectOne('/api/bookmarks/collections').flush([]);
    await settle();
    expect(sections(element)).toEqual(['Purchased', 'Saved collections', 'Saved titles']);
    const purchased = element.querySelector('section[aria-labelledby="purchased"]')!;
    expect(titles(purchased)).toEqual(['Title new', 'Title old']);
    expect(titles(element)).toEqual(['Title new', 'Title old', 'Title w']);
    const receipts = [...purchased.querySelectorAll('a')].find((a) =>
      a.textContent.includes('Receipts')
    )!;
    const link = new URL(receipts.href);
    expect(link.pathname).toBe('/marketplace');
    expect([...link.searchParams.keys()].sort()).toEqual(['app', 'return', 'workspace']);

    purchased.querySelector<HTMLButtonElement>('app-save-round button')!.click();
    await settle();
    http.expectOne('/api/bookmarks/new').flush(null);
    await settle();
    expect(titles(purchased)).toEqual(['Title new', 'Title old']);
    expect(titles(element).slice(2)).toEqual(['Title new', 'Title w']);
  });

  it('says when it can’t tell what the person bought, and shows what they saved', async () => {
    const { element, http, settle } = setUp(new StubAuthProvider().signIn(), [], null);
    http.expectOne('/api/bookmarks').flush([testWork('w')]);
    http.expectOne('/api/bookmarks/collections').flush([]);
    expect(element.querySelector('[role="status"]')!.textContent).toContain('Loading');
    http.expectOne('/api/purchases').flush(null, { status: 403, statusText: 'Forbidden' });
    await settle();
    expect(element.querySelector('[role="alert"]')!.textContent).toBe(
      'Purchased titles could not be loaded.'
    );
    expect(sections(element)).toEqual(['Saved collections', 'Saved titles']);
    expect(titles(element)).toEqual(['Title w']);
  });

  it('leaves out what is gone when it brings along the rest', async () => {
    const gone = ID.replace('aff', 'bff');
    const { element, http, settle, stored } = setUp(new StubAuthProvider().signIn(), [gone, ID]);
    http.expectOne('/api/bookmarks').flush([]);
    http.expectOne('/api/bookmarks/collections').flush([]);
    await settle();
    [...element.querySelectorAll('button')].find((b) => b.textContent.includes('Import'))!.click();
    await settle();
    http
      .expectOne('/api/bookmarks/collections/' + gone)
      .flush(null, { status: 404, statusText: 'Not Found' });
    await settle();
    http.expectOne('/api/bookmarks/collections/' + ID).flush(null);
    await settle();
    http.expectOne('/api/bookmarks/collections').flush([testCard(ID)]);
    await settle();
    expect(stored()).toEqual([]);
    expect(element.querySelector('[role="alert"]')).toBeNull();
  });

  it('knows what was saved before when somebody saves while the list is on its way', async () => {
    const { http, settle } = setUp(new StubAuthProvider().signIn());
    http.expectOne('/api/bookmarks').flush([]);
    const list = http.expectOne('/api/bookmarks/collections');
    const saves = TestBed.inject(SavedCollections);
    void saves.toggle(testCard(ID));
    http.expectOne('/api/bookmarks/collections/' + ID).flush(null);
    list.flush([testCard('1')]);
    await settle();
    http.expectOne('/api/bookmarks/collections').flush([testCard(ID), testCard('1')]);
    await settle();
    expect([saves.has('1'), saves.has(ID), saves.loading()]).toEqual([true, true, false]);
  });
});
