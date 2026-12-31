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
import { MyProfile } from '@jagveerllc/platform/profiles';
import { firstValueFrom } from 'rxjs';
import type { Workspace } from '@/api/types';
import { Instance } from '@/core/instance';
import { blankProject, makerOf } from '../artifact/starter';
import { StudioBuildUploadComponent, type WorkUpload } from './studio-build-upload';
import { StudioStart } from './studio-start';
import { studioPath, type StudioTitle } from './studio-work';

type Mode = 'blank' | 'idea' | 'file';

/**
 * Starts a title: with a page to write on, or with a finished `.ayr` file. Only then does it use a title slot. A private note
 * never becomes a project file.
 */
@Component({
  selector: 'app-studio-draft',
  imports: [FormsModule, StudioBuildUploadComponent],
  templateUrl: './studio-draft.html',
})
export class StudioDraftComponent implements OnDestroy {
  readonly workspace = input.required<Workspace>();
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly auth = inject(AuthService);
  private readonly me = inject(MyProfile);
  private readonly author = this.auth.userId();
  private readonly card = viewChild.required<ElementRef<HTMLElement>>('card');
  private readonly titleField = viewChild<ElementRef<HTMLInputElement>>('draftTitle');
  private readonly upload = viewChild(StudioBuildUploadComponent);
  protected readonly authoring = inject(Instance).artifactStudioEnabled;
  protected readonly saving = signal(false);
  protected readonly error = signal('');
  protected readonly mode = signal<Mode>(this.authoring ? 'blank' : 'file');
  protected title = '';
  protected idea = '';
  private created = false;
  private destroyed = false;
  private attempt?: { body: string; key: string };

  constructor() {
    effect(() => {
      if (this.auth.userId() !== this.author) {
        this.idea = this.title = '';
        this.attempt = undefined;
      }
    });
  }

  ngOnDestroy(): void {
    this.destroyed = true;
  }

  hasEdits(): boolean {
    return !this.created && !!(this.idea || this.title || this.upload()?.hasEdits());
  }

  focus(): void {
    (this.titleField()?.nativeElement ?? this.upload())?.focus();
    this.card().nativeElement.scrollIntoView?.({ block: 'start' });
  }

  protected start(mode: Mode): void {
    this.mode.set(mode);
    this.error.set('');
  }

  protected get ready(): boolean {
    return !this.saving() && !!this.title.trim() && (this.mode() !== 'idea' || !!this.idea.trim());
  }

  /** The file is a new title, or another version of one that has its `id`. */
  protected async added({ workId, releaseId }: WorkUpload): Promise<void> {
    if (!workId || this.destroyed) return;
    this.created = true;
    await this.router.navigate(studioPath(this.workspace().slug, { id: workId }), {
      queryParams: { release: releaseId },
    });
  }

  protected async create(): Promise<void> {
    if (!this.ready || this.auth.userId() !== this.author) return;
    const workspace = this.workspace();
    const title = this.title.trim();
    this.saving.set(true);
    this.error.set('');
    try {
      const initialDraft = blankProject(title, makerOf(workspace, this.me.profile()));
      const body = { title, initialDraft };
      const fingerprint = JSON.stringify(body);
      if (this.attempt?.body !== fingerprint)
        this.attempt = { body: fingerprint, key: crypto.randomUUID() };
      const item = await firstValueFrom(
        this.http.post<StudioTitle>(
          `/api/workspaces/${encodeURIComponent(workspace.id)}/works`,
          body,
          { ...inlineErrors(), headers: { 'Idempotency-Key': this.attempt.key } }
        )
      );
      if (this.destroyed || this.auth.userId() !== this.author) return;
      this.created = true;
      const path = [...studioPath(workspace.slug, item), 'edit'];
      if (this.mode() === 'idea')
        await this.router.navigate(path, {
          info: new StudioStart(this.author, item.id, this.idea),
        });
      else await this.router.navigate(path);
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.saving.set(false);
    }
  }
}
