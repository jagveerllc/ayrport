import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, describe, expect, it } from 'vitest';
import { readableKey, StudioBoard, StudioBoardsComponent } from './studio-boards';

const url = '/api/workspaces/ws_1/games/g-1/boards';

function board(key: string, extra: Partial<StudioBoard> = {}): StudioBoard {
  return {
    board: key,
    title: null,
    order: 'descending',
    format: 'integer',
    decimals: 0,
    players: 3,
    previewPlayers: 0,
    createdAt: '2026-12-10T00:00:00Z',
    ...extra,
  };
}

describe('StudioBoardsComponent', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  async function render(boards: StudioBoard[] | 'missing', canEdit = true) {
    TestBed.configureTestingModule({
      imports: [StudioBoardsComponent],
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const fixture = TestBed.createComponent(StudioBoardsComponent);
    fixture.componentRef.setInput('workspaceId', 'ws_1');
    fixture.componentRef.setInput('gameId', 'g-1');
    fixture.componentRef.setInput('canEdit', canEdit);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    const request = http.expectOne(url);
    if (boards === 'missing')
      request.flush({ code: 'not-found' }, { status: 404, statusText: 'Not Found' });
    else request.flush(boards);
    await fixture.whenStable();
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    return { fixture, http, element };
  }

  function button(element: HTMLElement, text: string): HTMLButtonElement {
    const found = [...element.querySelectorAll('button')].find((b) =>
      b.textContent?.trim().startsWith(text)
    );
    if (!found) throw new Error(`No button ${text}`);
    return found as HTMLButtonElement;
  }

  async function settle(fixture: { whenStable(): Promise<unknown>; detectChanges(): void }) {
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
  }

  function type(element: HTMLElement, selector: string, value: string) {
    const input = element.querySelector(selector) as HTMLInputElement | HTMLSelectElement;
    input.value = value;
    input.dispatchEvent(new Event(input instanceof HTMLSelectElement ? 'change' : 'input'));
  }

  it('lists boards with their settings and players', async () => {
    const { element } = await render([
      board('best_time', {
        title: 'Fastest lap',
        order: 'ascending',
        format: 'time',
        players: 1,
        previewPlayers: 2,
      }),
      board('coins', { format: 'decimal', decimals: 2 }),
    ]);
    const rows = [...element.querySelectorAll('[data-testid="studio-boards"] li')].map((li) =>
      li.textContent?.replace(/\s+/g, ' ').trim()
    );
    expect(rows[0]).toContain('Fastest lap');
    expect(rows[0]).toContain('best_time · Lower wins · Time · 1 player · 2 in preview');
    expect(rows[1]).toContain('Coins');
    expect(rows[1]).toContain('Higher wins · Decimal (2 places) · 3 players');
    expect(element.textContent).toContain('2 of 32 boards');
  });

  it('makes a new board with a preview of its format', async () => {
    const { fixture, http, element } = await render([]);
    button(element, 'Add board').click();
    await settle(fixture);
    type(element, '#board-key', 'best_time');
    type(element, '#board-title', '  Fastest lap ');
    type(element, '#board-order', 'ascending');
    type(element, '#board-format', 'time');
    await settle(fixture);
    expect(element.querySelector('[data-testid="board-sample"]')?.textContent).toContain(
      '1:23.456'
    );

    button(element, 'Save board').click();
    const put = http.expectOne(`${url}/best_time`);
    expect(put.request.method).toBe('PUT');
    expect(put.request.body).toEqual({
      title: 'Fastest lap',
      order: 'ascending',
      format: 'time',
      decimals: 0,
    });
    put.flush(
      board('best_time', { title: 'Fastest lap', order: 'ascending', format: 'time', players: 0 })
    );
    await settle(fixture);
    expect(element.querySelector('[data-testid="board-form"]')).toBeNull();
    expect(element.textContent).toContain('Fastest lap');
  });

  it('refuses an invalid key and explains the board limit', async () => {
    const { fixture, http, element } = await render([board('coins')]);
    button(element, 'Add board').click();
    await settle(fixture);
    type(element, '#board-key', 'no spaces');
    await settle(fixture);
    expect(button(element, 'Save board').disabled).toBe(true);
    type(element, '#board-key', 'gems');
    type(element, '#board-format', 'decimal');
    await settle(fixture);
    expect(element.querySelector('[data-testid="board-sample"]')?.textContent).toContain('834.56');
    button(element, 'Save board').click();
    const put = http.expectOne(`${url}/gems`);
    expect(put.request.body.decimals).toBe(2);
    put.flush(
      { code: 'board-limit', detail: 'A game has at most 32 boards.' },
      { status: 409, statusText: 'Conflict' }
    );
    await settle(fixture);
    expect(element.querySelector('[role="alert"]')?.textContent).toContain('at most 32 boards');
  });

  it('does not let a new board take the key of another', async () => {
    const { fixture, element } = await render([board('best_time')]);
    button(element, 'Add board').click();
    await settle(fixture);
    type(element, '#board-key', 'best_time');
    await settle(fixture);
    expect(element.querySelector('[role="alert"]')?.textContent).toContain('has this key already');
    expect(button(element, 'Save board').disabled).toBe(true);
    type(element, '#board-key', 'best_time_2');
    await settle(fixture);
    expect(element.querySelector('[role="alert"]')).toBeNull();
    expect(button(element, 'Save board').disabled).toBe(false);
  });

  it('edits a board and warns that a new order keeps scores', async () => {
    const { fixture, http, element } = await render([board('coins')]);
    button(element, 'Edit').click();
    await settle(fixture);
    expect(element.querySelector('#board-key')).toBeNull();
    type(element, '#board-order', 'ascending');
    await settle(fixture);
    expect(element.textContent).toContain('Players keep the best they have now');
    button(element, 'Save board').click();
    http.expectOne(`${url}/coins`).flush(board('coins', { order: 'ascending' }));
    await settle(fixture);
    expect(element.textContent).toContain('Lower wins');
  });

  it('deletes a board after confirmation', async () => {
    const { fixture, http, element } = await render([board('coins'), board('gems')]);
    button(element, 'Delete').click();
    await settle(fixture);
    expect(element.textContent).toContain('Its 3 scores are deleted.');
    (element.querySelector('[data-testid="confirm"]') as HTMLButtonElement).click();
    const request = http.expectOne(`${url}/coins`);
    expect(request.request.method).toBe('DELETE');
    request.flush(null, { status: 204, statusText: 'No Content' });
    await settle(fixture);
    expect(element.querySelectorAll('[data-testid="studio-boards"] li')).toHaveLength(1);
  });

  it('hides itself when the boards are not available, and editing without the right', async () => {
    expect(
      (await render('missing')).element.querySelector('[data-testid="studio-boards"]')
    ).toBeNull();
    TestBed.resetTestingModule();
    const { element } = await render([board('coins')], false);
    expect(element.textContent).not.toContain('Add board');
    expect(element.textContent).not.toContain('Delete');
  });
});

describe('readableKey', () => {
  it('reads board keys', () => {
    expect(readableKey('best_time')).toBe('Best time');
    expect(readableKey('level-3')).toBe('Level 3');
    expect(readableKey('__')).toBe('__');
  });
});
