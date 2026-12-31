import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  provideHttpClientTesting,
  TestRequest,
} from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, describe, expect, it } from 'vitest';
import { WorkAchievements, WorkAchievementsComponent } from './work-achievements';

describe('WorkAchievementsComponent', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  async function render(answer: (request: TestRequest) => void) {
    TestBed.configureTestingModule({
      imports: [WorkAchievementsComponent],
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const fixture = TestBed.createComponent(WorkAchievementsComponent);
    fixture.componentRef.setInput('workId', 'g-1');
    fixture.detectChanges();
    answer(TestBed.inject(HttpTestingController).expectOne('/api/works/g-1/achievements'));
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture.nativeElement as HTMLElement;
  }

  /** Each achievement's name, description and line of facts, as read. */
  function items(element: HTMLElement): string[] {
    return [...element.querySelectorAll('[data-testid="work-achievements"] li')].map((li) =>
      [...li.querySelectorAll('h3, p')]
        .map((node) => node.textContent!.replace(/\s+/g, ' ').trim())
        .join(' | ')
    );
  }

  const answer: WorkAchievements = {
    total: 4,
    unlocked: 2,
    players: 1204,
    windowDays: 30,
    hiddenLocked: 1,
    achievements: [
      {
        id: 'first_win',
        title: 'First win',
        description: 'Win a match.',
        hidden: false,
        rate: 0.4512,
        unlockedAt: '2026-12-01T10:00:00Z',
      },
      {
        id: 'speedrun',
        title: 'Speedrun',
        description: null,
        hidden: false,
        rate: 0.012,
        unlockedAt: null,
      },
      {
        id: 'secret',
        title: 'The cellar',
        description: 'Found it.',
        hidden: true,
        rate: 0,
        unlockedAt: '2026-12-02T10:00:00Z',
      },
    ],
  };

  it('shows each achievement with its rate, and what the player unlocked', async () => {
    const element = await render((request) => request.flush(answer));
    expect(items(element)).toEqual([
      'First win | Win a match. | 45.1% of players · Unlocked Dec 1, 2026',
      'Speedrun | 1.2% of players · Locked',
      'The cellar | Found it. | 0% of players · Unlocked Dec 2, 2026 · Hidden',
    ]);
    expect(element.querySelector('[data-testid="achievements-progress"]')!.textContent).toContain(
      'You unlocked 2 of 4'
    );
    expect(element.textContent).toContain('Hidden achievements, shown once unlocked: 1');
    expect(element.textContent).toContain(
      'Rates count the 1,204 signed-in players who played in the last 30 days.'
    );
  });

  it('leaves out the progress for guests and the rates of a handful of players', async () => {
    const element = await render((request) =>
      request.flush({
        ...answer,
        unlocked: null,
        players: 3,
        hiddenLocked: 0,
        achievements: [{ ...answer.achievements[1], rate: 0.3333 }],
      })
    );
    expect(element.querySelector('[data-testid="achievements-progress"]')).toBeNull();
    expect(items(element)).toEqual(['Speedrun']);
    expect(element.textContent).not.toContain('Rates count');
    expect(element.textContent).not.toContain('hidden achievement');
  });

  it('shows nothing for a game without achievements or when they fail to load', async () => {
    const empty = await render((request) =>
      request.flush({ ...answer, total: 0, unlocked: null, achievements: [], hiddenLocked: 0 })
    );
    expect(empty.querySelector('[data-testid="work-achievements"]')).toBeNull();
    TestBed.resetTestingModule();
    const failed = await render((request) =>
      request.flush({}, { status: 404, statusText: 'Not Found' })
    );
    expect(failed.querySelector('[data-testid="work-achievements"]')).toBeNull();
  });
});
