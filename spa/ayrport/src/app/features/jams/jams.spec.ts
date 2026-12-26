import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import type { Type } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { ConfirmService } from '@jagveerllc/platform/ui';
import { StubAuthProvider, provideStubAuth } from '@jagveerllc/platform/testing';
import { provideTestInstance } from '@/core/instance.testing';
import type { Jam, JamDetails, JamEntry } from './jam';
import { JamBanner } from './jam-banner';
import { JamPage } from './jam.page';
import { JamsPage } from './jams.page';

const JAM: Jam = {
  id: 'j1',
  title: 'Winter jam',
  theme: 'Only one light',
  description: 'Anything goes.',
  startsAt: '2026-12-01T10:00:00Z',
  endsAt: '2026-12-08T10:00:00Z',
  votingEndsAt: '2026-12-15T10:00:00Z',
  phase: 'open',
  entries: 0,
};

const entry = (id: string, more: Partial<JamEntry> = {}): JamEntry => ({
  game: { kind: 'game', id, slug: id, title: `Game ${id}`, description: '' },
  mine: false,
  voted: false,
  votes: null,
  ...more,
});

const details = (more: Partial<JamDetails> = {}, phase: Jam['phase'] = 'open'): JamDetails => ({
  jam: { ...JAM, phase },
  canManage: false,
  entries: [],
  enterable: [],
  votesLeft: 3,
  ...more,
});

describe('Game jams', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  const http = () => TestBed.inject(HttpTestingController);

  function setUp(signedIn = true) {
    const auth = new StubAuthProvider();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([
          { path: 'jams', component: JamsPage },
          { path: 'jams/:jamId', component: JamPage },
        ]),
        provideTestInstance(),
        provideStubAuth(signedIn ? auth.signIn() : auth),
      ],
    });
  }

  async function open(url: string, answer: object, signedIn = true) {
    setUp(signedIn);
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(url);
    http().expectOne(`/api${url}`).flush(answer);
    const settle = async () => {
      await new Promise((resolve) => setTimeout(resolve));
      await harness.fixture.whenStable();
      harness.detectChanges();
    };
    await settle();
    const page = harness.routeNativeElement!;
    const button = (name: string) =>
      [...page.querySelectorAll('button')].find((item) => item.textContent!.includes(name));
    /** Answers the page's request, and the one that reads the jam again. */
    const change = async (method: string, path: string, after: JamDetails) => {
      http()
        .expectOne({ method, url: `/api${url}${path}` })
        .flush(null);
      await settle();
      http().expectOne(`/api${url}`).flush(after);
      await settle();
    };
    return { page, button, change, settle };
  }

  function banner(type: Type<JamBanner>, items: Partial<Jam>[], listed = false) {
    setUp(false);
    const fixture = TestBed.createComponent(type);
    fixture.componentRef.setInput('listed', listed);
    http()
      .expectOne('/api/jams')
      .flush({ items: items.map((jam) => ({ ...JAM, ...jam })), canManage: false });
    fixture.detectChanges();
    return (fixture.nativeElement as HTMLElement).querySelector('a');
  }

  it('shows the jam that is on before the next one, on the first page', () => {
    const link = banner(JamBanner, [
      { id: 'later', phase: 'upcoming' },
      { id: 'next', phase: 'upcoming' },
      { id: 'now', phase: 'voting' },
      { id: 'old', phase: 'over' },
    ]);
    expect(link!.getAttribute('href')).toBe('/jams/now');
    expect(link!.textContent).toContain('Voting until');
  });

  it('shows the next jam when none is on, and nothing when there is only an old one', () => {
    const upcoming: Partial<Jam>[] = [
      { id: 'later', phase: 'upcoming' },
      { id: 'next', phase: 'upcoming', theme: null },
    ];
    expect(banner(JamBanner, upcoming)!.getAttribute('href')).toBe('/jams/next');
    TestBed.resetTestingModule();
    expect(banner(JamBanner, [{ phase: 'over' }])).toBeNull();
    TestBed.resetTestingModule();
    // The Games page still leads to the results.
    expect(banner(JamBanner, [{ phase: 'over' }], true)!.getAttribute('href')).toBe('/jams');
  });

  it('enters a game of the person’s, and takes it out again', async () => {
    const enterable = [
      { id: 'g1', title: 'Lantern', workspaceId: 'w' },
      { id: 'g2', title: 'Lighthouse', workspaceId: 'w' },
    ];
    const { page, button, change } = await open('/jams/j1', details({ enterable }));
    expect(page.querySelector('[data-testid=jam-theme]')!.textContent).toContain('Only one light');
    const select = page.querySelector('select')!;
    select.value = 'g2';
    button('Enter')!.click();
    const entered = details({ enterable, entries: [entry('g2', { mine: true })] });
    await change('PUT', '/entries/g2', entered);
    expect([...page.querySelectorAll('option')].map((option) => option.textContent)).toEqual([
      'Lantern',
    ]);
    button('Take out')!.click();
    await change('DELETE', '/entries/g2', details({ enterable }));
    expect(page.querySelector('app-game-tile')).toBeNull();
  });

  it('votes, takes a vote back, and stops at the last one', async () => {
    const { page, change } = await open(
      '/jams/j1',
      details(
        { votesLeft: 1, entries: [entry('a'), entry('b'), entry('c', { mine: true })] },
        'voting'
      )
    );
    const votes = () => [...page.querySelectorAll<HTMLButtonElement>('[aria-pressed]')];
    // Their own game has no button.
    expect(votes()).toHaveLength(2);
    votes()[0].click();
    await change(
      'PUT',
      '/votes/a',
      details({ votesLeft: 0, entries: [entry('a', { voted: true }), entry('b')] }, 'voting')
    );
    expect(votes().map((vote) => [vote.getAttribute('aria-pressed'), vote.disabled])).toEqual([
      ['true', false],
      ['false', true],
    ]);
    expect(page.querySelector('[data-testid=votes-left]')!.textContent).toContain(
      'used your votes'
    );
    votes()[0].click();
    await change('DELETE', '/votes/a', details({ entries: [entry('a'), entry('b')] }, 'voting'));
    expect(page.querySelector('[data-testid=votes-left]')!.textContent).toContain('3 votes left');
  });

  it('asks a visitor to sign in to vote, and shows everyone the result', async () => {
    const { page, button } = await open(
      '/jams/j1',
      details({ entries: [entry('a')] }, 'voting'),
      false
    );
    expect(button('Sign in to vote')).toBeDefined();
    expect(page.querySelector('[aria-pressed]')).toBeNull();
    TestBed.resetTestingModule();
    const result = await open(
      '/jams/j1',
      details({ entries: [entry('a', { votes: 4 }), entry('b', { votes: 0 })] }, 'over'),
      false
    );
    const votes = [...result.page.querySelectorAll('[data-testid=jam-votes]')].map((item) =>
      item.textContent!.replace(/\s+/g, ' ').trim()
    );
    expect(votes).toEqual(['4 votes Winner', '0 votes']);
  });

  it('keeps the theme for the start, and says when a jam is gone', async () => {
    const { page } = await open('/jams/j1', {
      ...details(),
      jam: { ...JAM, theme: null, phase: 'upcoming' },
    });
    expect(page.textContent).toContain('The theme shows when the jam starts.');
    TestBed.resetTestingModule();
    setUp();
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/jams/gone');
    http().expectOne('/api/jams/gone').flush(null, { status: 404, statusText: 'Not Found' });
    await harness.fixture.whenStable();
    harness.detectChanges();
    expect(harness.routeNativeElement!.textContent).toContain(
      'This game jam doesn’t exist any more.'
    );
  });

  it('lets an operator start a jam, change it and delete it', async () => {
    const { page, button, settle } = await open('/jams', { items: [], canManage: true });
    button('New game jam')!.click();
    await settle();
    const fill = (name: string, value: string) => {
      const field = page.querySelector<HTMLInputElement>(`[name=${name}]`)!;
      field.value = value;
      field.dispatchEvent(new Event('input'));
    };
    fill('title', 'Winter jam');
    fill('theme', 'Only one light');
    fill('startsAt', '2026-12-01T10:00');
    fill('endsAt', '2026-12-08T10:00');
    fill('votingEndsAt', '2026-12-15T10:00');
    button('Create')!.click();
    const created = http().expectOne({ method: 'POST', url: '/api/jams' });
    expect(created.request.body).toEqual({
      title: 'Winter jam',
      theme: 'Only one light',
      description: '',
      startsAt: new Date('2026-12-01T10:00').toISOString(),
      endsAt: new Date('2026-12-08T10:00').toISOString(),
      votingEndsAt: new Date('2026-12-15T10:00').toISOString(),
    });
    created.flush(JAM);
    await settle();
    await vi.waitFor(() => expect(TestBed.inject(Router).url).toBe('/jams/j1'));
    (await vi.waitFor(() => http().expectOne('/api/jams/j1'))).flush(details({ canManage: true }));
    await settle();

    const jam = document.querySelector<HTMLElement>('app-jam')!;
    const act = (name: string) =>
      [...jam.querySelectorAll('button')]
        .find((item) => item.textContent!.trim() === name)!
        .click();
    act('Edit');
    await settle();
    expect(jam.querySelector<HTMLInputElement>('[name=title]')!.value).toBe('Winter jam');
    act('Save');
    http().expectOne({ method: 'PUT', url: '/api/jams/j1' }).flush(JAM);
    await settle();
    http()
      .expectOne('/api/jams/j1')
      .flush(details({ canManage: true }));
    await settle();

    vi.spyOn(TestBed.inject(ConfirmService), 'ask').mockResolvedValue(true);
    act('Delete');
    await settle();
    http().expectOne({ method: 'DELETE', url: '/api/jams/j1' }).flush(null);
    await vi.waitFor(() => expect(TestBed.inject(Router).url).toBe('/jams'));
    // The page asks a moment after the address has changed.
    (await vi.waitFor(() => http().expectOne('/api/jams'))).flush({ items: [], canManage: true });
  });
});
