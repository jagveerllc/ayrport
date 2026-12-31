import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, describe, expect, it } from 'vitest';
import { type StudioBoard, StudioBoardsComponent } from './studio-boards';

const base = '/api/workspaces/ws_1/works/g-1';
const url = `${base}/boards`;

const board = (id: string, extra: Partial<StudioBoard> = {}): StudioBoard => ({
  board: id,
  title: 'Coins',
  order: 'highest',
  format: 'number',
  decimals: 0,
  players: 3,
  testPlayers: 0,
  ...extra,
});

describe('StudioBoardsComponent', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  async function render(boards: StudioBoard[] | null, canEdit = true) {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const fixture = TestBed.createComponent(StudioBoardsComponent);
    fixture.componentRef.setInput('base', base);
    fixture.componentRef.setInput('release', 'r-1');
    fixture.componentRef.setInput('canEdit', canEdit);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    const element = fixture.nativeElement as HTMLElement;
    const settle = async () => {
      fixture.detectChanges();
      await fixture.whenStable();
      fixture.detectChanges();
    };
    const request = http.expectOne(`${url}?release=r-1`);
    if (boards) request.flush(boards);
    else request.flush(null, { status: 503, statusText: 'Unavailable' });
    await settle();
    return {
      fixture,
      http,
      element,
      settle,
      button: (text: string) =>
        [...element.querySelectorAll('button')].find((b) => b.textContent.trim().startsWith(text)),
    };
  }

  it('lists what the file has, with an example of how a score reads', async () => {
    const { element } = await render([
      board('coins', { testPlayers: 2 }),
      board('fastest', { title: 'Best time', order: 'lowest', format: 'time', players: 1 }),
      board('depth', { title: 'Depth', decimals: 2, players: 0 }),
    ]);
    const rows = [...element.querySelectorAll('li')].map((row) =>
      row.textContent.replace(/\s+/g, ' ').trim()
    );
    expect(rows[0]).toContain('coins · Higher wins · Reads as 83,456 · 3 players · 2 in tests');
    expect(rows[1]).toContain('Lower wins · Reads as 1:23.456 · 1 player');
    expect(rows[2]).toContain('Reads as 834.56 · 0 players');
    expect(rows[2]).not.toContain('Empty');
    expect(element.textContent).toContain('ayr.json');
  });

  it('reads them again for another version', async () => {
    const { fixture, http, element, settle } = await render([board('coins')]);
    fixture.componentRef.setInput('release', 'r-2');
    fixture.detectChanges();
    http.expectOne(`${url}?release=r-2`).flush([]);
    await settle();
    expect(element.textContent).toContain('This version has none.');
  });

  it('empties a board after a question that says how much goes', async () => {
    const { http, element, settle, button } = await render([board('high/low', { testPlayers: 1 })]);
    button('Empty')!.click();
    await settle();
    expect(element.textContent).toContain('All 4 scores on it go');
    element.querySelector<HTMLButtonElement>('[data-testid="confirm"]')!.click();
    http
      .expectOne({ method: 'DELETE', url: `${url}/high%2Flow/scores` })
      .flush(null, { status: 204, statusText: 'No Content' });
    await settle();
    http.expectOne(`${url}?release=r-1`).flush([board('high/low', { players: 0 })]);
    await settle();
    expect(element.textContent).toContain('0 players');
    expect(button('Empty')).toBeUndefined();
  });

  it('says why a board couldn’t be emptied, and keeps it', async () => {
    const { http, element, settle, button } = await render([board('coins')]);
    button('Empty')!.click();
    await settle();
    element.querySelector<HTMLButtonElement>('[data-testid="confirm"]')!.click();
    http
      .expectOne(`${url}/coins/scores`)
      .flush({ detail: 'Try again in a minute.' }, { status: 429, statusText: 'Too Many' });
    await settle();
    expect(element.querySelector('[role="alert"]')?.textContent).toContain('Try again in a minute');
    expect(element.textContent).toContain('3 players');
  });

  it('shows them without the button to who can’t edit', async () => {
    const { button, element } = await render([board('coins')], false);
    expect(element.textContent).toContain('Coins');
    expect(button('Empty')).toBeUndefined();
  });

  it('offers another try when they didn’t load', async () => {
    const { http, element, settle, button } = await render(null);
    expect(element.textContent).toContain('The scoreboards could not be loaded.');
    button('Try again')!.click();
    TestBed.tick();
    http.expectOne(`${url}?release=r-1`).flush([board('coins')]);
    await settle();
    expect(element.textContent).toContain('Coins');
  });
});
