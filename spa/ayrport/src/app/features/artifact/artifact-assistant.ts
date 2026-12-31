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
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { inlineErrors, problemCode } from '@jagveerllc/platform/http';
import { firstValueFrom, Subject, takeUntil } from 'rxjs';
import type { DraftSnapshot } from '../studio/draft-autosave';
import { excerpt, review, shareable, type Proposal, type Scope } from './assistant-scope';
import type { ArtifactProject } from './project';
import type { ProjectSession } from './project-session';

interface Settings {
  enabled: boolean;
  provider: string;
  notice: string;
  disclosure: string;
  maximumMicros: number;
  maximumFiles: number;
  maximumCharacters: number;
}

const stale =
  'Your draft or its version history changed. Review the current files and make a new request.';

@Component({
  selector: 'app-artifact-assistant',
  templateUrl: './artifact-assistant.html',
})
export class ArtifactAssistant {
  readonly session = input.required<ProjectSession>();
  readonly disabled = input(false);
  readonly applying = output<boolean>();
  readonly test = output<void>();
  readonly back = output<void>();
  private readonly http = inject(HttpClient);
  private readonly destroy = inject(DestroyRef);
  private readonly url = computed(() => this.session().base + '/draft/assistant');
  protected readonly settings = signal<Settings | null>(null);
  protected readonly loading = signal(false);
  protected readonly message = signal('');
  protected readonly problem = signal('');
  protected readonly request = signal<Subject<void> | null>(null);
  protected readonly proposal = signal<ReturnType<typeof review> | null>(null);
  protected readonly undo = signal<{ snapshot: DraftSnapshot; project: ArtifactProject } | null>(
    null
  );
  protected readonly brief = signal('');
  private readonly project = computed(() => this.session().project());
  private readonly options = linkedSignal<
    ArtifactProject | null,
    { scope: Scope; checked: boolean }[]
  >({
    source: this.project,
    computation: () => [],
  });
  protected readonly scopes = computed(() =>
    this.options()
      .filter((o) => o.checked)
      .map((o) => o.scope)
  );
  protected readonly approved = linkedSignal({
    source: () => [this.scopes(), this.brief(), this.settings()],
    computation: () => false,
  });
  protected readonly choices = computed(
    () =>
      this.project()
        ?.files.filter(shareable)
        .map((file) => {
          const option = this.options().find((o) => o.scope.path === file.path);
          const scope = option?.checked ? option.scope : undefined;
          const text = scope ? excerpt(file, scope) : null;
          return {
            path: file.path,
            scope,
            text,
            label:
              option?.scope.start === undefined
                ? 'Whole file'
                : 'Selected text · ' + (option.scope.end! - option.scope.start) + ' characters',
          };
        }) ?? []
  );
  protected readonly total = computed(() =>
    this.choices().reduce((sum, f) => sum + (f.text?.length ?? 0), 0)
  );
  protected readonly ready = computed(() => {
    const info = this.settings();
    return (
      info?.enabled &&
      !!info.notice &&
      !!info.disclosure &&
      !!info.provider &&
      !this.disabled() &&
      !this.request() &&
      !this.proposal() &&
      this.session().draft.state() !== 'conflict' &&
      this.approved() &&
      !!this.brief().trim() &&
      this.brief().length <= 2000 &&
      this.scopes().length > 0 &&
      this.scopes().length <= info.maximumFiles &&
      this.total() <= info.maximumCharacters &&
      this.choices().filter((f) => f.text !== null).length === this.scopes().length
    );
  });
  open(scope?: Scope, idea?: string) {
    if (!this.request() && !this.proposal()) {
      if (scope)
        this.options.update((list) => [
          ...list.filter((o) => o.scope.path !== scope.path),
          { scope, checked: true },
        ]);
      if (idea) this.brief.set(idea);
    }
    if (!this.settings() && !this.loading()) void this.refresh();
  }
  protected async refresh() {
    this.settings.set(null);
    this.loading.set(true);
    this.problem.set('');
    try {
      const info = await firstValueFrom(
        this.http.get<Settings>(this.url(), inlineErrors()).pipe(takeUntilDestroyed(this.destroy))
      );
      this.settings.set(info);
    } catch {
      this.problem.set('Unable to load Assistant settings. You can keep editing in Files & code.');
    } finally {
      this.loading.set(false);
    }
  }
  protected toggle(path: string, checked: boolean) {
    this.options.update((list) => [
      ...list.filter((o) => o.scope.path !== path),
      { scope: list.find((o) => o.scope.path === path)?.scope ?? { path }, checked },
    ]);
  }
  protected cancel() {
    this.request()?.next();
    this.request.set(null);
    this.message.set('Request canceled. Text already sent may still be processed.');
  }
  protected reset() {
    this.options.set([]);
    this.brief.set('');
    this.approved.set(false);
    this.problem.set('');
    this.message.set('');
    this.proposal.set(null);
  }
  protected async ask() {
    const info = this.settings();
    const project = this.project();
    if (!this.ready() || !info || !project) return;
    const session = this.session();
    const files = this.scopes();
    const brief = this.brief().trim();
    const stop = new Subject<void>();
    this.approved.set(false);
    this.message.set('');
    this.problem.set('');
    this.request.set(stop);
    let snapshot: DraftSnapshot | null = null;
    try {
      snapshot = await session.draft.flushAndSnapshot();
      if (this.request() !== stop || this.destroy.destroyed) return;
      if (
        !snapshot ||
        !session.draft.isCurrent(snapshot) ||
        this.project() !== project ||
        this.scopes() !== files ||
        this.disabled()
      ) {
        this.problem.set('Save the current draft and check your selection before asking.');
        return;
      }
      const requestId = crypto.randomUUID();
      const { revision, releaseRevision } = snapshot;
      const response = await firstValueFrom(
        this.http
          .post<Proposal>(
            this.url(),
            {
              requestId,
              revision,
              releaseRevision,
              notice: info.notice,
              brief,
              files,
            },
            inlineErrors()
          )
          .pipe(takeUntil(stop), takeUntilDestroyed(this.destroy))
      );
      if (this.request() !== stop || this.destroy.destroyed) return;
      if (!session.draft.isCurrent(snapshot) || this.project() !== project) {
        this.problem.set(stale);
        return;
      }
      const result = review(project, snapshot, requestId, files, response);
      if (result.diffs.length) this.proposal.set(result);
      else this.message.set('The Assistant returned no changes. Try a more specific request.');
    } catch (error) {
      if (this.request() !== stop || this.destroy.destroyed) return;
      if (problemCode(error) === 'draft-conflict') {
        if (snapshot) session.draft.conflictAt(snapshot);
        this.problem.set(stale);
      } else if (error instanceof HttpErrorResponse && error.status === 429) {
        this.problem.set(
          'The Assistant request limit was reached. Keep editing and try again later.'
        );
      } else if (error instanceof HttpErrorResponse && error.status >= 500) {
        this.problem.set('The Assistant is temporarily unavailable. Your draft is unchanged.');
      } else if (error instanceof HttpErrorResponse && [404, 409].includes(error.status)) {
        this.settings.set(null);
        this.problem.set('Reload Assistant settings and review your selection before retrying.');
      } else {
        this.problem.set(
          'No usable proposal arrived. Check for private data, shorten the request or try again later.'
        );
      }
    } finally {
      if (this.request() === stop) this.request.set(null);
    }
  }
  protected current(snapshot: DraftSnapshot) {
    return this.session().draft.isCurrent(snapshot);
  }
  protected async save(isUndo: boolean) {
    const proposal = this.proposal();
    const previous = this.undo();
    const change = isUndo
      ? previous
      : proposal && { snapshot: proposal.snapshot, project: proposal.next };
    if (!change || this.disabled() || this.request() || !this.current(change.snapshot)) return;
    this.applying.emit(true);
    this.message.set('');
    this.problem.set('');
    try {
      if (!isUndo) {
        const latest = await firstValueFrom(
          this.http.get<Settings>(this.url(), inlineErrors()).pipe(takeUntilDestroyed(this.destroy))
        );
        if (this.destroy.destroyed || this.proposal() !== proposal) return;
        if (!latest.enabled || latest.notice !== this.settings()?.notice) {
          this.reset();
          this.settings.set(latest);
          this.problem.set(
            'Assistant availability changed. Review the current terms before asking again.'
          );
          return;
        }
        if (!this.current(change.snapshot)) return;
      }
      if (!(await this.session().apply(change.snapshot, change.project))) {
        this.problem.set(
          'Changes could not be confirmed. Check the shared draft before trying again.'
        );
        return;
      }
      this.reset();
      this.undo.set(null);
      this.message.set(isUndo ? 'Previous source restored.' : 'Changes saved to the shared draft.');
      if (!isUndo && proposal) {
        const snapshot = await this.session().draft.flushAndSnapshot();
        if (snapshot && this.project() === change.project)
          this.undo.set({ snapshot, project: proposal.source });
      }
    } catch {
      this.problem.set('Check the shared draft before continuing.');
    } finally {
      if (!this.destroy.destroyed) this.applying.emit(false);
    }
  }
}
