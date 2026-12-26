import { DOCUMENT } from '@angular/common';
import { Injectable, inject, signal } from '@angular/core';

/** The day's challenge, the same for everybody (`GET /api/explore/daily`). */
export interface DailyChallenge<Card> {
  /** The UTC date, `2026-12-22`. */
  day: string;
  challenge: Card | null;
}

interface Wins {
  /** The last day that was won. */
  day: string;
  days: number;
}

const KEY = 'ayrport.explore.daily';
const before = (day: string) =>
  new Date(Date.parse(day) - 86_400_000).toISOString().slice(0, 'yyyy-mm-dd'.length);

/** Days in a row on which the day's challenge was won in this browser. It needs no account. */
@Injectable({ providedIn: 'root' })
export class DailyStreak {
  private readonly window = inject(DOCUMENT).defaultView;
  private readonly wins = signal(this.stored());

  /** The streak as of `day`: over once a whole day was missed. */
  days(day: string): number {
    const wins = this.wins();
    return wins && (wins.day === day || wins.day === before(day)) ? wins.days : 0;
  }

  won(day: string): boolean {
    return this.wins()?.day === day;
  }

  /** The day's challenge was won. Winning it again changes nothing. */
  win(day: string): void {
    if (this.won(day)) return;
    const wins = { day, days: this.days(day) + 1 };
    this.wins.set(wins);
    try {
      this.window?.localStorage.setItem(KEY, JSON.stringify(wins));
    } catch {
      /* Without storage the streak lasts as long as the page. */
    }
  }

  private stored(): Wins | null {
    try {
      const wins = JSON.parse(
        this.window?.localStorage.getItem(KEY) ?? 'null'
      ) as Partial<Wins> | null;
      return typeof wins?.day === 'string' && Number.isSafeInteger(wins.days) && wins.days! > 0
        ? { day: wins.day, days: wins.days! }
        : null;
    } catch {
      return null;
    }
  }
}
