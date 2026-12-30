import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { inlineErrors } from '@jagveerllc/platform/http';
import type { WorkMetadata } from '@/api/types';
import { AUTOSAVE, AutosaveStore } from '@/core/autosave-store';
import type { GameCard } from '../games/game-card';
import type { SavedSlot } from '../saves/player-data-api';
import { language } from '@jagveerllc/platform/i18n';

export type StoryCard = GameCard & { kind: 'story'; work: WorkMetadata };

export function isStory(card: GameCard): card is StoryCard {
  return card.kind === 'story' && !!card.work;
}

/** What someone does with it: read a story, play a game. */
export const verbFor = ({ kind }: GameCard): string =>
  kind === 'story' ? $localize`Read` : $localize`Play`;

export function languageName(code: string): string {
  try {
    return new Intl.DisplayNames(language(), { type: 'language' }).of(code) || code;
  } catch {
    return code;
  }
}

export function studioLink(workspace: string | null, id: string | null) {
  return workspace && /^[a-z0-9][a-z0-9-]{0,62}$/.test(workspace) && id
    ? ['/w', workspace, 'games', id]
    : ['/studio'];
}

/** The reader owns the checkpoint schema. Display only a short chapter label and completion. */
export function bookmarkLabel(slot: SavedSlot | null) {
  if (!slot) return null;
  const data = slot.data as Record<string, unknown> | null;
  const chapter = data?.['chapterTitle'] ?? data?.['sceneTitle'];
  return {
    completed: data?.['completed'] === true,
    chapter: typeof chapter === 'string' ? chapter.trim().slice(0, 80) : '',
  };
}

export async function deviceBookmark(id: string): Promise<SavedSlot | null> {
  const store = AutosaveStore.forGuest(id);
  if (!store || !(await store.available())) return null;
  return (await store.guestRequest('loadSave', { slot: AUTOSAVE })) as SavedSlot | null;
}

@Injectable({ providedIn: 'root' })
export class StoryApi {
  private readonly http = inject(HttpClient);
  story(id: string, preview: boolean) {
    return this.http.get<GameCard>('/api/stories/' + encodeURIComponent(id), {
      ...inlineErrors(),
      params: preview ? { preview: 'true' } : {},
    });
  }
}
