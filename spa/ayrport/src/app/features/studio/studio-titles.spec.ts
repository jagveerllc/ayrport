import { Location } from '@angular/common';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Announcer } from '@jagveerllc/platform/ui';
import { type TestInstance, provideTestInstance, withoutAuthoring } from '@/core/instance.testing';
import { testWorkspace } from '@/core/workspaces/workspace.testing';
import { StudioTitles } from './studio-titles';

const workspace = signal(testWorkspace({ id: 'ws_1' }));

@Component({
  imports: [StudioTitles],
  template: `<app-studio-titles [workspace]="workspace()" [canCreate]="true" />`,
})
class Host {
  readonly workspace = workspace;
}

@Component({ template: '' })
class Title {}

const title = (id: string, more: object = {}) => ({
  kind: 'game',
  id,
  slug: id,
  title: `Title ${id}`,
  description: '',
  audience: 'Public',
  isPublished: true,
  isHidden: false,
  hasValidatedRelease: true,
  canReturn: false,
  ...more,
});

async function open(address = '/', config: TestInstance = { kinds: ['game', 'image'] }) {
  workspace.set(testWorkspace({ id: 'ws_1' }));
  TestBed.configureTestingModule({
    providers: [
      provideRouter([
        { path: '', component: Host },
        { path: 'w/:slug/games/:id', component: Title },
      ]),
      provideHttpClient(),
      provideHttpClientTesting(),
      provideTestInstance(config),
    ],
  });
  const harness = await RouterTestingHarness.create(address);
  const element = harness.routeNativeElement!;
  const http = TestBed.inject(HttpTestingController);
  const settle = async () => {
    await new Promise((resolve) => setTimeout(resolve));
    harness.detectChanges();
  };
  return {
    harness,
    element,
    settle,
    address: () => TestBed.inject(Router).url,
    /** Answers the one request that waits, and says what it asked for. */
    answer: async (items: unknown[], total = items.length) => {
      await settle();
      const waiting = http.expectOne((r) => r.url.startsWith('/api/workspaces/'));
      waiting.flush({ items, nextCursor: null, total });
      await settle();
      const { params } = waiting.request;
      return Object.fromEntries(params.keys().map((key) => [key, params.get(key)]));
    },
    fail: async () => {
      await settle();
      http
        .expectOne((r) => r.url.startsWith('/api/workspaces/'))
        .flush(null, { status: 503, statusText: 'Unavailable' });
      await settle();
    },
    shown: () =>
      [...element.querySelectorAll('[data-testid="studio-title"] h3')].map((h) => h.textContent),
    choose: async (filter: string, value: string) => {
      const select = element.querySelector<HTMLSelectElement>(`[data-testid="filter-${filter}"]`)!;
      select.value = value;
      select.dispatchEvent(new Event('change'));
      await settle();
    },
  };
}

const link = (element: Element, name: string) =>
  element.querySelector<HTMLAnchorElement>(`a[aria-label="${name}"]`)!;

const count = (element: Element) =>
  element.querySelector('[data-testid="titles-count"]')!.textContent.trim();

const button = (element: Element, text: string) =>
  [...element.querySelectorAll('button')].find((b) => b.textContent.trim() === text);

describe('StudioTitles', () => {
  afterEach(() => {
    vi.useRealTimers();
    TestBed.inject(HttpTestingController).verify();
  });

  it.each([true, false])('leads straight to the editor only with authoring: %s', async (on) => {
    const { element, answer } = await open('/', {
      kinds: ['story', 'poem'],
      customization: on ? {} : withoutAuthoring,
    });
    await answer([title('a', { kind: 'poem', isPublished: false })]);
    expect(element.textContent).toContain('Manage poem');
    expect(element.textContent.includes('Continue editing')).toBe(on);
  });

  it('shows a page of the titles, how many there are, and links to the other pages', async () => {
    const { element, address, answer, shown } = await open();
    expect(await answer([title('a'), title('b', { kind: 'image' })], 912)).toEqual({
      page: '1',
      limit: '20',
    });
    expect(shown()).toEqual(['Title a', 'Title b']);
    expect(count(element)).toBe('1–2 of 912 titles');
    expect(element.querySelector('a[href="/w/arcade/games/b"]')!.textContent).toContain(
      'Manage graphic'
    );
    const pagers = [...element.querySelectorAll('nav')];
    expect(pagers.map((nav) => nav.getAttribute('aria-label'))).toEqual([
      'Pages, above the titles',
      'Pages, below the titles',
    ]);
    for (const pager of pagers) {
      expect([...pager.querySelectorAll('li')].map((li) => li.textContent.trim())).toEqual([
        '',
        '1',
        '2',
        '3',
        '4',
        '5',
        '…',
        '46',
        '',
      ]);
      expect(link(pager, 'Page 1').getAttribute('aria-current')).toBe('page');
      expect(link(pager, 'Previous page').hasAttribute('href')).toBe(false);
      expect(link(pager, 'Previous page').getAttribute('aria-disabled')).toBe('true');
      expect(link(pager, 'Next page').getAttribute('href')).toBe('/?page=2');
      expect(link(pager, 'Page 46').getAttribute('href')).toBe('/?page=46');
    }
    link(element, 'Page 46').click();
    expect(await answer([title('z')], 912)).toEqual({ page: '46', limit: '20' });
    expect(address()).toBe('/?page=46');
    expect(shown()).toEqual(['Title z']);
    expect(count(element)).toBe('901–901 of 912 titles');
    expect(link(element, 'Page 46').getAttribute('aria-current')).toBe('page');
    expect(link(element, 'Next page').hasAttribute('href')).toBe(false);
    // The first page has the address without a number.
    expect(link(element, 'Page 1').getAttribute('href')).toBe('/');
  });

  it('keeps who turns the page above the list there, and takes everybody else to its top', async () => {
    const scroll = vi.fn();
    Element.prototype.scrollIntoView = scroll;
    const { harness, element, answer } = await open();
    document.body.append(harness.fixture.nativeElement);
    const turn = async (from: number, name: string, titles: unknown[], total: number) => {
      const next = link(element.querySelectorAll('nav')[from], name);
      next.focus();
      next.click();
      await answer(titles, total);
      return next;
    };
    await answer([title('a')], 60);
    expect(document.activeElement).toBe(document.body);
    const announce = vi.spyOn(TestBed.inject(Announcer), 'announce');
    const next = await turn(0, 'Next page', [title('b')], 60);
    expect(document.activeElement).toBe(next);
    expect(announce).toHaveBeenCalledExactlyOnceWith('Page 2 of 3');
    expect(scroll).not.toHaveBeenCalled();

    await turn(1, 'Page 1', [title('a')], 60);
    expect(document.activeElement!.textContent).toContain('1–1 of 60 titles');
    expect(scroll).toHaveBeenCalledOnce();
  });

  it('goes to the last page when the one in the address is not there', async () => {
    const { element, address, answer } = await open('/?q=tide&page=9');
    expect(await answer([], 41)).toEqual({ q: 'tide', page: '9', limit: '20' });
    expect(await answer([title('z')], 41)).toEqual({ q: 'tide', page: '3', limit: '20' });
    expect(address()).toBe('/?q=tide&page=3');
    expect(count(element)).toBe('41–41 of 41 titles');
  });

  it('says how many titles there are when one page has them all', async () => {
    const { element, answer } = await open('/?page=0');
    expect(await answer([title('a')])).toEqual({ page: '1', limit: '20' });
    expect(count(element)).toBe('1 title');
    expect(element.querySelector('nav')).toBeNull();
  });

  it('gives every status a color of its own', async () => {
    const { element, answer } = await open();
    await answer([
      title('a', { isPublished: false }),
      title('b'),
      title('c', { isPublished: false, canReturn: true }),
      title('d', { isHidden: true }),
    ]);
    const badges = [...element.querySelectorAll('.badge')];
    expect(badges.map((badge) => [badge.textContent, badge.className])).toEqual([
      ['Draft', 'badge badge-info'],
      ['Published', 'badge badge-success'],
      ['Offline', 'badge'],
      ['Hidden', 'badge badge-danger'],
    ]);
  });

  it('shows what went wrong, and tries again', async () => {
    const { element, answer, fail, shown } = await open('/?page=2');
    await fail();
    expect(element.querySelector('nav')).toBeNull();
    button(element, 'Try again')!.click();
    expect(await answer([title('b')], 21)).toEqual({ page: '2', limit: '20' });
    expect(shown()).toEqual(['Title b']);
  });

  it('narrows the list by type, status and access, and keeps that in the address', async () => {
    const { element, address, answer, choose, shown } = await open('/?page=2');
    await answer([title('a')], 21);
    await choose('kind', 'image');
    // What is there stays until the answer is.
    expect(shown()).toEqual(['Title a']);
    // The page of the longer list means nothing here.
    expect(await answer([title('b')])).toEqual({ kind: 'image', page: '1', limit: '20' });
    await choose('state', 'Draft');
    await answer([title('b')]);
    await choose('audience', 'Team');
    expect(await answer([])).toEqual({
      kind: 'image',
      state: 'Draft',
      audience: 'Team',
      page: '1',
      limit: '20',
    });
    expect(address()).toBe('/?kind=image&state=Draft&audience=Team');
    expect(element.textContent).toContain('None of your titles match.');
    button(element, 'Show all titles')!.click();
    expect(await answer([title('a')])).toEqual({ page: '1', limit: '20' });
    expect(address()).toBe('/');
    expect(document.activeElement).toBe(element.querySelector('input[type=search]'));
    expect(shown()).toEqual(['Title a']);
  });

  it('searches once typing pauses, together with a filter chosen meanwhile', async () => {
    const { element, address, answer, choose } = await open();
    await answer([title('a')]);
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    const box = element.querySelector<HTMLInputElement>('input[type=search]')!;
    const type = (text: string) => {
      box.value = text;
      box.dispatchEvent(new Event('input'));
    };
    type('ti');
    vi.advanceTimersByTime(299);
    type('tide ');
    vi.advanceTimersByTime(299);
    expect(address()).toBe('/');
    vi.advanceTimersByTime(1);
    vi.useRealTimers();
    expect(await answer([title('a')])).toEqual({ q: 'tide', page: '1', limit: '20' });
    expect(box.value).toBe('tide ');
    type('tide mill');
    await choose('state', 'Published');
    expect(await answer([])).toEqual({
      q: 'tide mill',
      state: 'Published',
      page: '1',
      limit: '20',
    });
  });

  it('opens with what its address asks for, and leaves out what it does not know', async () => {
    const { element, answer } = await open('/?q=tide&state=Offline&audience=Nobody&kind=film');
    expect(await answer([])).toEqual({ q: 'tide', state: 'Offline', page: '1', limit: '20' });
    expect(element.querySelector<HTMLInputElement>('input[type=search]')!.value).toBe('tide');
    expect(element.querySelector<HTMLSelectElement>('[data-testid="filter-state"]')!.value).toBe(
      'Offline'
    );
  });

  it('goes back to the title that was opened, on the page where it was', async () => {
    const { harness, element, answer, address, settle } = await open('/?kind=game');
    await answer([title('a')], 60);
    link(element, 'Page 3').click();
    await answer([title('b'), title('c')], 60);
    element.querySelector<HTMLElement>('[data-title="c"]')!.click();
    await settle();
    expect(address()).toBe('/w/arcade/games/c');

    const scroll = vi.fn();
    Element.prototype.scrollIntoView = scroll;
    document.body.append(harness.fixture.nativeElement);
    TestBed.inject(Router).setUpLocationChangeListener();
    TestBed.inject(Location).back();
    expect(await answer([title('b'), title('c')], 60)).toEqual({
      kind: 'game',
      page: '3',
      limit: '20',
    });
    expect(address()).toBe('/?kind=game&page=3');
    expect(document.activeElement!.getAttribute('data-title')).toBe('c');
    expect(scroll).toHaveBeenCalledOnce();
  });

  it('never shows the titles of another workspace', async () => {
    const { answer, shown, settle } = await open();
    await answer([title('a')]);
    workspace.set(testWorkspace({ id: 'ws_2' }));
    await settle();
    expect(shown()).toEqual([]);
    await answer([title('z')]);
    expect(shown()).toEqual(['Title z']);
  });

  it('has no choice of a type where there is only one', async () => {
    const { element, answer } = await open('/', { kinds: ['game'] });
    await answer([title('a')]);
    expect(element.querySelector('[data-testid="filter-kind"]')).toBeNull();
    expect(element.querySelector('[data-testid="filter-state"]')).not.toBeNull();
  });
});
