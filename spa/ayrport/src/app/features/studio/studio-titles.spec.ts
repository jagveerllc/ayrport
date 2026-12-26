import { Location } from '@angular/common';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { type TestInstance, provideTestInstance } from '@/core/instance.testing';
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
    answer: async (items: unknown[], nextCursor: string | null = null) => {
      await settle();
      const waiting = http.expectOne((r) => r.url.startsWith('/api/workspaces/'));
      waiting.flush({ items, nextCursor });
      await settle();
      const { params } = waiting.request;
      return Object.fromEntries(params.keys().map((key) => [key, params.get(key)]));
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

const button = (element: Element, text: string) =>
  [...element.querySelectorAll('button')].find((b) => b.textContent.trim() === text);

describe('StudioTitles', () => {
  afterEach(() => {
    vi.useRealTimers();
    TestBed.inject(HttpTestingController).verify();
  });

  it('shows the titles page by page', async () => {
    const { element, answer, shown } = await open();
    expect(await answer([title('a'), title('b', { kind: 'image' })], 'after-b')).toEqual({
      limit: '20',
    });
    expect(shown()).toEqual(['Title a', 'Title b']);
    expect(element.querySelector('a[href="/w/arcade/works/b"]')!.textContent).toContain(
      'Manage graphic'
    );
    button(element, 'More titles')!.click();
    expect(await answer([title('c')])).toEqual({ limit: '20', cursor: 'after-b' });
    expect(shown()).toEqual(['Title a', 'Title b', 'Title c']);
    expect(button(element, 'More titles')).toBeUndefined();
  });

  it('narrows the list by type, status and access, and keeps that in the address', async () => {
    const { element, address, answer, choose, shown } = await open();
    await answer([title('a')]);
    await choose('kind', 'image');
    // What is there stays until the answer is.
    expect(shown()).toEqual(['Title a']);
    expect(await answer([title('b')])).toEqual({ kind: 'image', limit: '20' });
    await choose('state', 'Draft');
    await answer([title('b')]);
    await choose('audience', 'Team');
    expect(await answer([])).toEqual({
      kind: 'image',
      state: 'Draft',
      audience: 'Team',
      limit: '20',
    });
    expect(address()).toBe('/?kind=image&state=Draft&audience=Team');
    expect(element.textContent).toContain('None of your titles match.');
    button(element, 'Show all titles')!.click();
    expect(await answer([title('a')])).toEqual({ limit: '20' });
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
    expect(await answer([title('a')])).toEqual({ q: 'tide', limit: '20' });
    expect(box.value).toBe('tide ');
    type('tide mill');
    await choose('state', 'Published');
    expect(await answer([])).toEqual({ q: 'tide mill', state: 'Published', limit: '20' });
  });

  it('opens with what its address asks for, and leaves out what it does not know', async () => {
    const { element, answer } = await open('/?q=tide&state=Offline&audience=Nobody&kind=film');
    expect(await answer([])).toEqual({ q: 'tide', state: 'Offline', limit: '20' });
    expect(element.querySelector<HTMLInputElement>('input[type=search]')!.value).toBe('tide');
    expect(element.querySelector<HTMLSelectElement>('[data-testid="filter-state"]')!.value).toBe(
      'Offline'
    );
  });

  it('goes back to the title that was opened, as far down as the list was', async () => {
    const { harness, answer, address, settle } = await open('/?kind=game');
    await answer([title('a')], 'after-a');
    button(harness.routeNativeElement!, 'More titles')!.click();
    await answer([title('b')], 'after-b');
    harness.routeNativeElement!.querySelector<HTMLElement>('[data-title="b"]')!.click();
    await settle();
    expect(address()).toBe('/w/arcade/games/b');

    const scroll = vi.fn();
    Element.prototype.scrollIntoView = scroll;
    document.body.append(harness.fixture.nativeElement);
    TestBed.inject(Router).setUpLocationChangeListener();
    TestBed.inject(Location).back();
    await answer([title('a')], 'after-a');
    expect(await answer([title('b')], 'after-b')).toEqual({
      kind: 'game',
      limit: '20',
      cursor: 'after-a',
    });
    expect(address()).toBe('/?kind=game');
    expect(document.activeElement!.getAttribute('data-title')).toBe('b');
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
