import type { PublicArtifact } from '@/core/artifact';
import { Component, effect, inject, Injectable, input, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { AuthService } from '@jagveerllc/platform/auth';
import { Saves } from '@/core/saves';
import { inlineErrors } from '@jagveerllc/platform/http';
import type { ProfileSummary } from '@jagveerllc/platform/profiles';
import type { PublicationKind } from '@/api/types';
import type { TitleLabels } from '@/core/labels';
import type { Purchase } from '@/shared/titles/buy';

export interface Card {
  artifact?: PublicArtifact | null;
  id: string;
  kind: PublicationKind;
  title: string;
  description: string;
  /** Whom the work itself names. */
  author?: string | null;
  /** The original creator's required credit, independent of optional bylines. */
  remixCredit?: string | null;
  /** The person or Team that publishes it. */
  maker?: ProfileSummary | null;
  language?: string;
  labels?: TitleLabels;
  contentNotes?: string;
  coverUrl?: string;
  alt?: string;
  publishedAt?: string | null;
  /** It has to be bought first, and this person hasn't: what it costs. */
  purchase?: Purchase | null;
  /** What its name stands on, `#rrggbb`. */
  color?: string | null;
}
export const workPath = (work: Pick<Card, 'kind' | 'id'>) =>
  '/artifacts/' + encodeURIComponent(work.id);

/** The titles that somebody saved. */
@Injectable({ providedIn: 'root' })
export class Library extends Saves<Card> {
  constructor() {
    super(
      'guest-saves',
      '/api/bookmarks',
      '/api/works/resolve',
      $localize`Saved works could not be loaded.`
    );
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
