import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  Component,
  DestroyRef,
  OnInit,
  computed,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { inlineErrors } from '@jagveerllc/platform/http';
import type { Subscription } from 'rxjs';
import { END, revisedScene, type Scene } from '../story-editor/story';
import type { DraftSnapshot } from './draft-autosave';
import {
  asDraft,
  originalRange,
  outline,
  passage,
  proposedPoem,
  reviewIssue,
  tasks,
  undoWriting,
  withScene,
  type Action,
  type Range,
  type Reply,
  type Target,
  type WritingEditor,
} from './writing';

interface Offers {
  enabled: boolean;
  provider: string | null;
  notice: string | null;
  disclosure: string | null;
  actions: Action[];
}
interface Review {
  snapshot: DraftSnapshot;
  before: Target;
  range: Range;
  reply: Reply;
}
const stale =
  'Your draft or selection changed. Select the passage again and request a fresh suggestion.';

/** In-memory review only. The editor stays usable during the request. The shared
 * draft receives a conditional write only when the writer chooses Apply. */
@Component({
  selector: 'app-studio-writing',
  templateUrl: './studio-writing.html',
})
export class StudioWriting implements OnInit {
  readonly editor = input.required<WritingEditor>();
  readonly field = input.required<HTMLTextAreaElement>();
  readonly idea = input('');
  readonly closed = output<void>();
  private readonly http = inject(HttpClient);
  private readonly destroy = inject(DestroyRef);
  private connection?: Subscription;
  private generation = 0;
  protected readonly offers = signal<Offers | null>(null);
  protected readonly tasks = tasks;
  protected readonly action = signal<Action>('draft');
  protected readonly brief = signal('');
  protected readonly step = signal('');
  protected readonly problem = signal('');
  protected readonly status = signal('');
  protected readonly review = signal<Review | null>(null);
  protected readonly result = signal('');
  protected readonly scenes = signal<Scene[]>([]);
  protected readonly locked = signal(false);
  protected readonly clearExcerpt = signal(false);
  protected readonly previous = signal('');
  protected readonly includePrevious = signal(false);
  protected readonly undo = signal<{
    before: Target;
    after: Target;
    range: Range;
    release: string;
    releaseId: string | null;
  } | null>(null);
  protected readonly target = computed(() => this.editor().target());
  protected readonly range = signal<Range>({ start: 0, end: 0 });
  protected readonly sending = computed(() => passage(this.target(), this.action(), this.range()));
  protected readonly instruction = computed(
    () => this.brief() + (this.includePrevious() ? '\nPrevious suggestion\n' + this.previous() : '')
  );
  protected readonly actions = computed(() => {
    const target = this.target();
    return (this.offers()?.actions ?? []).filter((action) =>
      target.kind === 'poem'
        ? ['draft', 'rewrite', 'critique', 'breaks', 'excerpt'].includes(action)
        : action === 'scene' ||
          (action === 'outline' && target.scene.next === END && !target.scene.choices.length)
    );
  });
  protected readonly first = computed(
    () => this.action() === 'draft' || this.action() === 'outline'
  );
  protected readonly issue = computed(() => {
    if (!this.actions().includes(this.action())) return 'Choose an available writing task.';
    if (this.first() && !this.instruction().trim()) return 'Describe your idea first.';
    if (this.instruction().length > 2000)
      return 'Keep the brief and any included suggestion within 2,000 characters.';
    if (!this.first() && !this.sending().trim()) return 'Select the text you want to send.';
    if (new TextEncoder().encode(this.sending()).length > 16384)
      return 'Choose up to 16 KiB of text.';
    return '';
  });
  protected readonly change = computed(() => {
    const review = this.review();
    if (!review || review.reply.action === 'critique') return null;
    const { before, range, reply } = review;
    if (before.kind === 'poem')
      return proposedPoem(
        this.clearExcerpt() ? { ...before, excerpt: '' } : before,
        reply.action,
        range,
        this.result()
      );
    if (reply.action === 'scene')
      return withScene(before, revisedScene(before.scene, this.result()));
    return outline(before, this.scenes(), this.locked());
  });
  protected readonly invalid = computed(() => {
    const next = this.change();
    if (!next) return '';
    if (
      this.action() === 'breaks' &&
      this.result().replace(/\s/g, '') !== this.sending().replace(/\s/g, '')
    )
      return 'Only whitespace may change in a line break suggestion.';
    if (this.action() === 'excerpt' && (!this.result() || !this.sending().includes(this.result())))
      return 'Select an exact excerpt within the submitted passage.';
    return reviewIssue(next);
  });

  ngOnInit(): void {
    this.brief.set(this.idea());
    this.select();
    this.destroy.onDestroy(() => this.cancel());
    this.load();
  }

  protected load(): void {
    this.step.set('Checking availability…');
    this.problem.set('');
    this.connection = this.http
      .get<Offers>(this.editor().base() + '/draft/suggestions', inlineErrors())
      .subscribe({
        next: (offers) => {
          this.step.set('');
          this.offers.set(offers);
          const preferred =
            this.target().kind === 'story'
              ? this.field().value
                ? 'scene'
                : 'outline'
              : this.field().value
                ? 'rewrite'
                : 'draft';
          this.action.set(
            this.actions().includes(preferred) ? preferred : (this.actions()[0] ?? 'draft')
          );
        },
        error: () => {
          this.step.set('');
          this.problem.set('Writing assistance is unavailable. Keep editing or check again.');
        },
      });
  }

  resume(): void {
    if (!this.review() && !this.step()) this.select();
  }

  protected select(all = false): void {
    const target = this.target();
    if (target.kind === 'poem') {
      this.range.set(
        all ? { start: 0, end: target.text.length } : originalRange(target.text, this.field())
      );
    }
  }

  private key(): string {
    if (this.destroy.destroyed) return '';
    const target = this.editor().target();
    return target.kind === 'story'
      ? target.scene.id
      : JSON.stringify([this.range(), originalRange(target.text, this.field())]);
  }

  protected cancel(): void {
    this.generation++;
    this.connection?.unsubscribe();
    this.step.set('');
    this.status.set('Stopped. A request already sent may still count toward the limit.');
  }

  protected async ask(): Promise<void> {
    if (this.step() || this.issue()) return;
    const editor = this.editor();
    const action = this.action();
    const before = this.target();
    const range = this.range();
    if (before.kind === 'poem' && action !== 'draft') {
      const current = originalRange(before.text, this.field());
      const all = range.start === 0 && range.end === before.text.length;
      if (!all && (range.start !== current.start || range.end !== current.end)) {
        this.problem.set('Choose Use current selection before sending.');
        return;
      }
    }
    const scope = this.key();
    const generation = ++this.generation;
    const brief = this.instruction();
    this.status.set('');
    this.problem.set('');
    this.review.set(null);
    this.step.set('Saving the shared draft…');
    editor.prepare();
    const snapshot = await editor.draft.flushAndSnapshot(scope);
    if (generation !== this.generation) return;
    if (!snapshot || !editor.draft.isCurrent(snapshot, this.key())) {
      this.step.set('');
      this.problem.set('Save or reconcile the draft and check your selection before sending.');
      return;
    }
    const { revision, releaseRevision, releaseId } = snapshot;
    const requestId = crypto.randomUUID();
    const request = {
      requestId,
      notice: this.offers()?.notice,
      kind: before.kind,
      action,
      brief,
      revision,
      releaseId,
      releaseRevision,
      ...(action === 'scene' && before.kind === 'story'
        ? { sceneId: before.scene.id }
        : before.kind === 'poem' && action !== 'draft'
          ? range
          : {}),
    };
    this.step.set('Waiting for a suggestion…');
    this.connection = this.http
      .post<Reply>(snapshot.base + '/draft/suggestions', request, inlineErrors())
      .subscribe({
        next: (reply) => {
          this.step.set('');
          if (!editor.draft.isCurrent(snapshot, this.key())) {
            this.problem.set(stale);
            return;
          }
          try {
            if (reply.action !== action || reply.requestId !== requestId) throw new Error();
            if (action === 'outline' && before.kind === 'story') {
              this.locked.set(!!before.scene.text.trim());
              outline(before, reply.scenes!, this.locked());
              this.scenes.set(reply.scenes!);
            } else if (typeof reply.text !== 'string' || !reply.text.trim()) throw new Error();
            this.result.set(reply.text ?? '');
            this.review.set({ before, range, snapshot, reply });
            this.status.set('Ready for private review.');
          } catch {
            this.problem.set('The suggestion could not be checked. Try again or keep writing.');
          }
        },
        error: (error: HttpErrorResponse) => {
          this.step.set('');
          this.problem.set(
            error.status === 409
              ? error.error?.code === 'suggestion-notice'
                ? 'The provider or disclosure changed. Reload and review it before sending.'
                : stale
              : error.status === 429
                ? 'The writing limit has been reached. Try again later.'
                : 'No suggestion was returned. Check the request or keep editing. Nothing was applied.'
          );
        },
      });
  }

  protected editScene(index: number, change: Partial<Scene>): void {
    this.scenes.update((scenes) =>
      scenes.map((scene, i) => (i === index ? { ...scene, ...change } : scene))
    );
  }

  protected label(index: number, value: string): void {
    this.editScene(0, {
      choices: this.scenes()[0].choices!.map((choice, i) =>
        index === i ? { ...choice, label: value } : choice
      ),
    });
  }

  protected again(keep = false): void {
    this.previous.set(keep ? this.result() : '');
    this.clearExcerpt.set(false);
    this.includePrevious.set(keep);
    this.problem.set('');
    this.status.set('');
    this.result.set('');
    this.scenes.set([]);
    this.review.set(null);
  }

  protected async apply(): Promise<void> {
    const review = this.review();
    const next = this.change();
    if (!review || !next || this.invalid() || this.step()) return;
    const { before, snapshot, range, reply } = review;
    if (await this.commit(snapshot, next)) {
      this.undo.set({
        before,
        after: next,
        range:
          reply.action === 'draft' && before.kind === 'poem'
            ? { start: 0, end: before.text.length }
            : range,
        release: snapshot.releaseRevision,
        releaseId: snapshot.releaseId,
      });
      this.again();
      if (!this.actions().includes(this.action()) && this.actions().length)
        this.action.set(this.actions()[0]);
      this.status.set('Saved to the shared draft. The live version is unchanged.');
    }
  }

  protected async revert(): Promise<void> {
    const saved = this.undo();
    if (!saved || this.step()) return;
    this.step.set('Checking later edits…');
    const snapshot = await this.editor().draft.flushAndSnapshot(this.key());
    if (this.destroy.destroyed) return;
    this.step.set('');
    const next = undoWriting(this.target(), saved.before, saved.after, saved.range);
    if (
      !snapshot ||
      saved.release !== snapshot.releaseRevision ||
      saved.releaseId !== snapshot.releaseId ||
      !next
    ) {
      this.problem.set(
        'Later edits overlap this change or the version changed. Your work is untouched.'
      );
      return;
    }
    if (await this.commit(snapshot, next)) {
      this.undo.set(null);
      this.status.set('Undone in the shared draft.');
    }
  }

  private async commit(snapshot: DraftSnapshot, next: Target): Promise<boolean> {
    this.step.set('Saving changes…');
    this.problem.set('');
    const editor = this.editor();
    const ok = await editor.draft.accept(
      snapshot,
      () => this.key(),
      (original) => asDraft(original, next),
      () => editor.install(next)
    );
    this.step.set('');
    if (!ok)
      this.problem.set('Could not apply safely. Check the draft status and compare any changes.');
    return ok;
  }
}
