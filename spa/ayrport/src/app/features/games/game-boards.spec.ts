import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  provideHttpClientTesting,
  TestRequest,
} from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { afterEach, describe, expect, it } from 'vitest';
import { GameBoardsComponent } from './game-boards';

const integer = { order: 'descending', format: 'integer', decimals: 0, top: [] } as const;

describe('GameBoardsComponent', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  async function render(answer: (request: TestRequest) => void) {
    TestBed.configureTestingModule({
      imports: [GameBoardsComponent],
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    const fixture = TestBed.createComponent(GameBoardsComponent);
    fixture.componentRef.setInput('gameId', 'g-1');
    fixture.detectChanges();
    answer(TestBed.inject(HttpTestingController).expectOne('/api/games/g-1/scores'));
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture.nativeElement as HTMLElement;
  }

  it("shows each board's best score and players, and the player's own best and rank", async () => {
    const element = await render((request) =>
      request.flush([
        {
          ...integer,
          board: 'coins',
          title: 'Coins',
          players: 1,
          topScore: 7,
          myScore: null,
          myRank: null,
        },
        {
          ...integer,
          board: 'best_distance',
          title: 'Best distance',
          players: 1204,
          topScore: 52310,
          myScore: 30120,
          myRank: 12,
        },
        {
          board: 'lap',
          title: 'Fastest lap',
          order: 'ascending',
          format: 'time',
          decimals: 0,
          players: 2,
          topScore: 83_456,
          myScore: 3_723_004,
          myRank: 2,
          top: [
            {
              rank: 1,
              player: { id: 'ws_1', kind: 'person', handle: 'grace', name: null, picture: null },
              score: 83_456,
              mine: false,
            },
            { rank: 2, player: null, score: 3_723_004, mine: true },
          ],
        },
      ])
    );
    const boards = [...element.querySelectorAll('[data-testid="game-boards"] > ul > li')];
    expect(boards).toHaveLength(3);
    expect(boards[0].textContent).toContain('Coins');
    expect(boards[0].textContent).toContain('Best of 1 player');
    expect(boards[0].textContent).not.toContain('Your best');
    expect(boards[1].textContent).toContain('Best distance');
    expect(boards[1].textContent).toContain('52,310');
    expect(boards[1].textContent).toContain('Best of 1,204 players');
    expect(boards[1].textContent).toContain('Your best 30,120');
    expect(boards[1].textContent).toContain('(place 12)');
    // The board's own title and format: times read as minutes, seconds and milliseconds.
    expect(boards[2].textContent).toContain('Fastest lap');
    expect(boards[2].textContent).toContain('1:23.456');
    expect(boards[2].textContent).toContain('Your best 1:02:03.004');
    // The top ten: who shows their name, with a link to their page; the caller's own entry is marked.
    const top = [...boards[2].querySelectorAll('ol li')].map((li) =>
      li.textContent?.replace(/\s+/g, ' ').trim()
    );
    expect(top).toEqual(['1. G @grace1:23.456', '2.Anonymous (you)1:02:03.004']);
    expect(boards[2].querySelector('ol a')!.getAttribute('href')).toBe('/u/grace');
    expect(boards[0].querySelector('ol')).toBeNull();
  });

  it('shows nothing for a game without scores, or when they cannot be loaded', async () => {
    expect((await render((request) => request.flush([]))).textContent?.trim()).toBe('');
    TestBed.resetTestingModule();
    const failed = await render((request) =>
      request.flush({ code: 'not-found' }, { status: 404, statusText: 'Not Found' })
    );
    expect(failed.querySelector('[data-testid="game-boards"]')).toBeNull();
  });
});
