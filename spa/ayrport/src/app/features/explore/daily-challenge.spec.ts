import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { provideTestInstance } from '@/core/instance.testing';
import { DailyChallengePanel } from './daily-challenge';
import { DailyStreak } from './daily-streak';

/** The service as a page opened anew reads it. */
function reopened(): DailyStreak {
  TestBed.resetTestingModule();
  return TestBed.inject(DailyStreak);
}

beforeEach(() => localStorage.clear());

describe('DailyStreak', () => {
  it('counts days in a row across a month, and once a day', () => {
    const streak = TestBed.inject(DailyStreak);
    expect(streak.days('2026-12-31')).toBe(0);
    streak.win('2026-12-31');
    streak.win('2027-01-01');
    streak.win('2027-01-01');
    const later = reopened();
    expect(later.won('2027-01-01')).toBe(true);
    expect(later.days('2027-01-01')).toBe(2);
    // The day after still has it; missing that day ends it.
    expect(later.won('2027-01-02')).toBe(false);
    expect(later.days('2027-01-02')).toBe(2);
    expect(later.days('2027-01-03')).toBe(0);
    later.win('2027-01-03');
    expect(later.days('2027-01-03')).toBe(1);
  });

  it('starts over from anything it did not store itself', () => {
    for (const stored of ['{', '[]', '{"day":3,"days":2}', '{"day":"2026-12-22","days":-1}']) {
      localStorage.setItem('ayrport.explore.daily', stored);
      expect(reopened().days('2026-12-22')).toBe(0);
    }
  });
});

describe('DailyChallengePanel', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  function render(kinds?: ('game' | 'story')[]) {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        provideTestInstance(kinds ? { kinds } : {}),
      ],
    });
    const fixture = TestBed.createComponent(DailyChallengePanel);
    const text = () => {
      fixture.detectChanges();
      return (fixture.nativeElement as HTMLElement).textContent!.replace(/\s+/g, ' ').trim();
    };
    return { fixture, text, http: TestBed.inject(HttpTestingController) };
  }

  it('leads to today’s challenge, and says how long the streak is', () => {
    const { fixture, text, http } = render();
    http.expectOne('/api/explore/daily').flush({
      day: '2026-12-22',
      challenge: { title: 'Moon landing', gameTitle: 'Orbit', objective: 'Land softly.' },
    });
    expect(text()).toMatch(/Today’s challenge.*Moon landing.*Orbit\. Land softly\./);
    expect(fixture.nativeElement.querySelector('a').getAttribute('href')).toBe('/explore?daily=1');
    const streak = TestBed.inject(DailyStreak);
    streak.win('2026-12-21');
    streak.win('2026-12-22');
    expect(text()).toContain('Today’s challenge, Won, 2 days in a row');
  });

  it('takes no room without a challenge, after an error or without games', () => {
    const none = render();
    none.http.expectOne('/api/explore/daily').flush({ day: '2026-12-22', challenge: null });
    expect(none.text()).toBe('');
    TestBed.resetTestingModule();
    const failed = render();
    failed.http.expectOne('/api/explore/daily').flush(null, { status: 503, statusText: 'Busy' });
    expect(failed.text()).toBe('');
    TestBed.resetTestingModule();
    expect(render(['story']).text()).toBe('');
  });
});
