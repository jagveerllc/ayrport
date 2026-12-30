import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { afterEach, describe, expect, it } from 'vitest';
import type { PublicationKind } from '@/api/types';
import { formatCount, formatDuration, type GamePlayStats, type PlayDay } from './play-stats';
import { StudioPlaysComponent } from './studio-plays';
import { StudioSale, type Offer } from './studio-sale';

const url = '/api/workspaces/ws_1/games/g-1/stats';

function days(count: number, plays: (i: number) => number): PlayDay[] {
  const today = Date.UTC(2026, 11, 10);
  return Array.from({ length: count }, (_, i) => ({
    day: new Date(today - (count - 1 - i) * 86_400_000).toISOString().slice(0, 10),
    plays: plays(i),
    signedInPlays: plays(i),
    players: Math.min(plays(i), 2),
  }));
}

function stats(count: number, plays: (i: number) => number): GamePlayStats {
  const daily = days(count, plays);
  const total = daily.reduce((sum, d) => sum + d.plays, 0);
  return {
    days: count,
    daily,
    plays: total,
    signedInPlays: total,
    players: 3,
    allTimePlays: 12_900,
    returningPlayers: 1,
    loadTime: null,
    playTime: null,
    sources: [],
    devices: [],
    releases: [],
    errors: [],
  };
}

describe('StudioPlaysComponent', () => {
  const sale = {
    sellerPage: () => 'https://account.example.test/marketplace?view=sell',
    offer: signal<Partial<Offer> | null>(null),
  };
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  async function render(kind: PublicationKind = 'game', seller = false, price = 300) {
    TestBed.configureTestingModule({
      imports: [StudioPlaysComponent],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: StudioSale, useValue: sale },
      ],
    });
    const fixture = TestBed.createComponent(StudioPlaysComponent);
    fixture.componentRef.setInput('workspaceId', 'ws_1');
    fixture.componentRef.setInput('item', { id: 'g-1', kind, paid: price > 100, price });
    fixture.componentRef.setInput('seller', seller);
    fixture.detectChanges();
    return {
      fixture,
      http: TestBed.inject(HttpTestingController),
      element: fixture.nativeElement as HTMLElement,
    };
  }

  async function flush(
    fixture: { whenStable(): Promise<unknown>; detectChanges(): void },
    request: { flush(body: unknown): void },
    body: unknown
  ) {
    request.flush(body);
    await fixture.whenStable();
    fixture.detectChanges();
  }

  it('shows the figures, and every day in the chart and its table', async () => {
    const { fixture, http, element } = await render();
    const request = http.expectOne((r) => r.url === url);
    expect(request.request.params.get('days')).toBe('30');
    await flush(
      fixture,
      request,
      stats(30, (i) => (i % 3 === 0 ? i : 0))
    );

    expect(element.querySelector('[data-testid="plays-total"]')?.textContent?.trim()).toBe('135');
    expect(element.querySelector('[data-testid="plays-players"]')?.textContent?.trim()).toBe('3');
    expect(element.querySelector('[data-testid="plays-all-time"]')?.textContent?.trim()).toBe(
      '12.9K'
    );
    // Days 0, 3, …, 27 have plays except day 0 (0 plays): nine columns.
    expect(element.querySelectorAll('app-column-chart path').length).toBe(9);
    const rows = [...element.querySelectorAll('app-column-chart tbody tr')].map((row) =>
      [...row.children].map((cell) => cell.textContent?.trim())
    );
    expect(rows.length).toBe(30);
    expect(rows[27]).toEqual(['Tue, Dec 8', '27', '27', '2']);
    expect(element.querySelector('[data-testid="plays-load-time"]')?.textContent).toContain(
      'No load times in the last 30 days'
    );
  });

  it('shows the median load time and the time 9 in 10 plays load within', async () => {
    const { fixture, http, element } = await render();
    await flush(
      fixture,
      http.expectOne((r) => r.url === url),
      {
        ...stats(30, () => 2),
        loadTime: { plays: 41, medianMilliseconds: 806, slowestTenthMilliseconds: 2_450 },
      }
    );

    const text = (id: string) =>
      element.querySelector(`[data-testid="${id}"]`)?.textContent?.trim();
    expect(text('load-median')).toBe('810 ms');
    expect(text('load-slowest-tenth')).toBe('2.5 s');
    expect(text('load-plays')).toBe('41');
    expect(element.querySelector('[data-testid="plays-load-time"]')?.textContent).not.toContain(
      'No load times'
    );
  });

  it('shows how players came, what they played on, and how each version did', async () => {
    const { fixture, http, element } = await render();
    const build = { releaseId: 'r-2', version: '1.4.0', createdAt: '2026-12-08T09:00:00Z' };
    await flush(
      fixture,
      http.expectOne((r) => r.url === url),
      {
        ...stats(30, () => 2),
        playTime: { plays: 50, medianSeconds: 95, totalSeconds: 7_500 },
        sources: [
          { name: 'explore', plays: 30 },
          { name: 'news.example.com', plays: 15 },
          { name: null, plays: 15 },
        ],
        devices: [{ name: 'phone', plays: 60 }],
        releases: [
          {
            ...build,
            plays: 40,
            medianSeconds: 95,
            medianLoadMilliseconds: 810,
            playsWithErrors: 3,
          },
          {
            ...{ releaseId: 'r-1', version: null, createdAt: null, plays: 20, medianSeconds: null },
            ...{ medianLoadMilliseconds: null, playsWithErrors: 0 },
          },
        ],
        errors: [
          { releaseId: 'r-2', type: 'TypeError', file: 'game.js', line: 12, column: 4, plays: 3 },
          { releaseId: 'r-0', type: 'Error', file: 'index.wasm', line: 0, column: 0, plays: 1 },
        ],
      }
    );
    const text = (id: string) =>
      element.querySelector(`[data-testid="${id}"]`)?.textContent?.replace(/\s+/g, ' ').trim();
    const cells = (id: string, selector: string) =>
      [...element.querySelectorAll(`[data-testid="${id}"] ${selector}`)].map((row) =>
        row.textContent?.replace(/\s+/g, ' ').trim()
      );
    expect(text('plays-returning')).toBe('1 came back on another day');
    expect(text('plays-time')).toBe('1 min 35 s');
    expect(element.textContent).toContain('2 h 5 min altogether');
    expect(cells('plays-sources', 'li')).toEqual([
      'Explore 30 (50%)',
      'news.example.com 15 (25%)',
      'Not known 15 (25%)',
    ]);
    expect(cells('plays-devices', 'li')).toEqual(['Phones 60 (100%)']);
    expect(cells('plays-builds', 'tbody tr > *')).toEqual([
      ...['1.4.0', '40', '1 min 35 s', '810 ms', '3'],
      ...['A deleted version', '20', '–', '–', '0'],
    ]);
    expect(cells('plays-errors', 'li')).toEqual([
      'TypeError in game.js:12:4 1.4.0 · 3 plays',
      'Error in index.wasm A deleted version · 1 play',
    ]);
  });

  it.each([
    ['story', 'Reads', 'readers', true],
    ['poem', 'Reads', 'readers', false],
    ['image', 'Views', 'visitors', false],
    ['track', 'Listens', 'listeners', false],
  ] as const)(
    'counts a %s as %s, without what only a game has',
    async (kind, title, people, timed) => {
      const { fixture, http, element } = await render(kind);
      const version = {
        releaseId: 'r-1',
        version: null,
        createdAt: '2026-12-08T09:00:00Z',
        plays: 60,
      };
      await flush(
        fixture,
        http.expectOne((r) => r.url === url),
        {
          ...stats(30, () => 2),
          sources: [{ name: 'explore', plays: 60 }],
          releases: [
            { ...version, medianSeconds: null, medianLoadMilliseconds: null, playsWithErrors: 0 },
          ],
        }
      );
      const text = element.textContent!.replace(/\s+/g, ' ');
      const headers = [...element.querySelectorAll('[data-testid="plays-builds"] thead th')];
      expect(element.querySelector('h2')?.textContent).toBe(title);
      expect(headers.map((th) => th.textContent)).toEqual([
        'Version',
        title,
        ...(timed ? ['Time read'] : []),
      ]);
      expect(text).toContain(`Signed-in ${people}`);
      expect(text).toContain(`Where ${people} came from`);
      expect(text.includes('Time read, median')).toBe(timed);
      expect(text).not.toMatch(/Load time|errors|Plays|[Pp]layers/);
    }
  );

  it('says what the title sold over the same days, to the owner who sells it', async () => {
    const { fixture, http, element } = await render('story', true);
    const plays = (days: number) =>
      http.expectOne((r) => r.url === url && r.params.get('days') === `${days}`);
    const sales = (days: number) =>
      http.expectOne(
        (r) => r.url === '/api/games/g-1/listing/sales' && r.params.get('days') === `${days}`
      );
    const section = () =>
      element.querySelector('app-studio-sales')?.textContent?.replace(/\s+/g, ' ').trim();
    await flush(
      fixture,
      plays(30),
      stats(30, () => 2)
    );
    const sold = {
      kind: 'sale',
      currency: 'usd',
      period: { count: 3, returned: 1, net: 900, share: 424 },
      allTime: { count: 12, returned: 1, net: 3600, share: 2756 },
    };
    await flush(fixture, sales(30), { sales: [sold] });
    expect(section()).toBe(
      'SalesSold31 refundedYou earned $4.24 of $9.00 before tax Sold altogether 12Earned altogether $27.56 ' +
        'What you earned is after our fee, the payment costs and refunds. See each sale and your payouts'
    );
    [...element.querySelectorAll('button')].find((b) => b.textContent?.includes('7 days'))!.click();
    fixture.detectChanges();
    await flush(
      fixture,
      plays(7),
      stats(7, () => 2)
    );
    await flush(fixture, sales(7), { sales: [] });
    expect(section()).toBe('Sales Nobody has bought it yet.');
    sale.offer.set({ shared: true });
    fixture.detectChanges();
    expect(section()).toBe('Sales Another owner of this workspace sells it and sees its sales.');
    sale.offer.set(null);
  });

  it('says nothing about sales of a free title, and says so when Accounts does not answer', async () => {
    const { fixture, http, element } = await render('poem', true, 0);
    await flush(
      fixture,
      http.expectOne((r) => r.url === url),
      stats(30, () => 2)
    );
    const request = () => http.expectOne((r) => r.url === '/api/games/g-1/listing/sales');
    await flush(fixture, request(), { sales: [] });
    expect(element.querySelector('app-studio-sales')?.textContent?.trim()).toBe('');
    [...element.querySelectorAll('button')].find((b) => b.textContent?.includes('7 days'))!.click();
    fixture.detectChanges();
    http.expectOne((r) => r.url === url).flush(stats(7, () => 2));
    request().flush({ code: 'unavailable' }, { status: 503, statusText: 'Unavailable' });
    await fixture.whenStable();
    fixture.detectChanges();
    expect(element.querySelector('app-studio-sales [role="alert"]')?.textContent).toBe(
      'The sales could not be loaded.'
    );
  });

  it('switches to the last 7 days and says when nothing was played', async () => {
    const { fixture, http, element } = await render();
    await flush(
      fixture,
      http.expectOne((r) => r.url === url),
      stats(30, () => 1)
    );

    const week = [...element.querySelectorAll('button')].find((b) =>
      b.textContent?.includes('7 days')
    )!;
    week.click();
    fixture.detectChanges();
    const request = http.expectOne((r) => r.url === url);
    expect(request.request.params.get('days')).toBe('7');
    await flush(fixture, request, { ...stats(7, () => 0), allTimePlays: 30 });

    expect(week.getAttribute('aria-pressed')).toBe('true');
    expect(element.querySelectorAll('app-column-chart path').length).toBe(0);
    expect(element.textContent).toContain('No plays in the last 7 days');
  });

  it('says so when the plays cannot be loaded', async () => {
    const { fixture, http, element } = await render();
    http
      .expectOne((r) => r.url === url)
      .flush({ code: 'not-found' }, { status: 404, statusText: 'Not Found' });
    await fixture.whenStable();
    fixture.detectChanges();
    expect(element.querySelector('[role="alert"]')?.textContent).toContain(
      'The statistics could not be loaded.'
    );
  });
});

describe('play figures', () => {
  it('shortens counts from 10,000 on', () => {
    expect(formatCount(9_999)).toBe('9,999');
    expect(formatCount(12_900)).toBe('12.9K');
  });

  it('formats load times as approximately as they are kept', () => {
    expect(formatDuration(0)).toBe('0 ms');
    expect(formatDuration(806)).toBe('810 ms');
    expect(formatDuration(994)).toBe('990 ms');
    expect(formatDuration(996)).toBe('1.0 s');
    expect(formatDuration(1_450)).toBe('1.5 s');
    expect(formatDuration(9_949)).toBe('9.9 s');
    expect(formatDuration(9_950)).toBe('10 s');
    expect(formatDuration(59_400)).toBe('59 s');
    expect(formatDuration(60_000)).toBe('1 min');
    expect(formatDuration(90_000)).toBe('1 min 30 s');
    expect(formatDuration(600_000)).toBe('10 min');
  });
});
