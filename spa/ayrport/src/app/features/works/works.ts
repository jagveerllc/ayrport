import type { PublicArtifact } from '@/core/artifact';
import { Component, effect, inject, Injectable, input, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { AuthService } from '@jagveerllc/platform/auth';
import { media } from '@/core/kinds';
import { Saves } from '@/core/saves';
import { inlineErrors } from '@jagveerllc/platform/http';
import type { ProfileSummary } from '@jagveerllc/platform/profiles';
import type { PublicationKind, WorkMetadata } from '@/api/types';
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
  remixCredit?: string | null;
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
  work: WorkMetadata;
  tags: string[];
  contentNotes: string;
  edition: {
    direction: string;
    text?: string;
    allowDownload: boolean;
    lyrics?: string;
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
  tip?: Purchase | null;
  audioUrl?: string;
  clipUrl?: string;
  supportUrl?: string | null;
}
/**
 * Keep a preview limited to the excerpt, first picture or sample, even when an
 * earlier Explore card and a later detail response disagree about access.
 * The server independently withholds restricted content and guards media URLs.
 */
export function previewOnly(work: Work, purchase = work.purchase): Work {
  if (!purchase) return work;
  // Only the locked detail response can grant a download of the public first
  // graphic. An older Explore card may have a different purchase state.
  const cover = work.images[0];
  const allowDownload =
    !!work.purchase &&
    work.kind === 'image' &&
    work.edition.allowDownload === true &&
    work.edition.coverIndex === 0 &&
    (work.fileCount ?? 0) > 1 &&
    work.images.length === 1 &&
    cover?.fullUrl.split('?')[0] === `/api/works/${work.id}/images/${cover.id}/full`;
  return {
    ...work,
    purchase,
    images: work.images.slice(0, 1),
    audioUrl: undefined,
    edition: {
      ...work.edition,
      text: undefined,
      lyrics: undefined,
      allowDownload,
      coverIndex: 0,
    },
  };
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
