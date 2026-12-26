import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, describe, expect, it } from 'vitest';
import {
  AchievementRow,
  rowProblem,
  StudioAchievement,
  StudioAchievements,
  StudioAchievementsComponent,
} from './studio-achievements';

const url = '/api/workspaces/ws_1/games/g-1/achievements';

function achievement(id: string, extra: Partial<StudioAchievement> = {}): StudioAchievement {
  return {
    id,
    name: id.replace(/_/g, ' '),
    description: null,
    hidden: false,
    players: 0,
    previewPlayers: 0,
    ...extra,
  };
}

describe('StudioAchievementsComponent', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  async function render(answer: StudioAchievements | 'missing', canEdit = true) {
    TestBed.configureTestingModule({
      imports: [StudioAchievementsComponent],
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const fixture = TestBed.createComponent(StudioAchievementsComponent);
    fixture.componentRef.setInput('workspaceId', 'ws_1');
    fixture.componentRef.setInput('gameId', 'g-1');
    fixture.componentRef.setInput('canEdit', canEdit);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    const request = http.expectOne(url);
    if (answer === 'missing')
      request.flush({ code: 'not-found' }, { status: 404, statusText: 'Not Found' });
    else request.flush(answer);
    await settle(fixture);
    return { fixture, http, element: fixture.nativeElement as HTMLElement };
  }

  async function settle(fixture: { whenStable(): Promise<unknown>; detectChanges(): void }) {
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
  }

  function button(element: HTMLElement, text: string): HTMLButtonElement {
    const found = [...element.querySelectorAll('button')].find((b) =>
      b.textContent?.trim().startsWith(text)
    );
    if (!found) throw new Error(`No button ${text}`);
    return found as HTMLButtonElement;
  }

  function type(element: HTMLElement, selector: string, value: string) {
    const input = element.querySelector(selector) as HTMLInputElement;
    input.value = value;
    input.dispatchEvent(new Event('input'));
  }

  it('lists the achievements with their players', async () => {
    const { element } = await render({
      achievements: [
        achievement('first_win', { name: 'First win', description: 'Win once.', players: 3 }),
        achievement('cellar', { hidden: true, previewPlayers: 1, players: 1 }),
      ],
    });
    const rows = [...element.querySelectorAll('[data-testid="studio-achievements"] li')].map((li) =>
      [...li.querySelectorAll('p')]
        .map((p) => p.textContent?.replace(/\s+/g, ' ').trim())
        .join(' | ')
    );
    expect(rows).toEqual([
      'First win | Win once. | first_win · 3 players',
      'cellar | cellar · hidden · 1 player · 1 in preview',
    ]);
  });

  it('adds, orders and saves the whole list', async () => {
    const { fixture, http, element } = await render({
      achievements: [achievement('first_win', { name: 'First win', players: 2 })],
    });
    let saved = 0;
    fixture.componentInstance.saved.subscribe(() => saved++);
    button(element, 'Edit achievements').click();
    await settle(fixture);
    button(element, 'Add achievement').click();
    await settle(fixture);
    type(element, '#achievement-id-1', 'speedrun');
    type(element, '#achievement-name-1', '  Speedrun ');
    type(element, '#achievement-description-1', 'Finish in five minutes.');
    await settle(fixture);
    const hidden = element.querySelector('#achievement-hidden-1') as HTMLInputElement;
    hidden.click();
    await settle(fixture);
    [...element.querySelectorAll('button')]
      .filter((b) => b.textContent?.trim().startsWith('Up'))[1]
      .click();
    await settle(fixture);
    button(element, 'Save achievements').click();
    const request = http.expectOne(url);
    expect(request.request.method).toBe('PUT');
    expect(request.request.body).toEqual({
      achievements: [
        { id: 'speedrun', name: 'Speedrun', description: 'Finish in five minutes.', hidden: true },
        { id: 'first_win', name: 'First win', description: null, hidden: false },
      ],
    });
    request.flush({
      achievements: [achievement('speedrun'), achievement('first_win', { players: 2 })],
    });
    await settle(fixture);
    expect(saved).toBe(1);
    expect(element.querySelector('[data-testid="achievements-form"]')).toBeNull();
  });

  it('warns before renaming or removing an achievement players have', async () => {
    const { fixture, element } = await render({
      achievements: [achievement('first_win', { players: 2 })],
    });
    button(element, 'Edit achievements').click();
    await settle(fixture);
    type(element, '#achievement-id-0', 'first-win');
    await settle(fixture);
    expect(element.textContent).toContain('2 players have this achievement by its old id');
    button(element, 'Remove').click();
    await settle(fixture);
    expect(element.textContent).toContain('Players keep their unlocks');
  });

  it('shows the server’s problem and keeps the form', async () => {
    const { fixture, http, element } = await render({
      achievements: [],
    });
    button(element, 'Add achievements').click();
    await settle(fixture);
    button(element, 'Add achievement').click();
    await settle(fixture);
    type(element, '#achievement-id-0', 'win');
    type(element, '#achievement-name-0', 'Win');
    await settle(fixture);
    button(element, 'Save achievements').click();
    http
      .expectOne(url)
      .flush(
        { code: 'publishing-plan-required', detail: 'This workspace needs a publishing plan.' },
        { status: 402, statusText: 'Payment Required' }
      );
    await settle(fixture);
    expect(element.querySelector('[role="alert"]')?.textContent).toContain('publishing plan');
    expect(element.querySelector('[data-testid="achievements-form"]')).not.toBeNull();
  });

  it('hides editing from viewers and everything when the route answers 404', async () => {
    const viewer = await render({ achievements: [] }, false);
    expect(viewer.element.textContent).toContain('No achievements yet.');
    expect(viewer.element.querySelector('button')).toBeNull();
    TestBed.resetTestingModule();
    const missing = await render('missing');
    expect(missing.element.querySelector('[data-testid="studio-achievements"]')).toBeNull();
  });
});

describe('rowProblem', () => {
  it('checks each row as the server will', () => {
    const row = (id: string, name: string, description = ''): AchievementRow => ({
      key: 0,
      id,
      name,
      description,
      hidden: false,
      players: 0,
    });
    const ok = row('a', 'A');
    expect(rowProblem(ok, [ok])).toBe('');
    expect(rowProblem(row('a b', 'A'), [])).toContain('id');
    expect(rowProblem(row('a', ' '), [])).toContain('name');
    expect(rowProblem(row('a', 'x'.repeat(61)), [])).toContain('name');
    expect(rowProblem(row('a', 'A', 'x'.repeat(201)), [])).toContain('description');
    const twin = row('a', 'B');
    expect(rowProblem(ok, [ok, twin])).toContain('Another');
  });
});
