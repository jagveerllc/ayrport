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
import { Router } from '@angular/router';
import { AuthService } from '@jagveerllc/platform/auth';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';
import type { Workspace } from '@/api/types';
import { Instance } from '@/core/instance';
import { blankProject, ferryProject } from '../artifact/starter';
import { studioPath, type StudioTitle } from './studio-game';
import { StudioStart, zipProblem } from './studio-start';

type Mode = 'blank' | 'example' | 'idea' | 'import';

/** Only creating the draft uses a title slot. A private note never becomes a project file. */
@Component({
  selector: 'app-studio-draft',
  imports: [FormsModule],
  templateUrl: './studio-draft.html',
})
export class StudioDraftComponent implements OnDestroy {
  readonly workspace = input.required<Workspace>();
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly auth = inject(AuthService);
  private readonly author = this.auth.userId();
  private readonly titleField = viewChild.required<ElementRef<HTMLInputElement>>('draftTitle');
  protected readonly authoring = inject(Instance).artifactStudioEnabled;
  protected readonly saving = signal(false);
  protected readonly error = signal('');
  protected mode: Mode = 'blank';
  protected title = '';
  protected idea = '';
  protected zip: File | null = null;
  private suggested = '';
  private created = false;
  private destroyed = false;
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
      !this.created && !!(this.idea || this.zip || (this.title && this.title !== this.suggested))
    );
  }

  focus(): void {
    const field = this.titleField().nativeElement;
    field.focus();
    field.form?.scrollIntoView?.({ block: 'start' });
  }

  protected start(mode: Mode): void {
    if (this.mode === mode) return;
    this.mode = mode;
    this.zip = null;
    this.error.set('');
    this.suggest(mode === 'example' ? 'The Last Ferry' : '');
  }

  private suggest(value: string): void {
    if (!this.title || this.title === this.suggested) this.title = value;
    this.suggested = value;
  }

  protected prepare(file?: File): void {
    const problem = file ? zipProblem(file) : '';
    this.error.set(problem);
    this.zip = file && !problem ? file : null;
    this.suggest(this.zip?.name.replace(/\.zip$/i, '').slice(0, 200) ?? '');
  }

  protected get ready(): boolean {
    return (
      !this.saving() &&
      !!this.title.trim() &&
      this.title.length <= 200 &&
      (this.mode !== 'idea' || !!this.idea.trim()) &&
      (this.mode !== 'import' || !!this.zip)
    );
  }

  protected async create(): Promise<void> {
    if (!this.ready || this.auth.userId() !== this.author) return;
    const workspace = this.workspace();
    const title = this.title.trim();
    const edit = this.authoring && this.mode !== 'import';
    this.saving.set(true);
    this.error.set('');
    try {
      const initialDraft = !edit
        ? undefined
        : this.mode === 'example'
          ? await ferryProject(this.http)
          : blankProject();
      if (this.destroyed || this.auth.userId() !== this.author) return;
      const body = { title, kind: 'game', ...(initialDraft && { initialDraft }) };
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
      if (edit) path.push('edit');
      if (this.zip || this.mode === 'idea') {
        const info = new StudioStart(
          this.author,
          item.id,
          this.mode === 'idea' ? this.idea : '',
          this.zip
        );
        await this.router.navigate(path, { info, ...(this.zip && { fragment: 'upload' }) });
      } else await this.router.navigate(path);
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.saving.set(false);
    }
  }
}
