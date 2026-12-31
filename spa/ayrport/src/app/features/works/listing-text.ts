import { DOCUMENT } from '@angular/common';
import { inject } from '@angular/core';
import type { WorkView } from './work-view';

const base = (language: string) => language.toLowerCase().split('-')[0];

export interface ListingText {
  title: string;
  description: string;
  /** Unknown to a title that has no file yet. */
  language: string | null;
}

/** The title and description in the first of these languages that the file has them in, and otherwise as they are. */
export function textIn({ file, title, description }: WorkView, wanted: readonly string[]) {
  const own: ListingText = { title, description, language: file?.language ?? null };
  const all = Object.entries(file?.translations ?? {});
  for (const language of wanted) {
    if (file && base(language) === base(file.language)) break;
    const found =
      all.find(([one]) => one.toLowerCase() === language.toLowerCase()) ??
      all.find(([one]) => base(one) === base(language));
    if (found) return { ...own, ...found[1], language: found[0] };
  }
  return own;
}

/** The languages of this page and then of the browser. */
export function wantedLanguages(): readonly string[] {
  const { documentElement, defaultView } = inject(DOCUMENT);
  return [documentElement.lang, ...(defaultView?.navigator.languages ?? [])].filter(Boolean);
}

/** `pt-BR` as “Brazilian Portuguese”, in the language of this page. */
export function languageName(language: string, page: string): string {
  if (language === 'zxx') return $localize`No words`;
  try {
    return new Intl.DisplayNames([page || 'en'], { type: 'language' }).of(language) ?? language;
  } catch {
    // A tag that this browser doesn't know.
    return language;
  }
}
