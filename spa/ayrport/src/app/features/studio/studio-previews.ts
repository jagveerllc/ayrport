import { HttpClient } from '@angular/common/http';
import {
  Component,
  DestroyRef,
  OnInit,
  computed,
  inject,
  input,
  signal,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { Observable, finalize } from 'rxjs';
import { ToastService, Dialog } from '@jagveerllc/platform/ui';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import type { PreviewState } from '@/features/explore/card-frame';
import { PreviewFrameComponent } from '@/features/explore/preview-frame';
import { ConfirmDialogComponent } from '@jagveerllc/platform/ui';
import type { StudioAchievement } from './studio-achievements';
import {
  StudioPreviewFormComponent,
  type PreviewDeclaration,
  type PreviewDetails,
} from './studio-preview-form';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';

interface Revision extends PreviewDetails {
  id: string;
  available: boolean;
  createdAt: string;
}
interface Preview {
  id: string;
  workId: string;
  slug: string;
  stateToken: string;
  activeRevisionId: string | null;
  revisions: Revision[];
}
interface PreviewList {
  limit: number;
  releaseId: string | null;
  declarations: PreviewDeclaration[];
  items: Preview[];
}
interface Selection {
  preview: Preview;
  revision: Revision;
}
type Action = 'publish' | 'disable' | 'delete';

@Component({
  selector: 'app-studio-previews',
  imports: [
    RegionDatePipe,
    FormsModule,
    RouterLink,
    ConfirmDialogComponent,
    Dialog,
    PreviewFrameComponent,
    StudioPreviewFormComponent,
  ],
  templateUrl: './studio-previews.html',
})
export class StudioPreviewsComponent implements OnInit {
  readonly base = input.required<string>();
  readonly canEdit = input.required<boolean>();
  readonly hasBuild = input.required<boolean>();
  readonly isPublic = input.required<boolean>();
  readonly achievements = input.required<StudioAchievement[]>();

  private readonly http = inject(HttpClient);
  private readonly destroy = inject(DestroyRef);
  private readonly toast = inject(ToastService);
  private readonly form = viewChild(StudioPreviewFormComponent);
  private readonly frame = viewChild(PreviewFrameComponent);
  private readonly url = computed(() => this.base() + '/previews');
  protected readonly list = signal<PreviewList | null>(null);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly editing = signal<Selection | 'new' | null>(null);
  protected readonly confirmation = signal<
    (Selection & { action: Action; title: string; message: string; label: string }) | null
  >(null);
  protected readonly preview = signal<Selection | null>(null);
  protected readonly paused = signal(false);
  protected readonly muted = signal(true);
  protected readonly status = signal<PreviewState>('loading');
  protected readonly declarations = computed(() => this.list()?.declarations ?? []);
  protected readonly unused = computed(() =>
    this.declarations().filter((row) => !this.list()?.items.some((slot) => slot.slug === row.slug))
  );
  protected readonly canRevise = computed(() =>
    this.declarations().some((row) => row.slug === this.selected()?.preview.slug)
  );
  protected readonly available = computed(() => this.selected()?.revision.available === true);
  protected readonly canPreview = computed(
    () => this.canEdit() && this.hasBuild() && this.available()
  );
  protected readonly canPublish = computed(() => this.canPreview() && this.isPublic());

  private readonly previewId = signal('');
  private readonly revisionId = signal('');
  protected readonly selected = computed((): Selection | null => {
    const items = this.list()?.items;
    const preview = items?.find((g) => g.id === this.previewId()) ?? items?.[0];
    if (!preview) return null;
    const revision =
      preview.revisions.find((r) => r.id === this.revisionId()) ?? preview.revisions[0];
    return { preview, revision };
  });
  protected readonly active = computed(() => {
    const item = this.selected()?.preview;
    return item?.revisions.find((r) => r.id === item.activeRevisionId);
  });

  hasEdits(): boolean {
    return !!this.form()?.hasEdits();
  }

  ngOnInit(): void {
    this.load();
  }

  protected load(): void {
    if (this.busy() || this.editing()) return;
    this.request(this.http.get<PreviewList>(this.url(), inlineErrors()), (result) => {
      this.list.set(result);
    });
  }

  protected select(previewId: string, revisionId = ''): void {
    this.previewId.set(previewId);
    this.revisionId.set(revisionId);
    this.error.set('');
  }

  protected edit(target: Selection | 'new' | null): void {
    if (this.busy()) return;
    this.error.set('');
    this.editing.set(target);
  }

  protected saveDraft(slug: string): void {
    const target = this.editing();
    const list = this.list();
    if (!this.canEdit() || !list?.releaseId || !target || this.busy()) return;
    const item = target === 'new' ? null : target.preview;
    if (!item && list.items.length >= list.limit) return;
    if (item && item.slug !== slug) return;
    if (!(item ? this.declarations() : this.unused()).some((row) => row.slug === slug)) return;
    const content = { entry: 'project', releaseId: list.releaseId };
    const url = item ? this.path(item) + '/revisions' : this.url();
    const body = item ? { ...content, stateToken: item.stateToken } : { ...content, slug };
    this.request(this.http.post<Preview>(url, body, inlineErrors()), (saved) => {
      this.editing.set(null);
      this.replace(saved);
      this.select(saved.id);
      this.toast.success(
        saved.revisions[0].id === saved.activeRevisionId
          ? 'This revision is already live.'
          : 'Private draft saved.'
      );
    });
  }

  protected ask(action: Action, selection: Selection): void {
    const { preview, revision } = selection;
    const name = '“' + revision.title + '”';
    const copy = {
      publish: {
        title: 'Publish this revision?',
        label: 'Publish revision',
        message:
          name +
          ' will be playable in Explore and on the public title page.' +
          (preview.activeRevisionId ? ' This replaces the current revision immediately.' : ''),
      },
      disable: {
        title: 'Disable this preview?',
        label: 'Disable preview',
        message:
          'Players will lose access to “' +
          this.active()?.title +
          '”. To publish again, choose a project revision that matches the current version of the title.',
      },
      delete: {
        title: 'Delete this preview?',
        label: 'Delete preview',
        message:
          'This permanently removes all revisions of ' +
          preview.slug +
          ' and frees one slot. The slug stays reserved.',
      },
    };
    this.confirmation.set({ ...selection, action, ...copy[action] });
  }

  protected confirm(): void {
    const pending = this.confirmation();
    if (!pending || this.busy()) return;
    const { action, preview, revision } = pending;
    if (!this.canEdit() || (action === 'publish' && !this.canPublish())) {
      this.confirmation.set(null);
      this.error.set('Check publication and workspace access before continuing.');
      return;
    }
    const url = this.path(preview);
    const stateToken = preview.stateToken;
    if (action === 'delete') {
      this.request(this.http.delete(url, { ...inlineErrors(), params: { stateToken } }), () => {
        this.list.update(
          (list) =>
            list && {
              ...list,
              items: list.items.filter((g) => g.id !== preview.id),
              declarations: list.declarations.filter((row) => row.slug !== preview.slug),
            }
        );
        this.select('');
        this.toast.success('Gamelet deleted. Its slot is available.');
      });
      return;
    }
    const body = { stateToken, revisionId: action === 'publish' ? revision.id : null };
    this.request(this.http.put<Preview>(url + '/publication', body, inlineErrors()), (saved) => {
      this.replace(saved);
      this.toast.success(action === 'publish' ? 'Gamelet published.' : 'Gamelet disabled.');
    });
  }

  private path(item: Preview): string {
    return this.url() + '/' + encodeURIComponent(item.id);
  }

  private replace(saved: Preview): void {
    this.list.update((list) => {
      if (!list) return null;
      const items = list.items.slice();
      const index = items.findIndex((g) => g.id === saved.id);
      items[index === -1 ? items.length : index] = saved;
      return { ...list, items };
    });
  }

  private request<T>(source: Observable<T>, accept: (result: T) => void): void {
    this.busy.set(true);
    this.error.set('');
    source
      .pipe(
        takeUntilDestroyed(this.destroy),
        finalize(() => {
          this.busy.set(false);
          this.confirmation.set(null);
        })
      )
      .subscribe({ next: accept, error: (error) => this.error.set(errorMessage(error)) });
  }

  protected startPreview(selection: Selection): void {
    if (!this.canPreview()) return;
    this.paused.set(false);
    this.muted.set(true);
    this.status.set('loading');
    this.preview.set(selection);
  }

  protected togglePause(): void {
    this.paused.update((paused) => !paused);
    if (!this.paused()) this.frame()?.focus();
  }
}
