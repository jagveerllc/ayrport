import { Component, effect, inject, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { HttpClient } from '@angular/common/http';
import { toSignal } from '@angular/core/rxjs-interop';
import { firstValueFrom } from 'rxjs';
import { HiddenNotice, ReportButton } from '@jagveerllc/platform/accounts';
import { kindName } from '@/core/kinds';
import { ShareRound } from '@/shared/titles/share-round';
import { TitleName } from '@/shared/titles/title-name';
import { WorkCard } from './work-card';
import { WorkCover } from './work-cover';
import { Library, type Card } from './works';
import { errorMessage, inlineErrors, isNotFound } from '@jagveerllc/platform/http';
import { ProfileName, type ProfileSummary, profileName } from '@jagveerllc/platform/profiles';
import { PageTitle } from '@jagveerllc/platform/shell';
import { ConfirmService, LoadErrorComponent } from '@jagveerllc/platform/ui';
import { aboutOwnProfile } from '@/core/own-profile';
/** The most titles in a collection. */
const MAX_ITEMS = 100;

/** `GET /api/collections`. */
export interface Listing {
  id: string;
  title: string;
  introduction: string;
  mine: boolean;
  /** A moderator hid it. Only its owner still sees it. */
  hidden: boolean;
  visibility: string;
  /** Whose it is, for one that isn't private. */
  maker: ProfileSummary | null;
}
interface Collection extends Listing {
  revision: number;
  coverId: string | null;
  items: { work: Card; note: string }[];
}

@Component({
  imports: [
    FormsModule,
    RouterLink,
    HiddenNotice,
    LoadErrorComponent,
    ProfileName,
    ReportButton,
    ShareRound,
    TitleName,
    WorkCard,
    WorkCover,
  ],
  templateUrl: './collections.page.html',
  styles: `
    .entry-cover {
      flex: none;
      align-self: start;
      width: 5.5rem;
      aspect-ratio: 1;
      overflow: hidden;
      border-radius: 0.5rem;
    }
  `,
})
export class CollectionsPage {
  readonly library = inject(Library);
  private readonly http = inject(HttpClient);
  private readonly confirm = inject(ConfirmService);
  private readonly title = inject(PageTitle);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly params = toSignal(this.route.paramMap, {
    initialValue: this.route.snapshot.paramMap,
  });
  readonly query = toSignal(this.route.queryParamMap, {
    initialValue: this.route.snapshot.queryParamMap,
  });
  readonly current = signal<Collection | null>(null);
  readonly collections = signal<Listing[]>([]);
  readonly candidate = signal<Card | null>(null);
  readonly status = signal('');
  /** Why it didn't load, when trying again may help. */
  readonly failure = signal('');
  readonly editing = signal(false);
  readonly busy = signal(false);
  readonly kindName = kindName;
  readonly audiences = [
    { key: 'private', label: $localize`Only me` },
    { key: 'unlisted', label: $localize`Anyone with the link` },
    { key: 'public', label: $localize`Everyone` },
  ];
  readonly audience = ({ visibility }: { visibility: string }) =>
    this.audiences.find((option) => option.key === visibility)?.label;
  private readonly unavailable = $localize`This selection is unavailable. It may have been withdrawn or made private.`;
  private version = 0;
  constructor() {
    effect(() => {
      this.library.auth.userId();
      const id = this.params().get('id');
      const add = this.query().get('add');
      untracked(() => void this.open(id, add));
    });
  }
  async open(id: string | null, add: string | null) {
    const version = ++this.version;
    this.current.set(null);
    this.candidate.set(null);
    this.collections.set([]);
    this.editing.set(false);
    this.failure.set('');
    this.status.set($localize`Loading…`);
    try {
      if (add) {
        const [card] = await firstValueFrom(
          this.http.post<Card[]>('/api/works/resolve', [add], inlineErrors())
        );
        if (version !== this.version) return;
        if (!card) return this.status.set(this.unavailable);
        this.candidate.set(card);
      }
      let added = true;
      if (id) {
        const row = await firstValueFrom(
          this.http.get<Collection>('/api/collections/' + encodeURIComponent(id), inlineErrors())
        );
        if (version !== this.version) return;
        this.current.set(row);
        this.title.set(row.title);
        if (row.mine && this.candidate()) {
          this.editing.set(true);
          added = this.add(this.candidate()!);
        }
      } else {
        const list = await firstValueFrom(
          this.http.get<Listing[]>('/api/collections', inlineErrors())
        );
        if (version !== this.version) return;
        this.collections.set(list);
      }
      if (added) this.status.set('');
    } catch (error) {
      if (version !== this.version) return;
      this.status.set(isNotFound(error) ? this.unavailable : '');
      if (!isNotFound(error)) this.failure.set(errorMessage(error));
    }
  }
  retry() {
    void this.open(this.params().get('id'), this.query().get('add'));
  }
  create() {
    this.current.set({
      id: crypto.randomUUID(),
      title: '',
      introduction: '',
      mine: true,
      hidden: false,
      visibility: 'private',
      maker: null,
      items: [],
      revision: 0,
      coverId: null,
    });
    this.editing.set(true);
    if (this.candidate()) this.add(this.candidate()!);
  }
  /** False when the collection is full, which the page then says. */
  add(card: Card): boolean {
    const c = this.current();
    if (!c || c.items.some((it) => it.work.id === card.id)) return true;
    if (c.items.length >= MAX_ITEMS) {
      this.status.set(
        $localize`A collection holds up to ${MAX_ITEMS}:count: titles. Remove one to add another.`
      );
      return false;
    }
    c.items.push({ work: card, note: '' });
    this.status.set('');
    return true;
  }
  move(index: number, to: number) {
    const items = this.current()!.items;
    const [item] = items.splice(index, 1);
    if (to >= 0) items.splice(to, 0, item);
    else if (this.current()!.coverId === item.work.id) this.current()!.coverId = null;
  }
  /** Whose it is, or for one of their own who sees it. */
  facts(row: Listing): string {
    if (row.hidden) return $localize`Hidden by a moderator`;
    if (row.mine) return $localize`Yours` + ', ' + this.audience(row);
    return row.maker ? profileName(row.maker) : (this.audience(row) ?? '');
  }
  async save(c: Collection) {
    if (this.busy()) return;
    this.busy.set(true);
    try {
      const result = await firstValueFrom(
        this.http.put<{ revision: number }>(
          '/api/collections/' + c.id,
          {
            title: c.title,
            introduction: c.introduction,
            visibility: c.visibility,
            revision: c.revision,
            coverId: c.coverId,
            items: c.items.map((i) => ({ id: i.work.id, note: i.note })),
          },
          inlineErrors()
        )
      );
      if (this.current() !== c) return;
      c.revision = result.revision;
      this.editing.set(false);
      this.status.set($localize`Collection saved.`);
      await this.router.navigate(['/collections', c.id]);
    } catch (error) {
      this.status.set(
        aboutOwnProfile(error)
          ? errorMessage(error)
          : $localize`Collection could not be saved. A work or this collection may have changed. Reload before trying again.`
      );
    } finally {
      this.busy.set(false);
    }
  }
  async remove(c: Collection) {
    const sure = await this.confirm.ask({
      title: $localize`Delete this collection?`,
      message: $localize`Your saved works stay in your library.`,
      confirmLabel: $localize`Delete collection`,
    });
    if (!sure) return;
    try {
      await firstValueFrom(this.http.delete('/api/collections/' + c.id, inlineErrors()));
      if (this.current() === c) void this.router.navigate(['/collections']);
    } catch {
      this.status.set($localize`Could not delete this collection.`);
    }
  }
}
