import { HttpClient, type HttpErrorResponse } from '@angular/common/http';
import { Component, computed, effect, inject, signal, untracked, viewChild } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { errorMessage, inlineErrors, isNotFound } from '@jagveerllc/platform/http';
import { ConfirmService, LoadErrorComponent, trackUnsavedChanges } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import { kindName } from '@/core/kinds';
import { aboutOwnProfile } from '@/core/own-profile';
import { BackLink, PageHistory } from '@/core/page-history';
import { Icon } from '@/shared/components/icon';
import { WorkCover } from '../works/work-cover';
import { type Card, Library } from '../works/works';
import { CollectionCardComponent } from './collection-card';
import {
  AUDIENCES,
  type Collection,
  CollectionChanges,
  type CollectionItem,
  type Cover,
  MAX_ITEMS,
  type Visibility,
  cardOf,
} from './collections';
import { CoverChoice, type NewCover } from './cover-choice';

/** Makes a collection, or changes one of the person's own. The card beside the form shows what others will see. */
@Component({
  imports: [
    BackLink,
    CollectionCardComponent,
    CoverChoice,
    FormsModule,
    Icon,
    LoadErrorComponent,
    RouterLink,
    WorkCover,
  ],
  templateUrl: './collection-editor.page.html',
})
export class CollectionEditorPage {
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly history = inject(PageHistory);
  private readonly changes = inject(CollectionChanges);
  private readonly confirm = inject(ConfirmService);
  protected readonly library = inject(Library);
  private readonly route = inject(ActivatedRoute);
  private readonly params = toSignal(this.route.paramMap);
  private readonly query = toSignal(this.route.queryParamMap);
  private readonly choice = viewChild(CoverChoice);

  protected readonly audiences = AUDIENCES;
  protected readonly kindName = kindName;
  protected readonly collectionsLabel = $localize`Collections`;
  /** As it was read. A new one has the revision 0. */
  protected readonly stored = signal<Collection | null>(null);
  protected readonly title = signal('');
  protected readonly introduction = signal('');
  protected readonly visibility = signal<Visibility>('private');
  protected readonly items = signal<CollectionItem[]>([]);
  protected readonly coverId = signal<string | null>(null);
  protected readonly color = signal('');
  protected readonly uploaded = signal<Cover | null>(null);
  /** A cover that was uploaded before is still being checked. */
  protected readonly checking = signal(false);
  protected readonly upload = signal<NewCover | null>(null);

  protected readonly missing = signal(false);
  /** Why it didn't load, when trying again may help. */
  protected readonly failure = signal('');
  /** What went wrong with the last thing the person did. */
  protected readonly problem = signal('');
  protected readonly busy = signal(false);

  protected readonly works = computed(() => this.items().map(({ work }) => work));
  /** What the person saved and hasn't added yet. */
  protected readonly saved = computed(() => {
    const inside = new Set(this.works().map(({ id }) => id));
    return this.library.saved().filter(({ id }) => !inside.has(id));
  });
  protected readonly preview = computed(() => {
    const works = this.works();
    const chosen = works.find(({ id, coverUrl }) => coverUrl && id === this.coverId());
    const work = chosen ?? works.find(({ coverUrl }) => coverUrl);
    const own = this.upload() ?? this.uploaded();
    const url = own?.url ?? work?.coverUrl;
    return cardOf({
      ...this.stored()!,
      title: this.title().trim() || $localize`Its name`,
      visibility: this.visibility(),
      color: this.color() || null,
      items: this.items(),
      cover: url
        ? { url, fullUrl: url, alt: '', uploaded: !!own, color: own ? null : work?.color }
        : null,
    });
  });
  /** What is saved, as text to compare. */
  private readonly body = computed(() =>
    JSON.stringify({
      title: this.title(),
      introduction: this.introduction(),
      visibility: this.visibility(),
      coverId: this.coverId(),
      color: this.color(),
      items: this.items().map(({ work, note }) => ({ id: work.id, note })),
    })
  );
  private before = '';
  private version = 0;

  constructor() {
    trackUnsavedChanges(() => !!this.stored() && this.changed());
    effect(() => {
      const id = this.params()!.get('id');
      this.library.auth.userId();
      untracked(() => void this.open(id));
    });
  }

  protected retry(): void {
    void this.open(this.params()!.get('id'));
  }

  /** Says when the collection is full. */
  protected add(work: Card): void {
    this.problem.set('');
    if (this.works().some(({ id }) => id === work.id)) return;
    if (this.items().length >= MAX_ITEMS)
      return this.problem.set(
        $localize`A collection holds up to ${MAX_ITEMS}:count: titles. Remove one to add another.`
      );
    this.items.update((items) => [...items, { work, note: '' }]);
  }

  protected move(index: number, to: number): void {
    this.items.update((items) => {
      const moved = [...items];
      moved.splice(to, 0, ...moved.splice(index, 1));
      return moved;
    });
  }

  protected remove({ work }: CollectionItem): void {
    this.problem.set('');
    this.items.update((items) => items.filter((item) => item.work.id !== work.id));
    if (this.coverId() === work.id) this.coverId.set(null);
  }

  protected noteLabel({ work }: CollectionItem): string {
    return $localize`Note about ${work.title}:title:`;
  }

  protected write(item: CollectionItem, note: string): void {
    this.items.update((items) =>
      items.map((other) => (other === item ? { ...item, note } : other))
    );
  }

  protected async save(): Promise<void> {
    const stored = this.stored();
    if (!stored || this.busy() || !this.title().trim()) return;
    this.busy.set(true);
    this.problem.set('');
    const url = '/api/collections/' + stored.id;
    const body = this.body();
    try {
      const { revision } = await firstValueFrom(
        this.http.put<{ revision: number }>(
          url,
          { ...JSON.parse(body), revision: stored.revision },
          inlineErrors()
        )
      );
      this.before = body;
      this.stored.set({ ...stored, revision });
    } catch (error) {
      this.problem.set(
        aboutOwnProfile(error)
          ? errorMessage(error)
          : $localize`Collection could not be saved. A work or this collection may have changed. Reload before trying again.`
      );
      this.busy.set(false);
      return;
    }
    try {
      await this.saveCover(url + '/cover', stored);
      this.history.back('/collections/' + stored.id);
    } catch (error) {
      this.problem.set(
        $localize`The collection is saved, but not its cover.` + ' ' + errorMessage(error)
      );
      this.busy.set(false);
    } finally {
      this.changes.tell(stored.id);
    }
  }

  protected async delete(): Promise<void> {
    const sure = await this.confirm.ask({
      title: $localize`Delete this collection?`,
      message: $localize`Your saved works stay in your library.`,
      confirmLabel: $localize`Delete collection`,
    });
    if (!sure) return;
    try {
      await firstValueFrom(
        this.http.delete('/api/collections/' + this.stored()!.id, inlineErrors())
      );
      const { id } = this.stored()!;
      this.stored.set(null);
      this.changes.tell(id);
      await this.router.navigate(['/collections'], {
        queryParams: { mine: true },
        replaceUrl: true,
      });
    } catch {
      this.problem.set($localize`Could not delete this collection.`);
    }
  }

  private changed(): boolean {
    return this.body() !== this.before || !!this.upload() || this.dropped(this.stored()!);
  }

  /** The person took away the picture that they uploaded before. */
  private dropped(stored: Collection): boolean {
    return (
      (!!stored.cover?.uploaded && !this.uploaded()) || (isChecking(stored) && !this.checking())
    );
  }

  private async saveCover(url: string, stored: Collection): Promise<void> {
    const upload = this.upload();
    if (upload) {
      const form = new FormData();
      form.append('file', upload.file, upload.file.name);
      form.append('altText', upload.alt.trim());
      await firstValueFrom(this.http.put(url, form, inlineErrors()));
    } else if (this.dropped(stored)) {
      await firstValueFrom(this.http.delete(url, inlineErrors()));
    } else return;
    this.upload.set(null);
    this.stored.update((now) => now && { ...now, cover: null, upload: null });
  }

  private async open(id: string | null): Promise<void> {
    const version = ++this.version;
    this.stored.set(null);
    this.missing.set(false);
    this.failure.set('');
    this.problem.set('');
    this.busy.set(false);
    try {
      const collection = id
        ? await firstValueFrom(
            this.http.get<Collection>('/api/collections/' + encodeURIComponent(id), inlineErrors())
          )
        : blank();
      if (version !== this.version) return;
      if (!collection.mine) return this.missing.set(true);
      this.fill(collection);
      const add = this.query()!.get('add');
      if (add) await this.addById(add, version);
      // The form exists once the page has drawn it.
      setTimeout(() => void this.choice()?.look());
    } catch (error) {
      if (version !== this.version) return;
      if (isNotFound(error as HttpErrorResponse)) this.missing.set(true);
      else this.failure.set(errorMessage(error));
    }
  }

  private fill(collection: Collection): void {
    this.title.set(collection.title);
    this.introduction.set(collection.introduction);
    this.visibility.set(collection.visibility);
    this.items.set(collection.items);
    this.coverId.set(collection.coverId);
    this.color.set(collection.color ?? '');
    this.uploaded.set(collection.cover?.uploaded ? collection.cover : null);
    this.checking.set(isChecking(collection));
    this.upload.set(null);
    this.before = this.body();
    this.stored.set(collection);
  }

  private async addById(id: string, version: number): Promise<void> {
    let work: Card | undefined;
    try {
      [work] = await firstValueFrom(
        this.http.post<Card[]>('/api/works/resolve', [id], inlineErrors())
      );
    } catch (error) {
      if (version === this.version) this.problem.set(errorMessage(error));
      return;
    }
    if (version !== this.version) return;
    if (work) this.add(work);
    else this.problem.set($localize`This title can’t be added any more.`);
  }
}

function isChecking({ upload }: Collection): boolean {
  return !!upload && upload.status !== 'Failed';
}

function blank(): Collection {
  return {
    id: crypto.randomUUID(),
    title: '',
    introduction: '',
    visibility: 'private',
    mine: true,
    hidden: false,
    maker: null,
    color: null,
    cover: null,
    coverId: null,
    revision: 0,
    items: [],
    upload: null,
  };
}
