import { HttpClient } from '@angular/common/http';
import {
  Component,
  DestroyRef,
  computed,
  effect,
  inject,
  input,
  signal,
  untracked,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { firstValueFrom, type Observable } from 'rxjs';
import { Instance } from '@/core/instance';
import { ConfirmDialogComponent } from '@jagveerllc/platform/ui';
import { Dialog } from '@jagveerllc/platform/ui';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { ExcerptFrame } from '@/features/explore/excerpt-frame';
import type { GameletState } from '@/features/explore/card-frame';

interface Declaration {
  slug: string;
  title: string;
  durationSeconds: number;
  routeId: string;
  suitability: 'general' | 'mature';
  contentNotes?: string;
}
interface Revision {
  id: string;
  title: string;
  available: boolean;
  entry: 'excerpt';
  blockedReason?: string | null;
}
interface Slot {
  id: string;
  slug: string;
  stateToken: string;
  activeRevisionId: string | null;
  revisions: Revision[];
}
interface Excerpts {
  limit: number;
  releaseId: string | null;
  declarations: Declaration[];
  retiredSlugs?: string[];
  items: Slot[];
}
interface Row {
  slug: string;
  title: string;
  declaration?: Declaration;
  slot?: Slot;
  current?: Revision;
  live: boolean;
  retired: boolean;
  reason: string;
}
type Action = 'publish' | 'withdraw' | 'delete' | 'draft';
interface Review {
  action: Action;
  rows: Row[];
  title: string;
  message: string;
  label: string;
}

@Component({
  selector: 'app-studio-excerpts',
  imports: [ConfirmDialogComponent, RouterLink, Dialog, ExcerptFrame],
  templateUrl: './studio-excerpts.html',
  styles: `
    @media (max-width: 639px) {
      .dialog {
        height: 100dvh;
        max-height: 100dvh;
        border: 0;
        border-radius: 0;
      }
      .dialog-header {
        padding: max(0.5rem, env(safe-area-inset-top)) 0.75rem 0.5rem;
      }
      .dialog-body {
        display: flex;
        flex-direction: column;
        flex: 1;
        padding: 0;
      }
      .sample-art {
        width: 100%;
        flex: 1;
        min-height: 15rem;
      }
      footer {
        padding: 0.5rem 0.25rem max(0.5rem, env(safe-area-inset-bottom));
        gap: 0.375rem;
      }
    }
  `,
})
export class StudioExcerptsComponent {
  readonly workspace = input.required<string>();
  readonly workspaceSlug = input.required<string>();
  readonly storyId = input.required<string>();
  readonly release = input.required<string | null>();
  readonly canEdit = input.required<boolean>();
  readonly isPublic = input.required<boolean>();
  readonly mature = input.required<boolean>();
  readonly parentToken = input.required<string>();

  private readonly http = inject(HttpClient);
  private readonly destroy = inject(DestroyRef);
  private readonly url = computed(
    () =>
      '/api/workspaces/' +
      encodeURIComponent(this.workspace()) +
      '/stories/' +
      encodeURIComponent(this.storyId()) +
      '/excerpts'
  );
  private generation = 0;
  protected readonly instance = inject(Instance);
  protected readonly list = signal<Excerpts | null>(null);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly outcomes = signal<{ slug: string; message: string; failed: boolean }[]>([]);
  protected readonly selected = signal<string[]>([]);
  protected readonly review = signal<Review | null>(null);
  protected readonly preview = signal<Row | null>(null);
  protected readonly muted = signal(true);
  protected readonly paused = signal(false);
  protected readonly status = signal<GameletState>('loading');
  protected readonly rows = computed((): Row[] => {
    const data = this.list();
    if (!data) return [];
    const slugs = new Set([...data.declarations, ...data.items].map((item) => item.slug));
    return Array.from(slugs, (slug) => {
      const declaration = data.declarations.find((d) => d.slug === slug);
      const slot = data.items.find((item) => item.slug === slug);
      // Availability binds the exact declared digest *and* the active release, even if its title is unchanged.
      const current = slot?.revisions.find((r) => r.available && r.entry === 'excerpt');
      const title = declaration?.title ?? slot?.revisions[0]?.title ?? slug;
      const retired = data.retiredSlugs?.includes(slug) === true;
      let reason = '';
      if (retired) reason = 'This slug was retired. Use a new slug in your next build.';
      else if (!declaration)
        reason = 'Missing from this release. Restore its declaration or retire the slot.';
      else if (slot && !current)
        reason = 'This build needs a new draft. Review the destination and advisory.';
      else if (!slot && data.items.length >= data.limit)
        reason = 'All slots are in use. Retire an unused slot to create a draft.';
      else if (!this.mature() && declaration.suitability === 'mature')
        reason = 'This excerpt has mature themes. Give the story the same content label first.';
      else if (!this.isPublic()) reason = 'Publish the story publicly first.';
      else if (current?.blockedReason) reason = current.blockedReason;
      else if (!this.instance.opens('story') || !this.instance.lists('story'))
        reason = 'Public story discovery or reading is paused.';
      const live = !!current && !reason && slot?.activeRevisionId === current.id;
      return { slug, title, declaration, slot, current, live, reason, retired };
    });
  });
  protected readonly drafts = computed(
    () =>
      this.rows().filter((row) => row.current && row.current.id !== row.slot?.activeRevisionId)
        .length
  );
  protected readonly live = computed(() => this.rows().filter((row) => row.live).length);
  protected readonly blocked = computed(() => this.rows().filter((row) => row.reason).length);
  protected readonly pending = computed(
    () => this.rows().filter((row) => row.declaration && !row.current && !row.retired).length
  );
  protected readonly chosen = computed(() =>
    this.rows().filter((row) => this.publishable(row) && this.selected().includes(row.current!.id))
  );

  constructor() {
    effect(() => {
      // A replacement build or audience change always invalidates earlier selections.
      this.url();
      this.release();
      this.parentToken();
      this.canEdit();
      untracked(() => {
        this.outcomes.set([]);
        void this.load();
      });
    });
  }

  private request<T>(source: Observable<T>): Promise<T> {
    return firstValueFrom(source.pipe(takeUntilDestroyed(this.destroy)));
  }

  protected async load(failed: Row[] = []): Promise<void> {
    const request = ++this.generation;
    this.review.set(null);
    this.preview.set(null);
    this.error.set('');
    this.selected.set([]);
    this.list.set(null);
    this.busy.set(true);
    try {
      const data = await this.request(this.http.get<Excerpts>(this.url(), inlineErrors()));
      if (request !== this.generation) return;
      if (data.releaseId !== this.release()) {
        this.error.set(
          'The active release changed. Refresh release status before reviewing excerpts.'
        );
        return;
      }
      this.list.set(data);
      // Retry only reviewed revisions that still have the exact same state. Never silently switch builds.
      this.selected.set(
        this.rows()
          .filter(
            (row) =>
              this.publishable(row) &&
              failed.some(
                (previous) =>
                  previous.current?.id === row.current?.id &&
                  previous.slot?.stateToken === row.slot?.stateToken
              )
          )
          .map((row) => row.current!.id)
      );
    } catch (error) {
      if (request === this.generation) this.error.set(errorMessage(error));
    } finally {
      if (request === this.generation) this.busy.set(false);
    }
  }

  protected publishable(row: Row): boolean {
    return !!(
      this.canEdit() &&
      this.instance.publishes('story') &&
      row.current &&
      row.declaration &&
      !row.live &&
      !row.reason
    );
  }

  protected reviewed(row: Row): boolean {
    return this.publishable(row) && !!row.current && this.selected().includes(row.current.id);
  }

  protected select(id: string, checked: boolean): void {
    this.selected.update((ids) => (checked ? [...ids, id] : ids.filter((item) => item !== id)));
  }

  protected openPreview(row: Row): void {
    if (!row.current || !row.declaration || !this.instance.opens('story')) return;
    this.muted.set(true);
    this.paused.set(false);
    this.status.set('loading');
    this.preview.set(row);
  }

  protected ask(action: Action, rows: Row[]): void {
    if (!rows.length || this.busy() || !this.canEdit()) return;
    if (action === 'publish' && rows.some((row) => !this.reviewed(row))) return;
    const row = rows[0];
    const names = rows.map((r) => '“' + r.title + '”').join(', ');
    const copy = {
      publish: {
        title:
          rows.length === 1
            ? 'Publish this excerpt?'
            : 'Publish ' + rows.length + ' reviewed excerpts?',
        label: rows.length === 1 ? 'Publish excerpt' : 'Publish selected',
        message:
          names +
          ' will appear in Explore. Confirm you reviewed each sample, advisory and destination for this build.',
      },
      delete: {
        title: 'Permanently retire this slot?',
        label: 'Retire slot',
        message:
          'This removes all revisions of “' +
          row.slug +
          '” and frees the slot. The slug stays reserved.',
      },
      withdraw: {
        title: 'Withdraw this excerpt?',
        label: 'Withdraw excerpt',
        message:
          'Remove “' + row.slug + '” from public discovery and keep its revisions as drafts.',
      },
      draft: {
        title: 'Save a private draft?',
        label: 'Save draft',
        message:
          names +
          ' will use the active build. Continue opens “' +
          row.declaration?.routeId +
          '”. Preview before publishing.',
      },
    };
    this.review.set({ action, rows, ...copy[action] });
  }

  private change(action: Action, row: Row): Promise<unknown> {
    const slot = row.slot;
    const endpoint = slot ? this.url() + '/' + encodeURIComponent(slot.id) : this.url();
    const stateToken = slot?.stateToken;
    if (
      action === 'draft' &&
      !row.retired &&
      row.declaration &&
      this.instance.publishes('story') &&
      !row.current
    ) {
      const body = {
        entry: 'excerpt',
        releaseId: this.release(),
        ...(slot ? { stateToken } : { slug: row.slug }),
      };
      return this.request(
        this.http.post(slot ? endpoint + '/revisions' : endpoint, body, inlineErrors())
      );
    }
    if (action === 'delete' && slot)
      return this.request(
        this.http.delete(endpoint, { ...inlineErrors(), params: { stateToken: slot.stateToken } })
      );
    if (slot && (action === 'withdraw' || (action === 'publish' && this.reviewed(row))))
      return this.request(
        this.http.put(
          endpoint + '/publication',
          { stateToken, revisionId: action === 'publish' ? row.current!.id : null },
          inlineErrors()
        )
      );
    throw new Error('Refresh the list and review this revision again.');
  }

  protected async confirm(): Promise<void> {
    const review = this.review();
    if (!review || this.busy() || !this.canEdit()) return;
    const generation = this.generation;
    this.review.set(null);
    this.busy.set(true);
    this.outcomes.set([]);
    const failed: Row[] = [];
    for (const row of review.rows) {
      if (generation !== this.generation || this.destroy.destroyed || !this.canEdit()) return;
      try {
        await this.change(review.action, row);
        const message = {
          publish: 'Published',
          delete: 'Retired',
          withdraw: 'Withdrawn',
          draft: 'Draft saved',
        }[review.action];
        this.outcomes.update((items) => [...items, { slug: row.slug, message, failed: false }]);
      } catch (error) {
        failed.push(row);
        this.outcomes.update((items) => [
          ...items,
          { slug: row.slug, message: errorMessage(error), failed: true },
        ]);
      }
    }
    if (generation === this.generation && !this.destroy.destroyed)
      await this.load(review.action === 'publish' ? failed : []);
  }
}
