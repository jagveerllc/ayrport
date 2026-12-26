// SPDX-License-Identifier: Apache-2.0
// Types for author hooks and the classic browser bridge. Load bridge/bridge.js
// after ayrport.v2.js on the isolated publication origin.
export as namespace AyrportStories;

export type Format = 'illustrated-story' | 'motion-comic' | 'interactive-fiction' |
  'living-storybook' | 'cinematic-short' | 'interactive-documentary';

export interface Story {
  formatVersion: 1;
  format?: Format;
  id: string;
  title: string;
  language: string;
  direction?: 'ltr' | 'rtl';
  start: string;
  migrations?: Record<string, string>;
  assets?: string[];
  scenes: Scene[];
  excerpts?: Excerpt[];
}

export type Scene = {
  id: string;
  title: string;
  chapterId?: string;
  description: string;
  text: string[];
  paragraphIds?: string[];
  paragraphCueSeconds?: number[];
  captions?: string[];
  audio?: string;
  image?: string;
  motion?: 'drift' | 'rise' | 'none';
  durationSeconds: number;
  interaction?: { label: string; reveal: string; atSeconds: number };
  variants?: { whenChoiceId: string; text: string[] }[];
  hotspots?: Hotspot[];
} & ({ next?: string; choices?: never } | { next?: never; choices: Choice[] });

export interface Choice {
  id: string;
  label: string;
  next: string;
}

export type Hotspot = {
  id: string;
  label: string;
  text: string;
} & ({ x: number; y: number } | { x?: never; y?: never });

export interface Excerpt {
  slug: string;
  title: string;
  suitability?: 'general' | 'mature';
  contentNotes?: string;
  scenes: string[];
  routeId: string;
  durationSeconds: number;
}

export interface Progress {
  sceneId: string;
  chapterId?: string;
  paragraphId?: string;
  inspected?: readonly string[];
  history?: readonly string[];
  choiceIds?: readonly string[];
  revealed?: boolean;
  completed?: boolean;
  offsetSeconds?: number;
}

export interface Bookmark extends Progress {
  readonly formatVersion: 1;
  readonly storyId: string;
  readonly sceneTitle: string;
  readonly updatedAt?: number;
}

export type SaveState = 'loading' | 'cloud' | 'device' | 'preview' | 'saving' | 'saved' |
  'failed' | 'unavailable' | 'protected' | 'conflict' | 'excerpt';

export interface Status {
  state: SaveState;
  error?: string;
  bookmark?: Bookmark | null;
  local?: Progress | null;
  remote?: Bookmark | null;
}

export type Command = {
  type: 'pause' | 'resume' | 'restart' | 'mute' | 'listen' | 'dispose';
  paused?: boolean;
  muted?: boolean;
  reducedMotion?: boolean;
} | { type: 'speed'; rate: 0.5 | 0.75 | 1 | 1.25 | 1.5 | 1.75 | 2 };

export interface Session {
  readonly mode: 'full' | 'excerpt';
  readonly state: SaveState;
  readonly bookmark: Bookmark | null;
  readonly excerpt: Excerpt | null;
  readonly routeId: string | null;
  readonly protected: boolean;
  readonly preview?: boolean;
  readonly recovered?: boolean;
  readonly paused: boolean;
  readonly muted: boolean;
  readonly reducedMotion: boolean;
  ready(options?: { playbackSpeed?: boolean }): void;
  started(): void;
  finished(): void;
  dispose(): void;
  save(progress: Progress): Promise<Bookmark | null>;
  protect?(): void;
  adopt(progress: Progress): Promise<Bookmark | null>;
  retry(): Promise<Bookmark | null>;
  resolveConflict(choice: 'remote' | 'local'): Promise<Bookmark | null>;
}

export const version: '1.0.0';
export function findExcerpt(story: Story, id: string): Excerpt;
export function open(story: Story, options?: {
  onStatus?(status: Status): void;
  onCommand?(command: Command): void;
}): Promise<Session>;

export interface ArtHook {
  mount(container: HTMLElement, scene: Scene, options: {
    paused: boolean;
    reducedMotion: boolean;
    revealed: boolean;
    onReveal(): void;
    onInspect(id?: string): void;
  }): {
    setPaused(paused: boolean): void;
    setReducedMotion(reduced: boolean): void;
    reveal(): void;
    destroy(): void;
  };
}

export interface AudioHook {
  mount(callbacks: { onEnded(): void; onError(reason?: unknown): void }): {
    play(scene: Scene, offsetSeconds: number, rate: number): Promise<void>;
    getTime(): number;
    setRate(rate: number): void;
    pause(): void;
    stop(): void;
    destroy(): void;
  };
}

declare global {
  var StoryArt: ArtHook | undefined;
  var StoryAudio: AudioHook | undefined;
}
