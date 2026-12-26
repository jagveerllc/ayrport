import { NgTemplateOutlet } from '@angular/common';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  Component,
  ElementRef,
  Pipe,
  type PipeTransform,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute } from '@angular/router';
import { type Observable, firstValueFrom } from 'rxjs';
import { AuthService } from '@jagveerllc/platform/auth';
import { CommentBox, CommentRow, type CommentView } from '@jagveerllc/platform/comments';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { type ProfileSummary, profileName } from '@jagveerllc/platform/profiles';
import { ConfirmService } from '@jagveerllc/platform/ui';
import { aboutOwnProfile } from '@/core/own-profile';
import { onReturn } from '@/core/page-history';
import { likesOf } from '../games/game-card';

interface Comment extends CommentView {
  rootId: string | null;
  replyToId: string | null;
  /** Null when the comment is gone, or its author isn't someone this person sees. */
  replyTo: ProfileSummary | null;
  spoiler?: boolean;
  /** `hidden` is the publisher's doing. `CommentView.hidden` is a moderator's. */
  state: 'visible' | 'hidden' | 'withdrawn' | 'removed';
  replyCount: number;
  likes: number;
  liked: boolean | null;
}

type ReplyTarget = Pick<Comment, 'id' | 'rootId' | 'author'> & { unavailable?: boolean };

interface CommentPage {
  items: Comment[];
  nextCursor: string | null;
  comments: number;
  enabled: boolean;
  canManage: boolean;
}

/** A spoiler without its text, until the person opens it. */
@Pipe({ name: 'covered' })
export class CoveredPipe implements PipeTransform {
  transform(comment: Comment, revealed: ReadonlySet<string>): Comment {
    return comment.spoiler && !revealed.has(comment.id) ? { ...comment, text: null } : comment;
  }
}

function append(older: Comment[], page: Comment[]): Comment[] {
  const ids = new Set(older.map((item) => item.id));
  return [...older, ...page.filter((item) => !ids.has(item.id))];
}

/** Gamelets and story excerpts share their parent publication's discussion. */
@Component({
  selector: 'app-discussion',
  imports: [FormsModule, NgTemplateOutlet, CommentBox, CommentRow, CoveredPipe],
  templateUrl: './discussion.html',
  styleUrl: './discussion.css',
})
export class DiscussionComponent {
  readonly gameId = input.required<string>();
  readonly gameTitle = input.required<string>();
  readonly story = input(false);
  readonly management = input(false);
  readonly countChange = output<number>();
  protected readonly auth = inject(AuthService);
  private readonly http = inject(HttpClient);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly confirm = inject(ConfirmService);
  private readonly composer = viewChild(CommentBox);
  private readonly heading = viewChild<ElementRef<HTMLElement>>('heading');
  protected readonly page = signal<CommentPage | null>(null);
  protected readonly threads = signal<Record<string, CommentPage>>({});
  protected readonly target = signal<ReplyTarget | null>(null);
  protected readonly pending = signal('');
  protected readonly error = signal('');
  protected readonly notice = signal('');
  protected readonly unavailable = signal(false);
  protected readonly draft = signal('');
  protected readonly spoiler = signal(false);
  protected readonly revealed = signal(new Set<string>());
  /** Short, and the same for everyone: the handle, when the title shows it. */
  protected readonly mention = (to: ProfileSummary) =>
    to.handle ? `@${to.handle}` : profileName(to);
  /** The box's words while it answers somebody. */
  protected readonly words = computed(() =>
    this.target()
      ? {
          label: $localize`Reply`,
          placeholder: $localize`Write a reply…`,
          button: $localize`Post reply`,
        }
      : undefined
  );
  private epoch = 0;
  private retry?: {
    text: string;
    replyToId: string | null;
    clientRequestId: string;
    spoiler?: boolean;
  };

  constructor() {
    // A notification opens a title at its comments, which come after the page itself.
    const wanted = inject(ActivatedRoute, { optional: true })?.snapshot.fragment === 'comments';
    const arrived = effect(() => {
      if (!this.page()) return;
      arrived.destroy();
      if (wanted) this.host.nativeElement.scrollIntoView();
    });
    onReturn(() => void this.catchUp());
    effect((onCleanup) => {
      this.gameId();
      this.auth.userId();
      onCleanup(() => ++this.epoch);
      untracked(() => {
        this.pending.set('');
        this.page.set(null);
        this.threads.set({});
        this.unavailable.set(false);
        this.clearComposer();
        this.revealed.set(new Set());
        void this.load();
      });
    });
  }

  private get base() {
    return '/api/games/' + encodeURIComponent(this.gameId()) + '/comments';
  }

  protected repliesLabel(count: number): string {
    return count === 1 ? $localize`Show 1 reply` : $localize`Show ${count}:count: replies`;
  }

  protected likeLabel({ liked, likes }: Comment): string {
    return liked
      ? $localize`Unlike comment, ${likesOf(likes)}:likes:`
      : $localize`Like comment, ${likesOf(likes)}:likes:`;
  }

  protected login(): void {
    void this.auth.login();
  }

  // A refresh or moderation change must never turn a draft reply into a public root post.
  // A paginated list may not contain the target yet. Keep its ID until it is known to be gone.
  private reconcileTarget(page: CommentPage, rootId: string | null = null): void {
    const to = this.target();
    if (!to || !page.enabled) return;
    if (to.rootId === rootId) {
      const row = page.items.find((item) => item.id === to.id);
      if (row?.state === 'visible') this.target.set(row);
      else if (row || !page.nextCursor) this.target.set({ ...to, unavailable: true });
    } else if (!rootId && !page.nextCursor && !page.items.some((item) => item.id === to.rootId)) {
      this.target.set({ ...to, unavailable: true });
    }
  }

  private update(page: CommentPage): void {
    this.reconcileTarget(page);
    this.page.set(page);
    this.countChange.emit(page.comments);
  }

  /** Serialize mutations and ignore responses for a previous game or account. */
  private async run(
    name: string,
    perform: (current: () => boolean) => Promise<void>
  ): Promise<void> {
    if (this.pending()) return;
    this.error.set('');
    this.notice.set('');
    this.pending.set(name);
    const epoch = this.epoch;
    const current = () => epoch === this.epoch;
    try {
      await perform(current);
    } catch (error) {
      if (!current()) return;
      const status = error instanceof HttpErrorResponse ? error.status : 0;
      const to = this.target();
      if (status === 404 && to && (name === 'post' || name === to.rootId)) {
        this.target.set({ ...to, unavailable: true });
        return;
      }
      if (name === 'refresh' && status === 404) {
        this.page.set(null);
        this.unavailable.set(true);
        this.threads.set({});
        return;
      }
      if (aboutOwnProfile(error)) return this.error.set(errorMessage(error));
      this.error.set(
        status === 429
          ? $localize`Please wait a moment before trying again.`
          : status === 401
            ? $localize`Sign in again to continue.`
            : status === 403
              ? $localize`You no longer have permission to do that.`
              : status === 409 || status === 404
                ? $localize`The discussion has changed. Refresh it before trying again.`
                : status === 400
                  ? $localize`Check the text and try again.`
                  : $localize`Could not reach the discussion. Please try again.`
      );
    } finally {
      if (current()) this.pending.set('');
    }
  }

  private read(rootId?: string, cursor?: string | null) {
    const path = rootId ? '/' + encodeURIComponent(rootId) + '/replies' : '';
    return firstValueFrom(
      this.http.get<CommentPage>(this.base + path, {
        ...inlineErrors(),
        params: cursor ? { cursor } : {},
      })
    );
  }

  protected async load(more = false): Promise<void> {
    const epoch = this.epoch;
    let openThread: string | null = null;
    await this.run(more ? 'more' : 'refresh', async (current) => {
      const previous = more ? this.page() : null;
      const page = await this.read(undefined, previous?.nextCursor);
      if (!current()) return;
      this.unavailable.set(false);
      if (!previous || !page.enabled) {
        this.threads.set({});
      }
      this.update(
        previous && page.enabled ? { ...page, items: append(previous.items, page.items) } : page
      );
      const root = this.target()?.rootId;
      if (!previous && root && page.enabled && page.items.some((item) => item.id === root)) {
        openThread = root;
      }
    });
    if (openThread && epoch === this.epoch) await this.replies(openThread);
  }

  /** Shows what was said while the title was played. A discussion that hasn't changed stays as it was left. */
  private async catchUp(): Promise<void> {
    const epoch = this.epoch;
    const page = await this.read().catch(() => null);
    if (!page || epoch !== this.epoch || this.pending() || page.comments === this.page()?.comments)
      return;
    this.threads.set({});
    this.update(page);
  }

  private updateThread(id: string, page: CommentPage): void {
    if (!page.enabled) {
      this.threads.set({});
      this.update(page);
      return;
    }
    this.reconcileTarget(page, id);
    this.threads.update((all) => ({ ...all, [id]: page }));
  }

  protected replies(id: string, more = false): Promise<void> {
    return this.run(id, async (current) => {
      const previous = more ? this.threads()[id] : undefined;
      const page = await this.read(id, previous?.nextCursor);
      if (!current()) return;
      this.updateThread(id, { ...page, items: append(previous?.items ?? [], page.items) });
    });
  }

  protected collapse(id: string): void {
    this.threads.update((all) => {
      const remaining = { ...all };
      delete remaining[id];
      return remaining;
    });
  }

  protected toggleSpoiler(id: string): void {
    this.revealed.update((previous) => {
      const next = new Set(previous);
      if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });
  }

  protected reply(to: Comment): void {
    if (!this.auth.isAuthenticated()) return this.login();
    this.target.set(to);
    if (to.spoiler) this.spoiler.set(true);
    this.composer()?.focus();
  }

  protected cancelReply(): void {
    this.target.set(null);
    this.composer()?.focus();
  }

  private clearComposer(): void {
    this.target.set(null);
    this.draft.set('');
    this.spoiler.set(false);
    this.retry = undefined;
  }

  protected async post(text: string): Promise<void> {
    if (!this.page()?.enabled || this.pending() || this.target()?.unavailable) return;
    const replyToId = this.target()?.id ?? null;
    // If an acknowledgement was lost, the same attempt ID recovers the original post.
    const spoiler = this.spoiler();
    if (
      text !== this.retry?.text ||
      replyToId !== this.retry.replyToId ||
      spoiler !== !!this.retry.spoiler
    ) {
      this.retry = {
        text,
        replyToId,
        clientRequestId: crypto.randomUUID(),
        ...(spoiler && { spoiler }),
      };
    }
    const attempt = this.retry;
    let openThread: string | null = null;
    const epoch = this.epoch;
    await this.run('post', async (current) => {
      const added = await firstValueFrom(
        this.http.post<Comment>(this.base, attempt, inlineErrors())
      );
      if (!current()) return;
      const page = this.page()!;
      const root = added.rootId;
      const thread = root ? this.threads()[root] : null;
      const seen = (thread?.items ?? page.items).some((item) => item.id === added.id);
      if (!seen) {
        const items = root
          ? page.items.map((item) =>
              item.id === root ? { ...item, replyCount: item.replyCount + 1 } : item
            )
          : [added, ...page.items];
        this.update({ ...page, items, comments: page.comments + 1 });
        if (root && thread && !thread.nextCursor) {
          this.threads.update((all) => ({
            ...all,
            [root]: { ...thread, items: [...thread.items, added] },
          }));
        } else if (root && !thread) {
          openThread = root;
        }
      }
      this.clearComposer();
      this.notice.set(root ? $localize`Reply posted.` : $localize`Comment posted.`);
    });
    if (openThread && epoch === this.epoch) {
      await this.replies(openThread);
      if (epoch === this.epoch && !this.error()) this.notice.set($localize`Reply posted.`);
    }
  }

  protected async like(row: Comment): Promise<void> {
    if (!this.auth.isAuthenticated()) return this.login();
    const url = this.base + '/' + encodeURIComponent(row.id) + '/like';
    await this.run(row.id, async (current) => {
      const result = await firstValueFrom(
        this.http.request<{ liked: boolean; likes: number }>(
          row.liked ? 'DELETE' : 'PUT',
          url,
          inlineErrors()
        )
      );
      if (!current()) return;
      const revise = (item: Comment) => (item.id === row.id ? { ...item, ...result } : item);
      const root = row.rootId;
      if (root) {
        const thread = this.threads()[root];
        if (thread)
          this.threads.update((all) => ({
            ...all,
            [root]: { ...thread, items: thread.items.map(revise) },
          }));
      } else {
        this.page.update((page) => page && { ...page, items: page.items.map(revise) });
      }
    });
  }

  protected async hide(row: Comment, hidden: boolean): Promise<void> {
    const sure = await this.confirm.ask(
      hidden
        ? {
            title: $localize`Hide this comment?`,
            message: $localize`Nobody can read it any more. You can restore it.`,
            confirmLabel: $localize`Hide comment`,
          }
        : {
            title: $localize`Restore this comment?`,
            message: $localize`Everyone who can open this page can read it again.`,
            confirmLabel: $localize`Restore comment`,
            destructive: false,
          }
    );
    if (sure)
      await this.change(row, (url) =>
        this.http.put(url + '/visibility', { hidden }, inlineErrors())
      );
  }

  protected remove(row: Comment): Promise<void> {
    return this.change(row, (url) => this.http.delete(url, inlineErrors()));
  }

  /** Changes a comment and reads the discussion again, with the thread it is in. */
  private async change(
    { id, rootId }: Comment,
    send: (url: string) => Observable<unknown>
  ): Promise<void> {
    await this.run(id, async (current) => {
      await firstValueFrom(send(this.base + '/' + encodeURIComponent(id)));
      if (!current()) return;
      const page = await this.read();
      const inThread = rootId && page.items.some((item) => item.id === rootId);
      const thread = inThread ? await this.read(rootId) : null;
      if (!current()) return;
      this.threads.set({});
      this.update(page);
      if (thread) this.updateThread(rootId!, thread);
      // The button that was pressed is gone.
      this.heading()?.nativeElement.focus();
    });
  }

  protected async setEnabled(enabled: boolean): Promise<void> {
    await this.run('settings', async (current) => {
      await firstValueFrom(this.http.put(this.base + '/settings', { enabled }, inlineErrors()));
      if (!current()) return;
      this.clearComposer();
      this.threads.set({});
      this.page.set(null);
      const page = await this.read();
      if (current()) this.update(page);
    });
  }
}
