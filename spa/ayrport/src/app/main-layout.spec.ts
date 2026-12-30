import { TestBed } from '@angular/core/testing';
import { provideTestApp, StubAuthProvider } from '@jagveerllc/platform/testing';
import { provideTestInstance, type TestInstance } from '@/core/instance.testing';
import { provideTestWorkspaces } from '@/core/workspaces/workspace.testing';
import { MainLayout } from './main-layout';

function open(config: TestInstance = {}, auth = new StubAuthProvider()): HTMLElement {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    providers: [
      provideTestApp({ auth }),
      provideTestInstance(config),
      provideTestWorkspaces(auth.isAuthenticated() ? undefined : []),
    ],
  });
  const fixture = TestBed.createComponent(MainLayout);
  fixture.detectChanges();
  return fixture.nativeElement as HTMLElement;
}

const linksIn = (page: Element) =>
  [...page.querySelectorAll('a')].map((a) => [a.textContent?.trim(), a.getAttribute('href')]);

/** The pages in the bar on top, which the bar below has too. */
function nav(config: TestInstance = {}, auth = new StubAuthProvider()) {
  const page = open(config, auth);
  const pages = linksIn(page.querySelector('.appbar nav')!);
  expect(linksIn(page.querySelector('[data-testid="tab-bar"]')!)).toEqual(pages);
  return pages;
}

describe('MainLayout', () => {
  it('has the catalog for visitors, and the workspace for people who signed in', () => {
    expect(nav()).toEqual([
      ['Discover', '/artifacts'],
      ['Collections', '/collections'],
      ['Explore', '/explore'],
      ['Studio', '/studio'],
    ]);
    expect(nav({}, new StubAuthProvider().signIn()).at(-1)).toEqual(['Studio', '/w/arcade']);
  });

  it('has a bell for people who signed in, unless the instance hides their notifications', () => {
    const bell = (page: HTMLElement) => page.querySelector('.appbar [href="/notifications"]');
    expect(bell(open())).toBeNull();
    expect(bell(open({}, new StubAuthProvider().signIn()))?.textContent).toContain('Notifications');
    const without = { customization: { navigation: { hidden: ['notifications'] } } };
    expect(bell(open(without, new StubAuthProvider().signIn()))).toBeNull();
  });

  it('has what a visitor saved in its place, and in the menu of people who signed in', () => {
    const saved = (page: HTMLElement) => page.querySelector('.appbar [data-testid="to-saved"]');
    expect(saved(open())?.textContent).toContain('Saved');
    expect(saved(open())?.getAttribute('href')).toBe('/saved');
    expect(saved(open({}, new StubAuthProvider().signIn()))).toBeNull();
    const without = { customization: { navigation: { hidden: ['saved'] } } };
    expect(saved(open(without))).toBeNull();
    const closed = { customization: { features: { publicAccess: false } } };
    expect(saved(open(closed))).toBeNull();
  });

  it('keeps navigation independent of old enabled formats', () => {
    expect(nav({ kinds: ['game', 'story', 'poem'] })).toEqual(nav());
    expect(nav({ kinds: ['poem'] })).toEqual([['Studio', '/studio']]);
  });

  it('shows a visitor no catalog that needs sign-in', () => {
    const closed = { customization: { features: { publicAccess: false } } };
    expect(nav(closed)).toEqual([['Studio', '/studio']]);
  });
});
