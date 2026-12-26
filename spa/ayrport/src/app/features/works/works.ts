import { Component, effect, inject, Injectable, input, signal, untracked } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { AuthService } from '@jagveerllc/platform/auth';
import { Instance } from '@/core/instance';
import { media } from '@/core/kinds';
import { inlineErrors } from '@jagveerllc/platform/http';
import type { ProfileSummary } from '@jagveerllc/platform/profiles';
import type { PublicationKind } from '@/api/types';
import type { TitleLabels } from '@/core/labels';
import type { Purchase } from '@/shared/titles/buy';

export interface Card {
  id: string;
  kind: PublicationKind;
  title: string;
  description: string;
  /** Whom the work itself names. */
  author?: string | null;
  /** The person or Team that publishes it. */
  maker?: ProfileSummary | null;
  language?: string;
  labels?: TitleLabels;
  contentNotes?: string;
  coverUrl?: string;
  alt?: string;
  excerpt?: string;
  durationSeconds?: number;
  animated?: boolean;
  fileCount?: number | null;
  publishedAt?: string | null;
  /** It has to be bought first, and this person hasn't: what it costs. */
  purchase?: Purchase | null;
  /** What its name stands on, `#rrggbb`. */
  color?: string | null;
}
export interface Work {
  id: string;
  title: string;
  description: string;
  kind: PublicationKind;
  labels?: TitleLabels;
  /** What its name stands on, `#rrggbb`. */
  color?: string | null;
  /** The person or Team that publishes it. Null for a preview by someone who doesn't see them. */
  maker?: ProfileSummary | null;
  releaseId: string;
  edition: {
    author: string;
    language: string;
    direction: string;
    text?: string;
    allowDownload: boolean;
    lyrics?: string;
    license?: string;
    credits?: string;
    process?: string;
    tags: string[];
    contentNotes?: string;
    accessibility: string[];
    durationSeconds?: number;
    waveform?: number[];
    clipStartSeconds?: number;
    clipDurationSeconds?: number;
    coverIndex: number;
    excerpt?: string;
  };
  images: {
    id: string;
    altText: string;
    caption?: string;
    previewUrl: string;
    fullUrl: string;
    mediaType?: string;
    animated?: boolean;
  }[];
  /** How many files a graphics post has. */
  fileCount?: number | null;
  /**
   * It has to be bought first, and this person hasn't: what it costs. Its text, lyrics and recording are left out then, and
   * `images` has only the cover.
   */
  purchase?: Purchase | null;
  audioUrl?: string;
  clipUrl?: string;
  supportUrl?: string | null;
}
export const workPath = (work: Pick<Card, 'kind' | 'id'>) =>
  '/' + (media.find((m) => m.kind === work.kind)?.path ?? 'works') + '/' + work.id;
/** A poem's lines, each with the width of the spaces it starts with. */
export const poemLines = (text: string) =>
  text.split(/\r?\n/).map((line) => ({
    text: line,
    indent: /^\s*/.exec(line)![0].replaceAll('\t', '    ').length,
  }));
export const duration = (seconds: number) =>
  Math.floor(seconds / 60) + ':' + String(Math.floor(seconds % 60)).padStart(2, '0');
export function readIds(key: string): string[] {
  try {
    const ids: unknown = JSON.parse(localStorage.getItem(key) ?? '[]');
    return Array.isArray(ids)
      ? ids.filter((x) => typeof x === 'string' && /^[a-f0-9-]{36}$/i.test(x)).slice(0, 100)
      : [];
  } catch {
    return [];
  }
}

@Injectable({ providedIn: 'root' })
export class Library {
  readonly auth = inject(AuthService);
  private readonly http = inject(HttpClient);
  private readonly key = 'ayrport.' + inject(Instance).id + '.guest-saves';
  readonly saved = signal<Card[]>([]);
  readonly guest = signal(readIds(this.key));
  readonly error = signal('');
  readonly busy = signal(false);
  private generation = 0;
  constructor() {
    effect(() => {
      const user = this.auth.userId();
      const loading = this.auth.loading();
      untracked(() => {
        this.saved.set([]);
        this.error.set('');
        this.generation++;
        if (!loading) void this.reload(user);
      });
    });
  }
  private async reload(user: string | null) {
    const n = ++this.generation;
    if (!user && !this.guest().length) return;
    try {
      const cards = await firstValueFrom(
        user
          ? this.http.get<Card[]>('/api/bookmarks', inlineErrors())
          : this.http.post<Card[]>('/api/works/resolve', this.guest(), inlineErrors())
      );
      if (n === this.generation) this.saved.set(cards);
    } catch {
      if (n === this.generation) this.error.set($localize`Saved works could not be loaded.`);
    }
  }
  has(id: string) {
    return this.saved().some((s) => s.id === id);
  }
  async toggle(card: Card) {
    if (this.busy()) return;
    const user = this.auth.userId();
    const saved = this.has(card.id);
    this.busy.set(true);
    this.error.set('');
    this.generation++;
    try {
      if (user) {
        const path = '/api/bookmarks/' + card.id;
        await firstValueFrom(
          saved ? this.http.delete(path, inlineErrors()) : this.http.put(path, {}, inlineErrors())
        );
      } else {
        const ids = this.guest().filter((i) => i !== card.id);
        if (!saved) ids.unshift(card.id);
        if (ids.length > 100) throw new Error();
        localStorage.setItem(this.key, JSON.stringify(ids));
        this.guest.set(ids);
      }
      if (user === this.auth.userId())
        this.saved.update((cards) =>
          saved ? cards.filter((c) => c.id !== card.id) : [card, ...cards]
        );
    } catch {
      this.error.set($localize`Could not update your saved works. Please try again.`);
    } finally {
      this.busy.set(false);
    }
  }
  async import() {
    const user = this.auth.userId();
    if (!user || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      for (const id of this.guest()) {
        if (this.auth.userId() !== user) return;
        await firstValueFrom(this.http.put('/api/bookmarks/' + id, {}, inlineErrors()));
        if (this.auth.userId() !== user) return;
        const ids = this.guest().filter((i) => i !== id);
        localStorage.setItem(this.key, JSON.stringify(ids));
        this.guest.set(ids);
      }
    } catch {
      this.error.set(
        $localize`Some titles could not be imported. Your remaining local saves are intact.`
      );
    } finally {
      this.busy.set(false);
      if (user === this.auth.userId()) void this.reload(user);
    }
  }
}

/** Use the same bearer interceptor for artwork as for the document. Revoke on account and route changes. */
@Component({
  selector: 'app-art-image',
  template: `@if (src() && !failed()) {
      <img [src]="src()" [alt]="alt()" [style.object-fit]="fit()" (error)="failed.set(true)" />
    } @else if (failed() && alt()) {
      <span role="img" [attr.aria-label]="alt()" i18n>Artwork unavailable</span>
    }`,
  styles: `
    :host {
      display: grid;
      place-items: center;
      overflow: hidden;
    }
    img {
      display: block;
      width: 100%;
      height: 100%;
      min-height: 0;
      min-width: 0;
    }
  `,
})
export class ArtImage {
  readonly url = input.required<string>();
  readonly alt = input('');
  readonly fit = input('cover');
  readonly src = signal('');
  readonly failed = signal(false);
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);
  constructor() {
    effect((onCleanup) => {
      const url = this.url();
      this.auth.userId();
      this.src.set('');
      this.failed.set(false);
      if (!url.startsWith('/api/')) return;
      let object = '';
      const sub = this.http.get(url, { ...inlineErrors(), responseType: 'blob' }).subscribe({
        next: (blob) => {
          object = URL.createObjectURL(blob);
          this.src.set(object);
        },
        error: () => this.failed.set(true),
      });
      onCleanup(() => {
        sub.unsubscribe();
        if (object) URL.revokeObjectURL(object);
      });
    });
  }
}
