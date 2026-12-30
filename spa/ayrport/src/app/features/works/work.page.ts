import {
  Component,
  DestroyRef,
  computed,
  effect,
  ElementRef,
  inject,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { toSignal } from '@angular/core/rxjs-interop';
import { firstValueFrom } from 'rxjs';
import { ReportButton } from '@jagveerllc/platform/accounts';
import { inlineErrors } from '@jagveerllc/platform/http';
import type { Page } from '@jagveerllc/platform/lists';
import { PageTitle } from '@jagveerllc/platform/shell';
import { Instance } from '@/core/instance';
import { labelKeys } from '@/core/labels';
import { Icon } from '@/shared/components/icon';
import { LabelLinks } from '@/shared/components/label-links';
import { SupportLinkComponent } from '@/shared/components/support-link';
import { TitleUnavailableComponent } from '@/shared/components/title-unavailable';
import { media } from '@/core/kinds';
import { Buy } from '@/shared/titles/buy';
import { KindLine } from '@/shared/titles/kind-line';
import { LikeRound } from '@/shared/titles/like-round';
import { MadeBy } from '@/shared/titles/made-by';
import { opening } from '@/shared/titles/opening';
import { SaveRound } from '@/shared/titles/save-round';
import { SeekBar } from '@/shared/titles/seek-bar';
import { ShareRound } from '@/shared/titles/share-round';
import { Shelf } from '@/shared/titles/shelf';
import { TitleColor, colorBar } from '@/shared/titles/title-color';
import { TitleName } from '@/shared/titles/title-name';
import { Opens, SEEN_AFTER } from './opens';
import { Player } from './player';
import { WorkTile } from './work-tile';
import {
  ArtImage,
  type Card,
  Library,
  type Work,
  duration,
  poemLines,
  previewOnly,
  workPath,
} from './works';

/** Handed on with an address: the track is played as soon as its page is there. */
const LISTEN = { listen: true };

/** A poem, a graphic or a track. */

@Component({
  imports: [
    ArtImage,
    Buy,
    Icon,
    KindLine,
    LabelLinks,
    LikeRound,
    MadeBy,
    ReportButton,
    RouterLink,
    SaveRound,
    SeekBar,
    ShareRound,
    Shelf,
    SupportLinkComponent,
    TitleColor,
    TitleName,
    TitleUnavailableComponent,
    WorkTile,
  ],
  templateUrl: './work.page.html',
  styleUrl: './work.page.css',
})
export class WorkPage {
  private readonly http = inject(HttpClient);
  private readonly instance = inject(Instance);
  readonly library = inject(Library);
  readonly player = inject(Player);
  private readonly opens = inject(Opens);
  private readonly title = inject(PageTitle);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly params = toSignal(this.route.paramMap, {
    initialValue: this.route.snapshot.paramMap,
  });
  private readonly query = toSignal(this.route.queryParamMap, {
    initialValue: this.route.snapshot.queryParamMap,
  });
  readonly medium = media.find((m) => m.kind === this.route.snapshot.data['kind'])!;
  /** Where its kind is listed, or the front page where it isn't. */
  readonly list = this.instance.listPath(this.medium.kind);
  readonly work = signal<Work | null>(null);
  readonly index = signal(0);
  readonly zoom = signal(false);
  /** How large a poem is, against its usual size. */
  readonly size = signal(1);
  readonly wrap = signal(true);
  readonly preview = signal(false);
  /** A poem, or the passage of one that has to be bought first. */
  readonly lines = computed(() => {
    const { text, excerpt } = this.work()?.edition ?? {};
    const shown = text || excerpt;
    return this.work()?.kind === 'poem' && shown ? poemLines(shown) : [];
  });
  readonly message = signal('');
  /** Why the page can't show the work. */
  readonly failure = signal<unknown>(null);
  readonly stage = viewChild<ElementRef<HTMLElement>>('stage');
  readonly time = duration;
  readonly path = workPath;
  readonly opening = opening;
  /** The newest of the same sort, without this one. */
  readonly around = signal<Card[]>([]);
  /** The track, or its sample until it is bought. Null for a work without sound. */
  readonly heard = computed(() => {
    const work = this.work();
    return work?.audioUrl ? work : work?.purchase && work.clipUrl ? this.sample(work) : null;
  });
  /** This track is the one in the player. */
  readonly listening = computed(() => {
    const url = this.heard()?.audioUrl;
    return !!url && this.player.current()?.audioUrl === url;
  });
  private touch?: Touch;
  private readonly motion = window.matchMedia?.('(prefers-reduced-motion: reduce)');
  readonly animate = signal(!this.motion?.matches);
  private readonly resetMotion = () => this.animate.set(!this.motion?.matches);

  graphicLabel(position: number, alt: string) {
    return $localize`Show graphic ${position}:position:: ${alt}:alt:`;
  }

  card({ edition: _, work, ...title }: Work): Card {
    return { ...title, author: work.author };
  }

  labelOf(card: Card): string {
    return this.instance.labels(card.kind).brief(card.labels);
  }

  /** What a track sounds like: "K-pop, dramatic". */
  sound({ labels }: Work): string {
    const { types } = this.instance.labels('track');
    const keys = labelKeys(labels);
    return types
      .filter((type) => !type.boolean)
      .flatMap((type) => type.labels.find(({ key }) => keys.includes(key))?.name ?? [])
      .slice(0, 2)
      .map((name, at) => (at ? name.toLocaleLowerCase() : name))
      .join(', ');
  }

  /** On to another track of the same sort, or first to what waits in the queue. */
  turn(by: 1 | -1): void {
    const { player } = this;
    const waiting = by > 0 && this.listening() ? player.queue()[0] : undefined;
    const others = this.around();
    const next = waiting ?? others[this.place + (by > 0 ? 0 : -1)] ?? others.at(by > 0 ? 0 : -1);
    if (next) void this.router.navigate([workPath(next)], { state: LISTEN });
  }
  /** Where this one is among them. */
  private place = 0;

  private async loadAround(work: Work): Promise<void> {
    const labels = this.instance.labels(work.kind);
    const main = labelKeys(work.labels).find((key) =>
      labels.main?.labels.some((label) => label.key === key)
    );
    const params = { kind: work.kind, ...(main && { label: main }) };
    try {
      const page = await firstValueFrom(
        this.http.get<Page<Card>>('/api/works', { ...inlineErrors(), params })
      );
      if (this.work() !== work) return;
      this.place = Math.max(
        0,
        page.items.findIndex(({ id }) => id === work.id)
      );
      this.around.set(page.items.filter(({ id }) => id !== work.id));
    } catch {
      // A convenience on the page.
    }
  }

  constructor() {
    colorBar(() => {
      const work = this.work();
      return work ? (work.color ?? null) : undefined;
    });
    this.motion?.addEventListener('change', this.resetMotion);
    inject(DestroyRef).onDestroy(() =>
      this.motion?.removeEventListener('change', this.resetMotion)
    );
    effect((onCleanup) => {
      const id = this.params().get('id');
      const q = this.query();
      this.library.auth.userId();
      const preview = q.get('preview') === 'true';
      const params: Record<string, string> = {};
      if (preview) params['preview'] = 'true';
      if (q.get('releaseId')) params['releaseId'] = q.get('releaseId')!;
      this.preview.set(preview);
      this.work.set(null);
      this.around.set([]);
      this.failure.set(null);
      this.message.set('');
      this.index.set(0);
      this.resetMotion();
      this.zoom.set(false);
      let seen: number | undefined;
      const sub = untracked(() =>
        this.http.get<Work>('/api/works/' + id, { params, ...inlineErrors() }).subscribe({
          next: (response) => {
            const work = previewOnly(response);
            if (work.kind === this.medium.kind) {
              this.work.set(work);
              this.title.set(work.title);
              // A track counts when it plays.
              if (work.kind !== 'track' && !work.purchase && !preview)
                seen = window.setTimeout(() => this.opens.count(work.id), SEEN_AFTER);
              if (this.instance.lists(work.kind)) void this.loadAround(work);
              const { state } = window.history;
              const track = this.heard();
              if (state?.listen && track) {
                window.history.replaceState({ ...state, listen: false }, '');
                this.player.start(track);
              }
            } else
              void this.router.navigate([workPath(work)], {
                queryParamsHandling: 'preserve',
                replaceUrl: true,
              });
          },
          error: (error) => this.failure.set(error),
        })
      );
      onCleanup(() => {
        sub.unsubscribe();
        window.clearTimeout(seen);
      });
    });
  }
  step(delta: number) {
    const length = this.work()?.images.length ?? 0;
    if (length > 1) this.select((this.index() + delta + length) % length);
  }
  select(index: number) {
    this.zoom.set(false);
    this.index.set(index);
    this.message.set('');
  }
  startSwipe(event: TouchEvent) {
    this.touch = event.touches.length === 1 ? event.touches[0] : undefined;
  }
  endSwipe(event: TouchEvent) {
    const start = this.touch;
    this.touch = undefined;
    if (!start || this.zoom() || event.touches.length) return;
    const end = event.changedTouches[0];
    const dx = end.clientX - start.clientX;
    if (Math.abs(dx) > 55 && Math.abs(dx) > Math.abs(end.clientY - start.clientY))
      this.step(dx > 0 ? -1 : 1);
  }
  async fullscreen() {
    try {
      if (document.fullscreenElement) await document.exitFullscreen();
      else await this.stage()?.nativeElement.requestFullscreen();
    } catch {
      this.message.set($localize`Full screen is unavailable on this device.`);
    }
  }
  sample(work: Work): Work {
    return {
      ...work,
      audioUrl: work.clipUrl,
      title: `${work.title}, ${$localize`sample`}`,
      edition: { ...work.edition, durationSeconds: work.edition.clipDurationSeconds },
    };
  }
  async download(w: Work) {
    const number = this.index() + 1;
    const image = w.images[number - 1];
    if (!w.edition.allowDownload || !image?.fullUrl.startsWith('/api/works/')) return;
    try {
      const blob = await firstValueFrom(
        this.http.get(image.fullUrl, {
          ...inlineErrors(),
          params: { download: true },
          responseType: 'blob',
        })
      );
      if (this.work() !== w) return;
      const link = document.createElement('a');
      link.href = URL.createObjectURL(blob);
      link.download =
        w.title + '-' + number + (image.mediaType === 'image/svg+xml' ? '.svg' : '.webp');
      link.click();
      setTimeout(() => URL.revokeObjectURL(link.href), 15000);
    } catch {
      this.message.set($localize`Download unavailable.`);
    }
  }
}
