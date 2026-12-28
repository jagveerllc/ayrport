import { HttpClient } from '@angular/common/http';
import { Component, DestroyRef, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { HiddenNotice, ReportButton } from '@jagveerllc/platform/accounts';
import { errorMessage, inlineErrors, isNotFound } from '@jagveerllc/platform/http';
import { ProfileName } from '@jagveerllc/platform/profiles';
import { PageTitle } from '@jagveerllc/platform/shell';
import { LoadErrorComponent } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import type { PublicationKind } from '@/api/types';
import { media } from '@/core/kinds';
import { BackLink } from '@/core/page-history';
import { Icon } from '@/shared/components/icon';
import { SaveRound } from '@/shared/titles/save-round';
import { ShareRound } from '@/shared/titles/share-round';
import { TitleColor, colorBar } from '@/shared/titles/title-color';
import { TitleName } from '@/shared/titles/title-name';
import { poll } from '@/shared/utils/poll';
import { WorkCard } from '../works/work-card';
import { workPath } from '../works/works';
import { CollectionCardComponent } from './collection-card';
import { CollectionImage } from './collection-image';
import {
  type Collection,
  type CollectionCard,
  CollectionChanges,
  type CollectionPage as Listed,
  SavedCollections,
  audienceName,
  cardOf,
  colorOf,
  isOpen,
  titleCount,
} from './collections';

/** How many other collections there are at the end. */
const OTHERS = 4;

/** One collection: its name on its color with its cover, what is inside, and the way to others. */
@Component({
  imports: [
    BackLink,
    CollectionCardComponent,
    CollectionImage,
    HiddenNotice,
    Icon,
    LoadErrorComponent,
    ProfileName,
    ReportButton,
    RouterLink,
    SaveRound,
    ShareRound,
    TitleColor,
    TitleName,
    WorkCard,
  ],
  templateUrl: './collection.page.html',
})
export class CollectionPage {
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly title = inject(PageTitle);
  protected readonly saves = inject(SavedCollections);
  private readonly params = toSignal(inject(ActivatedRoute).paramMap);
  protected readonly collection = signal<Collection | null>(null);
  /** It isn't there, or not for this person. */
  protected readonly missing = signal(false);
  /** Why it didn't load, when trying again may help. */
  protected readonly failure = signal('');
  protected readonly others = signal<readonly CollectionCard[]>([]);
  protected readonly color = computed(() => {
    const collection = this.collection();
    return collection && colorOf(collection);
  });
  protected readonly open = computed(() => {
    const collection = this.collection();
    return !!collection && isOpen(collection);
  });
  protected readonly card = computed(() => cardOf(this.collection()!));
  /** The kinds of titles inside, where there are enough to choose from. */
  protected readonly kinds = computed(() => {
    const items = this.collection()?.items ?? [];
    const kinds = media.filter(({ kind }) => items.some(({ work }) => work.kind === kind));
    return items.length > 8 && kinds.length > 1 ? kinds : [];
  });
  protected readonly kind = signal<PublicationKind | null>(null);
  protected readonly items = computed(() => {
    const kind = this.kind();
    return (this.collection()?.items ?? []).filter(({ work }) => !kind || work.kind === kind);
  });
  protected readonly audienceName = audienceName;
  protected readonly titleCount = titleCount;
  private version = 0;
  private gone = false;

  constructor() {
    colorBar(() => (this.collection() ? this.color() : undefined));
    inject(DestroyRef).onDestroy(() => (this.gone = true));
    const changes = inject(CollectionChanges).count;
    let last = '';
    effect(() => {
      const id = this.params()!.get('id')!;
      const now = `${id} ${this.saves.auth.userId()}`;
      changes();
      // What shows stays until its owner's change is there.
      const same = now === last;
      last = now;
      untracked(() => void this.load(id, same));
    });
  }

  protected retry(): void {
    void this.load(this.params()!.get('id')!);
  }

  /** Opens any title of those that show. */
  protected surprise(): void {
    const items = this.items();
    const { work } = items[Math.floor(Math.random() * items.length)];
    void this.router.navigateByUrl(workPath(work));
  }

  private read(id: string): Promise<Collection> {
    return firstValueFrom(
      this.http.get<Collection>(`/api/collections/${encodeURIComponent(id)}`, inlineErrors())
    );
  }

  private async load(id: string, keep = false): Promise<void> {
    const version = ++this.version;
    if (!keep) this.collection.set(null);
    this.missing.set(false);
    this.failure.set('');
    this.kind.set(null);
    try {
      const collection = await this.read(id);
      if (version !== this.version) return;
      this.collection.set(collection);
      this.title.set(collection.title);
      void this.loadOthers(id, version);
      if (collection.upload && collection.upload.status !== 'Failed')
        void this.waitForCover(id, version);
    } catch (error) {
      if (version !== this.version) return;
      this.collection.set(null);
      if (isNotFound(error)) this.missing.set(true);
      else this.failure.set(errorMessage(error));
    }
  }

  /** The new cover shows as soon as it has been checked. */
  private async waitForCover(id: string, version: number): Promise<void> {
    const checked = await poll(
      () => this.read(id),
      ({ upload }) => !upload || upload.status === 'Failed',
      { deadlineMs: 180_000, active: () => !this.gone && version === this.version }
    ).catch(() => null);
    if (checked) this.collection.set(checked);
  }

  /** Any others. Without them the page still has everything. */
  private async loadOthers(id: string, version: number): Promise<void> {
    this.others.set([]);
    const page = await firstValueFrom(
      this.http.get<Listed>('/api/collections', {
        ...inlineErrors(),
        params: { sort: 'shuffle' },
      })
    ).catch(() => null);
    if (page && version === this.version)
      this.others.set(page.items.filter((other) => other.id !== id).slice(0, OTHERS));
  }
}
