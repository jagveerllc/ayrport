import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  Component,
  DestroyRef,
  computed,
  inject,
  input,
  linkedSignal,
  output,
  signal,
} from '@angular/core';
import { inlineErrors } from '@jagveerllc/platform/http';
import type { Subscription } from 'rxjs';
import type { DraftAutosave, DraftSnapshot } from '../studio/draft-autosave';
import {
  checkProposal,
  display,
  label,
  proposedProject,
  settings,
  sketch,
  type Action,
  type Proposal,
  type Setting,
} from './assist-edits';
import { KitPlay } from './kit-play';
import { problems, type GameProject } from './project';

interface Offer {
  enabled: boolean;
  provider: string;
  disclosure: string;
  notice: string;
  actions: Action[];
}
interface Review {
  snapshot: DraftSnapshot;
  before: GameProject;
  level: string;
  reply: Proposal;
  changes: ReturnType<typeof checkProposal>;
}
const stale = 'The draft or selection changed. Review the settings and ask again.';

@Component({
  selector: 'app-game-assist',
  imports: [KitPlay],
  templateUrl: './game-assist.html',
})
export class GameAssist {
  readonly base = input.required<string>();
  readonly draft = input.required<DraftAutosave>();
  readonly project = input.required<GameProject>();
  readonly detail = input<'high' | 'low'>('high');
  readonly changed = output<{ action: Action; project: GameProject }>();
  private readonly http = inject(HttpClient);
  private readonly destroy = inject(DestroyRef);
  private connection?: Subscription;
  private generation = 0;
  protected readonly label = label;
  protected readonly display = display;
  protected readonly open = signal(false);
  protected readonly offer = signal<Offer | null>(null);
  protected readonly action = signal<Action>('tune');
  protected readonly brief = signal('');
  protected readonly level = linkedSignal<GameProject, string>({
    source: this.project,
    computation: (project, last) =>
      project.levels.find((l) => l.id === last?.value)?.id ?? project.levels[0].id,
  });
  protected readonly fields = computed(() =>
    this.action() === 'tune' ? settings(this.project(), this.level()) : []
  );
  protected readonly omitted = signal(new Set<string>());
  protected readonly sending = computed(() =>
    this.fields().filter((s) => !this.omitted().has(label(s)))
  );
  protected readonly progress = signal('');
  protected readonly saving = signal(false);
  protected readonly message = signal('');
  protected readonly review = signal<Review | null>(null);
  protected readonly excluded = signal(new Set<string>());
  protected readonly playing = signal('');
  private readonly invalid = computed(() => problems(this.project()).length > 0);
  protected readonly ready = computed(() => {
    if (this.draft().state() !== 'saved') return 'Save the shared draft before asking.';
    if (this.invalid()) return 'Resolve the project issues before asking.';
    if (!this.brief().trim()) return 'Describe your idea in the brief.';
    if (this.action() === 'tune' && !this.sending().length) return 'Select at least one setting.';
    return '';
  });
  protected readonly comparison = computed(() => {
    const review = this.review();
    if (!review) return null;
    const { before, level, reply, changes } = review;
    const selected = changes.map((c) => c.next).filter((s) => !this.excluded().has(label(s)));
    const next = proposedProject(before, level, reply, selected);
    const issue =
      (reply.action === 'tune' && !selected.length
        ? 'Select at least one change.'
        : problems(next)[0]) ||
      (!this.saving() && !this.draft().isCurrent(review.snapshot, this.key()) ? stale : '');
    const sides = issue
      ? []
      : [
          { name: 'Before', data: before, id: level },
          { name: 'After', data: next, id: reply.action === 'starter' ? next.levels[0].id : level },
        ].map((side) => ({ ...side, view: sketch(side.data, side.id) }));
    return { next, issue, sides };
  });

  constructor() {
    this.destroy.onDestroy(() => this.cancel());
  }

  protected load() {
    this.open.set(true);
    this.progress.set('Checking availability…');
    this.message.set('');
    this.connection = this.http
      .get<Offer>(this.base() + '/draft/suggestions', inlineErrors())
      .subscribe({
        next: (offer) => {
          this.progress.set('');
          if (
            offer.enabled &&
            offer.disclosure &&
            offer.provider &&
            offer.notice &&
            offer.actions.some((a) => a === 'starter' || a === 'tune')
          ) {
            this.offer.set(offer);
            this.action.set(offer.actions.includes('tune') ? 'tune' : 'starter');
          } else
            this.message.set(
              'Game assistance is off for this title. You can still design and playtest.'
            );
        },
        error: () => {
          this.progress.set('');
          this.message.set('Game assistance is unavailable. Keep editing or check again later.');
        },
      });
  }

  protected cancel() {
    this.generation++;
    this.connection?.unsubscribe();
    this.progress.set('');
    this.open.set(false);
    this.offer.set(null);
    this.reset();
    this.brief.set('');
    this.omitted.set(new Set());
  }

  protected toggle(setting: Setting, reviewing = false) {
    this.playing.set('');
    const hidden = reviewing ? this.excluded : this.omitted;
    const next = new Set(hidden());
    const name = label(setting);
    if (next.has(name)) next.delete(name);
    else next.add(name);
    hidden.set(next);
  }

  private key(): string {
    return this.destroy.destroyed
      ? ''
      : JSON.stringify([this.action(), this.level(), this.sending(), this.brief()]);
  }

  protected async ask() {
    const offer = this.offer();
    const action = this.action();
    if (!offer?.actions.includes(action) || this.progress() || this.ready() || this.review())
      return;
    const before = this.project(),
      level = this.level(),
      fields = this.sending();
    const generation = ++this.generation;
    this.progress.set('Checking draft…');
    this.message.set('');
    const snapshot = await this.draft().flushAndSnapshot(this.key());
    if (generation !== this.generation) return;
    if (!snapshot || !this.draft().isCurrent(snapshot, this.key())) {
      this.progress.set('');
      this.message.set(stale);
      return;
    }
    const { revision, releaseId, releaseRevision } = snapshot;
    const requestId = crypto.randomUUID();
    const body = {
      requestId,
      notice: offer.notice,
      kind: 'game',
      action,
      brief: this.brief(),
      revision,
      releaseId,
      releaseRevision,
      ...(action === 'tune' ? { levelId: level, settings: fields } : {}),
    };
    this.progress.set('Waiting for a suggestion…');
    this.connection = this.http
      .post<Proposal>(snapshot.base + '/draft/suggestions', body, inlineErrors())
      .subscribe({
        next: (reply) => {
          this.progress.set('');
          if (!this.draft().isCurrent(snapshot, this.key())) return this.message.set(stale);
          try {
            const changes = checkProposal(reply, requestId, action, before, fields);
            this.review.set({ snapshot, before, level, reply, changes });
          } catch {
            this.message.set(
              'The suggestion doesn’t match the selected settings. Nothing changed.'
            );
          }
        },
        error: (error: HttpErrorResponse) => {
          this.progress.set('');
          this.message.set(
            error.status === 409
              ? 'The draft or provider changed. Reopen assistance and review the details.'
              : error.status === 429
                ? 'Suggestion limit reached. Try again later.'
                : 'No usable suggestion was returned. You can keep editing.'
          );
        },
      });
  }

  protected reset() {
    this.review.set(null);
    this.playing.set('');
    this.excluded.set(new Set());
    this.message.set('');
  }

  protected async apply() {
    const review = this.review(),
      comparison = this.comparison();
    if (!review || !comparison || comparison.issue || this.saving()) return;
    this.saving.set(true);
    this.playing.set('');
    const action = review.reply.action;
    const ok = await this.draft().accept(
      review.snapshot,
      () => this.key(),
      (original) => ({
        ...original,
        content: comparison.next,
        releaseId: action === 'starter' ? null : original.releaseId,
      }),
      () => this.changed.emit({ action, project: comparison.next })
    );
    this.saving.set(false);
    this.reset();
    this.message.set(ok ? 'Saved to the shared draft. Undo restores all changes together.' : stale);
  }
}
