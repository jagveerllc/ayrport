import { HttpClient } from '@angular/common/http';
import { DestroyRef, computed, effect, inject, signal, untracked } from '@angular/core';
import { inlineErrors, isNotFound, problemCode } from '@jagveerllc/platform/http';
import { AiModelChoice } from '@jagveerllc/platform/shell';
import { Announcer } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import { type FileChange, type OpenFile, madeBy, madeIn, reversed, takeIn } from './change';
import type { ProjectSession } from './project-session';
import { reasonOf } from './reason';

/** From an idea to a plan, from the plan to a first version, or a change to what is there. */
export type AskKind = 'Plan' | 'Make' | 'Change';
export type AskOutcome = 'Kept' | 'Undone';

export interface PlayedScreen {
  screen: 'wide' | 'phone';
  started: boolean;
  end: 'won' | 'lost' | 'completed' | null;
}

/** What somebody asked the AI model for, and what came of it. */
export interface Ask {
  id: string;
  kind: AskKind;
  state: 'Working' | 'Ready' | 'Failed';
  step: 'Writing' | 'Playing' | 'Repairing' | null;
  brief: string;
  model: string;
  /** What the model says about it, or why it failed. */
  note: string | null;
  code: string | null;
  question: { text: string; answers: string[] } | null;
  files: { path: string; added: number; removed: number }[];
  test: { screens: PlayedScreen[]; errors: string[]; repairs: number } | null;
  /** Whether its change is in the draft. Null: no page has taken it over yet. */
  outcome: AskOutcome | null;
  createdAt: string;
  endedAt: string | null;
}

export interface PricedAsk {
  ask: Ask;
  costUsd: number;
}

export interface AskPrice {
  model: string;
  about: number;
  most: number;
}

interface AsksOfDraft {
  enabled: boolean;
  plays: boolean;
  plan: AskPrice[];
  make: AskPrice[];
  change: AskPrice[];
  asks: PricedAsk[];
}

/** A change that can't go into the files, or out of them, because the same lines are different now. */
export interface Clash {
  ask: Ask;
  outcome: AskOutcome;
  files: string[];
}

const NO_ANSWER =
  'It didn’t answer in the test, so it waits for you. Ask for a repair, or look for a loop that never ends.';
const LOOK_AGAIN_MS = 2000;
const LOOK_LATER_MS = 6000;

/**
 * What people ask the AI model for a draft. The model works on the server, on the draft as it was saved. This page takes
 * its change into the files as they are by then, saves them, and only then says that it is done. So nothing that somebody
 * writes meanwhile is lost, and a change that came while no page was open waits for the next one.
 */
export class Asks {
  private readonly http = inject(HttpClient);
  private readonly models = inject(AiModelChoice);
  private readonly announcer = inject(Announcer);
  private readonly teardown = inject(DestroyRef);
  private readonly url: string;

  /** What is written in the box, and the lines that it is about. */
  readonly brief = signal('');
  readonly open = signal<OpenFile | null>(null);

  private readonly offer = signal<AsksOfDraft | null>(null);
  /** The oldest first. */
  readonly all = signal<readonly PricedAsk[]>([]);
  readonly loaded = computed(() => this.offer() !== null);
  /** The model helps with this title. */
  readonly enabled = computed(() => this.offer()?.enabled === true);
  /** Results are played before anybody gets them. Otherwise they are only checked as files. */
  readonly plays = computed(() => this.offer()?.plays === true);
  readonly running = computed(() => {
    const last = this.all().at(-1)?.ask;
    return last?.state === 'Working' ? last : null;
  });
  /** A request is on its way, or a change on its way into or out of the files. */
  readonly moving = signal(false);
  readonly clash = signal<Clash | null>(null);
  readonly problem = signal('');
  readonly busy = computed(
    () => this.moving() || !!this.running() || !!this.due() || !!this.clash()
  );

  /** A result that has to go into the files as soon as they are free. */
  private readonly due = signal<Ask | null>(null);
  private readonly changes = new Map<string, readonly FileChange[]>();
  /** The one that this page began. Another page has a moment to take its own over first. */
  private own = '';
  private timer?: ReturnType<typeof setTimeout>;
  private reading: Promise<void> | null = null;

  constructor(private readonly session: ProjectSession) {
    this.url = session.base + '/draft/asks';
    this.teardown.onDestroy(() => clearTimeout(this.timer));
    effect(() => {
      const due = this.due();
      if (!due || session.locked() || this.moving() || !session.project()) return;
      untracked(() => {
        this.due.set(null);
        void this.move(due, 'Kept');
      });
    });
  }

  /** What the model does right now. */
  doing({ kind, step }: Ask): string {
    if (step === 'Repairing') return 'Repairing what the test found…';
    if (step === 'Playing')
      return this.plays() ? 'Playing it on a wide screen and on a phone…' : 'Checking the files…';
    return kind === 'Plan' ? 'Planning…' : 'Writing…';
  }

  private get over() {
    return this.teardown.destroyed || this.session.expired();
  }

  /** What it costs with the chosen model. */
  price(kind: AskKind): AskPrice | null {
    const offer = this.offer();
    const prices = offer?.[kind === 'Plan' ? 'plan' : kind === 'Make' ? 'make' : 'change'];
    return prices?.find(({ model }) => model === this.models.selected()) ?? prices?.[0] ?? null;
  }

  /** Reads what was asked before, once. */
  load(): Promise<void> {
    return (this.reading ??= this.read().catch((error: unknown) => {
      this.reading = null;
      this.problem.set(reasonOf(error));
    }));
  }

  private async read() {
    const offer = await firstValueFrom(this.http.get<AsksOfDraft>(this.url, inlineErrors()));
    if (this.over) return;
    this.offer.set(offer);
    this.all.set(offer.asks);
    const last = offer.asks.at(-1)?.ask;
    if (last?.state === 'Working') this.look(last.id);
    else if (last && waits(last)) this.due.set(last);
  }

  /** The first request for a title that was just made of an idea. The box keeps it when it can't begin. */
  async begin(idea: string): Promise<void> {
    this.brief.set(idea);
    await this.load();
    if (this.enabled()) await this.send('Plan');
  }

  /** Asks for what is written in the box. */
  async send(kind: AskKind): Promise<void> {
    if (!(await this.start(kind, this.brief().trim(), this.open()))) return;
    this.brief.set('');
    this.open.set(null);
  }

  /** Sends what the files are now. False: it didn't begin, and `problem` or the draft's own notice says why. */
  async start(kind: AskKind, brief = '', open: OpenFile | null = null): Promise<boolean> {
    if (this.busy() || this.session.locked()) return false;
    this.moving.set(true);
    this.problem.set('');
    try {
      const snapshot = await this.session.draft.flushAndSnapshot();
      if (!snapshot) {
        if (this.session.draft.state() === 'saving')
          this.problem.set('The files are still being saved. Try again in a moment.');
        return false;
      }
      const { revision, releaseRevision } = snapshot;
      const model = this.models.requested();
      const ask = await firstValueFrom(
        this.http.post<Ask>(
          this.url,
          { kind, brief, revision, releaseRevision, model, open },
          inlineErrors()
        )
      ).catch((error: unknown) => {
        if (problemCode(error) === 'draft-conflict') this.session.draft.conflictAt(snapshot);
        throw error;
      });
      if (this.over) return true;
      this.own = ask.id;
      this.put({ ask, costUsd: 0 });
      this.look(ask.id);
      return true;
    } catch (error) {
      if (!this.over) this.problem.set(reasonOf(error));
      return false;
    } finally {
      this.moving.set(false);
    }
  }

  /** Looks how far it is, until it has ended. */
  private look(id: string, wait = LOOK_AGAIN_MS, seen = false) {
    clearTimeout(this.timer);
    this.timer = setTimeout(async () => {
      if (this.over) return;
      try {
        const found = await firstValueFrom(
          this.http.get<PricedAsk & { changes: FileChange[] }>(`${this.url}/${id}`, inlineErrors())
        );
        if (this.over) return;
        const { ask, costUsd, changes } = found;
        if (ask.state === 'Working') {
          this.put({ ask, costUsd });
          return this.look(id);
        }
        if (waits(ask) && this.own !== id && !seen) return this.look(id, LOOK_AGAIN_MS, true);
        this.changes.set(id, changes);
        this.put({ ask, costUsd });
        // For another try, unless they are writing something else already.
        if (ask.state === 'Failed' && this.own === id && !this.brief()) this.brief.set(ask.brief);
        if (waits(ask)) this.due.set(ask);
        else this.refresh();
      } catch (error) {
        if (this.over) return;
        if (!isNotFound(error)) return this.look(id, LOOK_LATER_MS, seen);
        this.all.update((all) => all.filter(({ ask }) => ask.id !== id));
      }
    }, wait);
  }

  private put(priced: PricedAsk) {
    const all = this.all();
    const at = all.findIndex(({ ask }) => ask.id === priced.ask.id);
    const { state, step, note } = priced.ask;
    if (state !== all[at]?.ask.state || step !== all[at]?.ask.step)
      this.announcer.announce(state === 'Working' ? this.doing(priced.ask) : (note ?? ''));
    this.all.set(at < 0 ? [...all, priced] : all.map((one, i) => (i === at ? priced : one)));
  }

  /** The files have another size now, so another request has another price. Without an answer the old one stays. */
  private refresh() {
    void firstValueFrom(this.http.get<AsksOfDraft>(this.url, inlineErrors())).then(
      (offer) => {
        if (!this.over && !this.running()) this.offer.set(offer);
      },
      () => undefined
    );
  }

  async stop(): Promise<void> {
    const running = this.running();
    if (!running) return;
    try {
      await firstValueFrom(this.http.delete(`${this.url}/${running.id}`, inlineErrors()));
      if (!this.over) this.look(running.id, 0);
    } catch (error) {
      if (!this.over) this.problem.set(reasonOf(error));
    }
  }

  /** The texts before and after, for as long as the page is open. */
  async changesOf(id: string): Promise<readonly FileChange[]> {
    const known = this.changes.get(id);
    if (known) return known;
    const { changes } = await firstValueFrom(
      this.http.get<{ changes: FileChange[] }>(`${this.url}/${id}`, inlineErrors())
    );
    this.changes.set(id, changes);
    return changes;
  }

  /** Takes its change out of the files, and leaves what somebody has written since. */
  undo = (ask: Ask) => this.move(ask, 'Undone');
  /** Puts it in again. */
  bringBack = (ask: Ask) => this.move(ask, 'Kept');

  /** The person has decided about the files that clash: they become what the change says, or everything stays. */
  async decide(whole: boolean): Promise<void> {
    const clash = this.clash();
    if (!clash) return;
    this.clash.set(null);
    if (whole) return this.move(clash.ask, clash.outcome, clash.files);
    // A result that nobody takes is one that was undone: no page offers it again by itself.
    if (clash.outcome === 'Kept' && clash.ask.outcome === null) await this.move(clash.ask, null);
  }

  /**
   * Who made a file of a request, once its change is in the draft or out of it. While another change of the model is in it, it
   * stays the model's. Without any, it is what it was before the first one.
   */
  private async whoMade(path: string, ask: Ask, outcome: AskOutcome): Promise<string> {
    const now = madeBy(this.session.project(), path);
    const own = madeIn(await this.changesOf(ask.id), path);
    if (outcome === 'Kept' && own) return own.after;
    const others = this.all()
      .map((one) => one.ask)
      .filter((one) => one.id !== ask.id && one.outcome && one.files.some((f) => f.path === path));
    const settled =
      outcome === 'Kept'
        ? now || !ask.outcome
        : !now || others.some((one) => one.outcome === 'Kept');
    if (settled) return now;
    const [first] = [ask, ...others].sort((a, b) => (a.createdAt < b.createdAt ? -1 : 1));
    const said = madeIn(await this.changesOf(first.id), path);
    return (outcome === 'Kept' ? said?.after : said?.before) ?? now;
  }

  /** One that the test got no answer from doesn't start by itself here: a loop without end can stop this page. */
  private trust({ test }: Ask) {
    const { preview } = this.session;
    if (test?.screens.some(({ started }) => !started)) preview.hold(NO_ANSWER);
    else if (test?.screens.length) preview.held.set('');
  }

  /** @param outcome Null: the files stay as they are, and the change counts as undone. */
  private async move(ask: Ask, outcome: AskOutcome | null, whole: readonly string[] = []) {
    if (this.moving()) return;
    const { session } = this;
    this.moving.set(true);
    this.problem.set('');
    try {
      if (outcome) {
        const changes = await this.changesOf(ask.id);
        const made = new Map<string, string>();
        for (const { path } of changes) made.set(path, await this.whoMade(path, ask, outcome));
        const project = session.project();
        if (this.over || !project) return;
        const { project: next, clashes } = takeIn(
          project,
          outcome === 'Kept' ? changes : reversed(changes),
          whole,
          made
        );
        if (clashes.length) return this.clash.set({ ask, outcome, files: clashes });
        if (outcome === 'Kept') this.trust(ask);
        if (next !== project) session.edit({ project: next });
        await session.draft.flush();
        // Its notice says what is wrong. The change is in the files, and another page would find it there.
        if (['failed', 'conflict'].includes(session.draft.state())) return;
      }
      const decided = outcome ?? 'Undone';
      await firstValueFrom(
        this.http.put(`${this.url}/${ask.id}/outcome`, { outcome: decided }, inlineErrors())
      );
      if (this.over) return;
      const known = this.all().find((one) => one.ask.id === ask.id);
      if (known) this.put({ ...known, ask: { ...known.ask, outcome: decided } });
      this.refresh();
    } catch (error) {
      if (!this.over) this.problem.set(reasonOf(error));
    } finally {
      this.moving.set(false);
    }
  }
}

/** Its change is ready, and in no draft yet. */
const waits = (ask: Ask) => ask.state === 'Ready' && ask.outcome === null && ask.files.length > 0;

/** An amount as people say it: “2¢”, “$1.20”. */
export function money(usd: number): string {
  if (usd <= 0) return '';
  if (usd < 0.01) return 'less than 1¢';
  return usd < 0.995 ? `${Math.round(usd * 100)}¢` : `$${usd.toFixed(2)}`;
}
/** For a button: “, about 2¢”. Nothing where an installation asks no money. */
export const about = (price: AskPrice | null | undefined): string => {
  const amount = money(price?.about ?? 0);
  return !amount ? '' : amount.startsWith('less') ? `, ${amount}` : `, about ${amount}`;
};
