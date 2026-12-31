import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, describe, expect, it } from 'vitest';
import { type StudioAchievement, StudioAchievementsComponent } from './studio-achievements';

const url = '/api/workspaces/ws_1/works/g-1/achievements';

const achievement = (id: string, extra: Partial<StudioAchievement> = {}): StudioAchievement => ({
  id,
  title: 'All ten',
  description: 'Catch every rocket.',
  hidden: false,
  players: 1,
  testPlayers: 0,
  ...extra,
});

describe('StudioAchievementsComponent', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  async function render(answer: StudioAchievement[]) {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const fixture = TestBed.createComponent(StudioAchievementsComponent);
    fixture.componentRef.setInput('base', '/api/workspaces/ws_1/works/g-1');
    fixture.componentRef.setInput('release', 'r-1');
    const http = TestBed.inject(HttpTestingController);
    const settle = async () => {
      fixture.detectChanges();
      await fixture.whenStable();
      fixture.detectChanges();
    };
    fixture.detectChanges();
    http.expectOne(`${url}?release=r-1`).flush(answer);
    await settle();
    return { fixture, http, settle, element: fixture.nativeElement as HTMLElement };
  }

  it('lists what the file has, the hidden ones too, and who has them', async () => {
    const { element } = await render([
      achievement('all-ten'),
      achievement('secret', {
        title: '<b>Backwards</b>',
        description: '',
        hidden: true,
        players: 2,
        testPlayers: 1,
      }),
    ]);
    const rows = [...element.querySelectorAll('li')].map((row) =>
      row.textContent.replace(/\s+/g, ' ').trim()
    );
    expect(rows[0]).toBe('All tenCatch every rocket.all-ten · 1 player');
    expect(rows[1]).toBe(
      '<b>Backwards</b>secret · Hidden until somebody unlocks it · 2 players · 1 in tests'
    );
  });

  it('reads them again for another version', async () => {
    const { fixture, http, settle, element } = await render([achievement('all-ten')]);
    fixture.componentRef.setInput('release', 'r-2');
    fixture.detectChanges();
    http.expectOne(`${url}?release=r-2`).flush([]);
    await settle();
    expect(element.textContent).toContain('This version has none.');
  });
});
