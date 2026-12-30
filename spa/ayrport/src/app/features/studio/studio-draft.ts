import { HttpClient } from '@angular/common/http';
import {
  Component,
  ElementRef,
  OnDestroy,
  effect,
  inject,
  input,
  signal,
  viewChild,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { AuthService } from '@jagveerllc/platform/auth';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';
import type { PublicationKind, Workspace } from '@/api/types';
import { Instance } from '@/core/instance';
import { Icon } from '@/shared/components/icon';
import { studioKind, studioPath, type StudioTitle } from './studio-game';
import { StudioStart, zipProblem } from './studio-start';
import { examples, poemDraft, starterDraft, type Starter } from './studio-starters';

type Mode = 'design' | 'blank' | 'example' | 'idea' | 'import';

function workingTitle(idea: string): string {
  const opening = idea
    .trim()
    .split(/[.!?\n]/u)[0]
    .split(/\s+/u)
    .slice(0, 6)
    .join(' ');
  return Array.from(opening).slice(0, 60).join('');
}

/** All browsing and preparation happen locally. Only Create spends a title slot. */
@Component({
  selector: 'app-studio-draft',
  imports: [FormsModule, Icon, RouterLink],
  templateUrl: './studio-draft.html',
})
export class StudioDraftComponent implements OnDestroy {
  readonly workspace = input.required<Workspace>();
  readonly kinds = input.required<readonly PublicationKind[]>();

  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly auth = inject(AuthService);
  private readonly author = this.auth.userId();
  private readonly titleField = viewChild.required<ElementRef<HTMLInputElement>>('draftTitle');
  protected readonly name = studioKind;
  private readonly instance = inject(Instance);
  protected readonly authoring = this.instance.authoring;
  protected readonly projects = this.instance.projectsEnabled;
  protected readonly connectors = this.instance.has('connectors');
  protected readonly saving = signal(false);
  protected readonly error = signal('');
  protected readonly reading = signal(false);
  protected readonly imported = signal('');
  protected readonly examples = examples;
  protected mode: Mode = 'blank';
  protected downhill = false;
  private chosen?: PublicationKind;
  protected get kind(): PublicationKind {
    return this.chosen ?? this.kinds()[0];
  }
  protected get writing(): boolean {
    return this.kind === 'story' || this.kind === 'poem';
  }
  protected get archive(): boolean {
    return this.kind === 'story' || this.kind === 'game';
  }
  protected title = '';
  protected idea = '';
  protected search = '';
  protected example?: Starter;
  protected zip: File | null = null;
  private autoTitle = '';
  private created = false;
  private destroyed = false;
  private read = 0;
  private attempt?: { body: string; key: string };

  constructor() {
    effect(() => {
      if (this.auth.userId() !== this.author) {
        this.start('blank');
        this.idea = this.title = '';
        this.attempt = undefined;
      }
    });
  }

  ngOnDestroy(): void {
    this.destroyed = true;
  }

  hasEdits(): boolean {
    return (
      !this.created &&
      !!(this.idea || this.imported() || this.zip || (this.title && this.title !== this.autoTitle))
    );
  }

  focus(): void {
    this.titleField().nativeElement.focus();
    this.titleField().nativeElement.form?.scrollIntoView?.({ block: 'start' });
  }

  protected start(mode: Mode, kind = this.kind): void {
    this.chosen = kind;
    this.mode = mode;
    this.read++;
    this.reading.set(false);
    this.zip = null;
    this.imported.set('');
    this.error.set('');
    this.search = '';
    this.example = undefined;
    const gameTitle = this.downhill ? 'Ember Pass' : 'Lantern Run';
    this.suggest(mode === 'design' ? gameTitle : mode === 'idea' ? workingTitle(this.idea) : '');
  }

  protected choose(example: Starter): void {
    this.example = example;
    this.suggest(example.title);
  }

  protected describe(value: string): void {
    this.idea = value;
    this.suggest(workingTitle(value));
  }

  private suggest(value: string): void {
    if (!this.title || this.title === this.autoTitle) this.title = value;
    this.autoTitle = value;
  }

  protected async prepare(file?: File): Promise<void> {
    const read = ++this.read;
    this.zip = null;
    this.imported.set('');
    this.error.set('');
    this.reading.set(false);
    if (!file) return;
    if (this.archive) {
      const problem = zipProblem(file);
      if (problem) return this.error.set(problem);
      this.zip = file;
    } else {
      if (!file.size || file.size > 65536 || !/\.txt$/i.test(file.name))
        return this.error.set('Choose a nonempty plain text file up to 64 KiB.');
      this.reading.set(true);
      try {
        const text = new TextDecoder('utf-8', { fatal: true }).decode(await file.arrayBuffer());
        if (read !== this.read) return;
        if (!text.trim() || text.includes('\u0000')) throw new Error();
        this.imported.set(text);
      } catch {
        if (read === this.read)
          this.error.set('Choose a readable UTF-8 text file containing your poem.');
        return;
      } finally {
        if (read === this.read) this.reading.set(false);
      }
    }
    this.suggest(file.name.replace(/\.[^.]+$/, '').slice(0, 200));
  }

  protected get ready(): boolean {
    if (this.saving() || this.reading() || !this.title.trim() || this.title.length > 200)
      return false;
    if (this.mode === 'example') return !!this.example?.enabled && this.example.kind === this.kind;
    if (this.mode === 'idea') return !!this.idea.trim();
    if (this.mode === 'import') return !!(this.zip || this.imported());
    return true;
  }

  protected async create(): Promise<void> {
    if (!this.ready || this.auth.userId() !== this.author) return;
    const workspace = this.workspace();
    const title = this.title.trim();
    const design = this.kind === 'game' && this.mode === 'design';
    this.saving.set(true);
    this.error.set('');
    try {
      let initialDraft;
      if (design) {
        const { starter } = await import('../game-designer/project');
        if (this.destroyed || this.auth.userId() !== this.author) return;
        initialDraft = starter(this.downhill ? 'ember-v1' : 'lantern-v1');
      } else if (this.example) initialDraft = starterDraft(this.example, title);
      else if (this.imported()) initialDraft = poemDraft(this.imported());
      const body = { title, kind: this.kind, ...(initialDraft && { initialDraft }) };
      const fingerprint = JSON.stringify(body);
      if (this.attempt?.body !== fingerprint)
        this.attempt = { body: fingerprint, key: crypto.randomUUID() };
      const item = await firstValueFrom(
        this.http.post<StudioTitle>(
          `/api/workspaces/${encodeURIComponent(workspace.id)}/games`,
          body,
          { ...inlineErrors(), headers: { 'Idempotency-Key': this.attempt.key } }
        )
      );
      if (this.destroyed || this.auth.userId() !== this.author) return;
      this.created = true;
      const path = studioPath(workspace.slug, item);
      if (this.kind === 'story' && (this.example || this.mode === 'idea')) path.push('write');
      if (design) path.push('design');
      if (this.zip || this.mode === 'idea') {
        const info = new StudioStart(
          this.author,
          item.id,
          this.mode === 'idea' ? this.idea : '',
          this.zip
        );
        await this.router.navigate(path, { info, ...(this.zip && { fragment: 'upload' }) });
      } else {
        await this.router.navigate(path);
      }
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.saving.set(false);
    }
  }
}
