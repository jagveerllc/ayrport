import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { provideStubAuth, StubAuthProvider } from '@jagveerllc/platform/testing';
import { provideTestInstance } from '@/core/instance.testing';
import { previewOnly, type Work } from '../works/works';
import type { WorkCard } from './explore-card';
import { FeedCaption } from './feed-caption';
import { FeedWorks } from './feed-works';
import { WorkFrame } from './work-frame';

const image = (id: string, animated = false) => ({
  id,
  altText: id,
  previewUrl: `/api/works/w/images/${id}/preview`,
  fullUrl: `/api/works/w/images/${id}/full`,
  animated,
});
const card = (kind: WorkCard['kind'], cover: string | null = null) =>
  ({
    kind,
    gameId: 'w',
    forEveryone: true,
    gameletId: null,
    cover: cover && {
      id: cover,
      altText: cover,
      public: true,
      renditions: {
        full: { url: image(cover).fullUrl },
        preview: { url: image(cover).previewUrl },
      },
    },
  }) as unknown as WorkCard;
const work = (kind: WorkCard['kind'], edition: object, more: object = {}) =>
  ({
    id: 'w',
    kind,
    images: [],
    work: { author: 'Mia', language: 'en', accessibility: [] },
    tags: [],
    contentNotes: '',
    ...more,
    edition: { coverIndex: 0, ...edition },
  }) as unknown as Work;

/** The browser's player, as far as a card uses it. */
class Sound {
  static last: Sound;
  static allowed = true;
  src = '';
  muted = false;
  ended = false;
  error = null;
  currentTime = 0;
  onplaying?: (() => void) | null;
  onpause?: (() => void) | null;
  ontimeupdate?: (() => void) | null;
  onerror?: (() => void) | null;
  onended?: (() => void) | null;
  playing = false;
  constructor() {
    Sound.last = this;
  }
  play() {
    if (!Sound.allowed) return Promise.reject(new DOMException('', 'NotAllowedError'));
    this.playing = true;
    this.onplaying?.();
    return Promise.resolve();
  }
  pause() {
    this.playing = false;
    this.onpause?.();
  }
  load() {}
  removeAttribute() {
    this.src = '';
  }
}

function setup(shown: WorkCard, loaded?: Work | null) {
  const fixture = TestBed.createComponent(WorkFrame);
  const states: string[] = [];
  const sounds: string[] = [];
  fixture.componentInstance.stateChange.subscribe((state) => states.push(state));
  fixture.componentInstance.soundChange.subscribe((sound) => sounds.push(sound));
  fixture.componentRef.setInput('card', shown);
  fixture.componentRef.setInput('work', loaded);
  fixture.detectChanges();
  const host = fixture.nativeElement as HTMLElement;
  return {
    fixture,
    host,
    states,
    sounds,
    set(name: string, value: unknown) {
      fixture.componentRef.setInput(name, value);
      fixture.detectChanges();
    },
    sources: () => [...host.querySelectorAll('.strip img')].map((img) => img.getAttribute('src')),
  };
}

describe('Works in the feed', () => {
  beforeEach(() => {
    Sound.allowed = true;
    vi.stubGlobal('Audio', Sound);
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        provideStubAuth(new StubAuthProvider()),
        provideTestInstance({ kinds: ['poem', 'image', 'track'] }),
        FeedWorks,
      ],
    });
  });
  afterEach(() => vi.unstubAllGlobals());

  it('loads the works near the card, forgets the others and tries a failed one again', () => {
    const works = TestBed.inject(FeedWorks);
    const http = TestBed.inject(HttpTestingController);
    const [tides, dawn, dusk] = ['tides', 'dawn', 'dusk'].map((gameId) => ({
      ...card('poem'),
      gameId,
    }));
    works.keep([tides, dawn]);
    http.expectOne('/api/works/tides').flush({ id: 'tides' });
    const slow = http.expectOne('/api/works/dawn');
    expect([works.of(tides)?.id, works.of(dawn)]).toEqual(['tides', undefined]);
    works.keep([tides, dusk]);
    expect(slow.cancelled).toBe(true);
    http.expectOne('/api/works/dusk').flush('', { status: 503, statusText: 'Busy' });
    expect(works.of(dusk)).toBeNull();
    works.retry(dusk);
    expect(works.of(dusk)).toBeUndefined();
    http.expectOne('/api/works/dusk').flush({ id: 'dusk' });
    expect(works.of(dusk)?.id).toBe('dusk');
    http.verify();
  });

  it('shows a poem in its lines, or that it couldn’t be loaded', () => {
    const page = setup(card('poem'));
    expect(page.host.querySelector('[role=status]')).not.toBeNull();
    page.set('work', work('poem', { text: 'The sea\n    turns\n\nagain', language: 'en' }));
    expect([...page.host.querySelectorAll('.poem p')].map((p) => p.textContent)).toEqual([
      'The sea',
      '    turns',
      '',
      'again',
    ]);
    expect(page.host.querySelector('.poem')?.getAttribute('lang')).toBe('en');
    page.set('work', null);
    expect(page.host.textContent).toContain('This title couldn’t load.');
    expect(page.states).toEqual(['loading', 'started', 'error']);
  });

  const purchase = {
    url: 'https://accounts.example/marketplace?offer=listing-abc',
    offers: [{ kind: 'sale', label: 'Full edition', amount: 150, currency: 'usd' }],
  };

  it('shows only the free first graphic and poem excerpt for a locked edition', () => {
    const page = setup(
      { ...card('image'), purchase },
      work('image', { coverIndex: 1 }, { images: [image('cover'), image('rest')] })
    );
    expect(page.sources()).toEqual([image('cover').fullUrl]);
    page.set('card', card('poem'));
    page.set('work', work('poem', { text: 'Private', excerpt: 'Public' }, { purchase }));
    expect(page.host.textContent).toContain('Public');
    expect(page.host.textContent).not.toContain('Private');
  });

  it('allows only a confirmed free cover download on a locked gallery', () => {
    const gallery = work(
      'image',
      { allowDownload: true },
      { images: [image('cover')], fileCount: 4 }
    );
    const locked = { ...gallery, purchase };
    expect(previewOnly(locked).edition.allowDownload).toBe(true);
    expect(previewOnly(gallery, purchase).edition.allowDownload).toBe(false);
    expect(previewOnly({ ...locked, fileCount: 1 }).edition.allowDownload).toBe(false);
    const preview = { ...image('cover'), fullUrl: image('cover').previewUrl };
    expect(previewOnly({ ...locked, images: [preview] }).edition.allowDownload).toBe(false);
    const mixed = previewOnly({ ...locked, images: [image('cover'), image('rest')] });
    expect(mixed.images).toEqual([image('cover')]);
    expect(mixed.edition.allowDownload).toBe(false);
  });

  it('never falls back to the full recording when a paid sample is missing', () => {
    const page = setup(
      { ...card('track'), purchase },
      work('track', {}, { audioUrl: '/api/works/w/audio/all' })
    );
    expect(page.states).toEqual(['error']);
  });

  it('shows the full title price and sends free scenes and gamelets to details before launch', () => {
    const fixture = TestBed.createComponent(FeedCaption);
    const host = fixture.nativeElement as HTMLElement;
    for (const kind of ['game', 'story']) {
      fixture.componentRef.setInput('card', {
        ...card('image'),
        kind,
        gameletId: 'scene',
        title: 'Test',
        purchase,
      });
      fixture.detectChanges();
      expect(host.textContent).toContain('$1.50');
      expect(host.querySelector('[data-testid=full-title]')?.getAttribute('href')).toBe(
        kind === 'game' ? '/artifacts/w' : '/stories/w'
      );
    }
  });

  it('shows a graphic’s cover at once, then the others after it', () => {
    const page = setup(card('image', 'dusk'));
    expect(page.states).toEqual(['started']);
    expect(page.sources()).toEqual([image('dusk').fullUrl]);
    const images = [image('dawn'), image('noon'), image('dusk')];
    page.set('work', work('image', { coverIndex: 2 }, { images }));
    // The next one is ready, and the one after it can wait.
    expect(page.sources()).toEqual([image('dusk').fullUrl, image('dawn').fullUrl, null]);
    expect(page.host.textContent).toContain('1 / 3');
    page.set('sharp', false);
    expect(page.sources()[0]).toBe(image('dusk').previewUrl);
  });

  it('resets the gallery only when switching titles', () => {
    const shown = card('image', 'dusk');
    const page = setup(shown, work('image', {}, { images: [image('dusk'), image('dawn')] }));
    const strip = page.host.querySelector<HTMLElement>('.strip')!;
    strip.scrollLeft = 300;
    page.set('card', { ...shown, liked: true });
    expect(strip.scrollLeft).toBe(300);
    page.set('card', { ...shown, gameId: 'another' });
    expect(strip.scrollLeft).toBe(0);
  });

  it('holds an animation still while it is paused', () => {
    const page = setup(card('image', 'dusk'), work('image', {}, { images: [image('dusk', true)] }));
    expect(page.sources()).toEqual([image('dusk').fullUrl]);
    page.set('paused', true);
    expect(page.sources()).toEqual([image('dusk').previewUrl]);
  });

  it('plays a track’s sample, with its part of the waveform, until the card says otherwise', () => {
    const waveform = Array.from({ length: 100 }, (_, n) => n);
    const track = work(
      'track',
      { durationSeconds: 200, clipStartSeconds: 20, clipDurationSeconds: 30, waveform },
      { audioUrl: '/api/works/w/audio/all', clipUrl: '/api/works/w/audio/sample' }
    );
    const page = setup(card('track'), track);
    const sound = Sound.last;
    expect([sound.src, sound.playing]).toEqual(['/api/works/w/audio/sample', true]);
    expect(page.states).toEqual(['loading', 'started']);
    // 100 peaks for 200 seconds: the sample starts a tenth into them and ends at a quarter.
    const bars = [...page.host.querySelectorAll<HTMLElement>('.wave i')];
    const peak = (bar: HTMLElement) => ((parseFloat(bar.style.height) - 6) / 94) * 255;
    expect(peak(bars[0])).toBeCloseTo(9.9, 1);
    expect(peak(bars.at(-1)!)).toBeCloseTo(24.75, 1);
    sound.currentTime = 10;
    sound.ontimeupdate!();
    page.fixture.detectChanges();
    expect(page.host.querySelectorAll('.wave .played')).toHaveLength(Math.ceil(bars.length / 3));
    expect(page.host.textContent).toContain('0:10 / 0:30');

    page.set('muted', true);
    page.set('paused', true);
    expect([sound.muted, sound.playing]).toEqual([true, false]);
    page.set('paused', false);
    expect(sound.playing).toBe(true);
    sound.onended!();
    expect(page.states.at(-1)).toBe('completed');
    page.fixture.componentInstance.restart();
    expect([sound.currentTime, page.states.at(-1)]).toEqual([0, 'started']);
    page.fixture.destroy();
    expect([sound.src, sound.playing]).toEqual(['', false]);
  });

  it('restarts a failed track from its inline retry button', () => {
    const page = setup(card('track'), work('track', {}, { audioUrl: '/api/works/w/audio/all' }));
    const original = Sound.last;
    original.onerror!();
    page.fixture.detectChanges();
    expect(page.states.at(-1)).toBe('error');
    page.host.querySelector('button')!.click();
    page.fixture.detectChanges();
    expect(Sound.last).not.toBe(original);
    expect(page.states.at(-1)).toBe('started');
  });

  it('asks for a tap where the browser wants one before it plays', async () => {
    Sound.allowed = false;
    const track = work('track', { durationSeconds: 200 }, { audioUrl: '/api/works/w/audio/all' });
    const page = setup(card('track'), track);
    await page.fixture.whenStable();
    page.fixture.detectChanges();
    expect([page.states.at(-1), page.sounds]).toEqual(['ready', ['blocked']]);
    Sound.allowed = true;
    page.host.querySelector('button')!.click();
    page.fixture.detectChanges();
    expect(page.states.at(-1)).toBe('started');
    expect(page.host.querySelector('button')).toBeNull();
  });
});
