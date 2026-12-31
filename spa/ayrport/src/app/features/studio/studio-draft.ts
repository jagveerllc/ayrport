import { HttpClient } from '@angular/common/http';
import {
  Component,
  ElementRef,
  OnDestroy,
  computed,
  effect,
  inject,
  input,
  signal,
  viewChild,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { AuthService } from '@jagveerllc/platform/auth';
import { inlineErrors } from '@jagveerllc/platform/http';
import { MyProfile } from '@jagveerllc/platform/profiles';
import { AiModelChoice, ModelSelect } from '@jagveerllc/platform/shell';
import { ToastService } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import type { Workspace } from '@/api/types';
import { Instance } from '@/core/instance';
import { about, money } from '../artifact/asks';
import { newContents, parseList, printList, textIn } from '../artifact/contents';
import { Packer } from '../artifact/packer';
import type { NamedFile, Opened } from '../artifact/packing';
import { reasonOf } from '../artifact/reason';
import { CONTENTS, textOf } from '../artifact/project';
import { OpenedWork, inFolder, leftOutText, openFrom } from '../artifact/project-session';
import { blankProject, makerOf } from '../artifact/starter';
import { TEMPLATES, loadTemplate } from '../artifact/templates';
import { StudioBuildUploadComponent } from './studio-build-upload';
import { studioPath, type StudioTitle } from './studio-work';
import type { WorkUpload } from './uploads';

const MODES = [
  { mode: 'idea', label: 'From an idea' },
  { mode: 'template', label: 'From a template' },
  { mode: 'open', label: 'From files' },
  { mode: 'upload', label: 'Upload a finished file' },
] as const;
type Mode = (typeof MODES)[number]['mode'];

/**
 * Starts a title: from an idea that the AI model plans, from a template, from files that somebody has already, or with a finished `.ayr` file. Only then does it use a
 * title slot.
 */
@Component({
  selector: 'app-studio-draft',
  imports: [FormsModule, ModelSelect, StudioBuildUploadComponent],
  templateUrl: './studio-draft.html',
})
export class StudioDraftComponent implements OnDestroy {
  readonly workspace = input.required<Workspace>();
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly auth = inject(AuthService);
  private readonly me = inject(MyProfile);
  private readonly packer = inject(Packer);
  private readonly toast = inject(ToastService);
  private readonly instance = inject(Instance);
  private readonly author = this.auth.userId();
  private readonly card = viewChild.required<ElementRef<HTMLElement>>('card');
  private readonly titleField = viewChild<ElementRef<HTMLElement>>('draftTitle');
  private readonly upload = viewChild(StudioBuildUploadComponent);
  protected readonly authoring = this.instance.artifactStudioEnabled;
  protected readonly templates = TEMPLATES.filter(
    ({ built }) => !built || this.instance.managedBuilds
  );
  private readonly models = inject(AiModelChoice);
  protected readonly modes = MODES.filter(
    ({ mode }) => mode !== 'idea' || this.models.models.length > 0
  );
  /** What a plan costs with the chosen model. */
  protected readonly price = computed(
    () => this.instance.planPrices.find(({ model }) => model === this.models.selected()) ?? null
  );
  protected readonly about = about;
  protected readonly money = money;
  protected readonly saving = signal('');
  protected readonly error = signal('');
  protected readonly mode = signal<Mode>(this.authoring ? this.modes[0].mode : 'upload');
  protected readonly template = signal(TEMPLATES[0]);
  protected title = '';
  protected idea = '';
  private created = false;
  private destroyed = false;
  /** What was sent, so that a second try after an error makes no second title. */
  private attempt?: { from: string; key: string; opened: Opened };

  constructor() {
    effect(() => {
      if (this.auth.userId() !== this.author) {
        this.title = '';
        this.idea = '';
        this.attempt = undefined;
      }
    });
  }

  ngOnDestroy(): void {
    this.destroyed = true;
  }

  hasEdits(): boolean {
    return !this.created && !!(this.title || this.idea || this.upload()?.hasEdits());
  }

  focus(): void {
    (this.titleField()?.nativeElement ?? this.upload())?.focus();
    this.card().nativeElement.scrollIntoView?.({ block: 'start' });
  }

  protected start(mode: Mode): void {
    this.mode.set(mode);
    this.error.set('');
  }

  private naming(title: string) {
    return { title, maker: makerOf(this.workspace(), this.me.profile()) };
  }

  /** The title has a name of its own once it is planned. */
  protected plan(): void {
    const idea = this.idea.trim();
    if (!idea) return;
    const words = idea.split(/\s+/);
    const name = words.slice(0, 6).join(' ').slice(0, 60) + (words.length > 6 ? '…' : '');
    const { maker } = this.naming(name);
    void this.make(
      'Starting',
      () =>
        Promise.resolve({
          project: { files: [{ path: CONTENTS, text: printList(newContents(name, maker)) }] },
          attachments: new Map(),
          leftOut: [],
        }),
      JSON.stringify([idea, maker]),
      idea
    );
  }

  protected create(): void {
    const title = this.title.trim();
    const template = this.template();
    if (!title) return;
    const about = this.naming(title);
    void this.make(
      'Creating',
      async () =>
        template.file
          ? this.packer.run('openTemplate', await loadTemplate(template), about)
          : {
              project: blankProject(title, about.maker),
              attachments: new Map(),
              leftOut: [],
            },
      JSON.stringify([template.file, about])
    );
  }

  protected choose(field: HTMLInputElement, folder: boolean): void {
    const { files } = field;
    if (!files?.length) return;
    const chosen: File | NamedFile[] = folder ? inFolder(files) : files[0];
    const name = folder ? files[0].webkitRelativePath.split('/')[0] : '';
    field.value = '';
    void this.make('Opening', () => openFrom(this.packer, chosen, this.naming(name || 'Untitled')));
  }

  /** Makes the title with the texts of what it starts from. Its page brings the pictures and sounds. */
  private async make(
    doing: string,
    open: () => Promise<Opened>,
    from = '',
    idea = ''
  ): Promise<void> {
    if (this.saving() || this.auth.userId() !== this.author) return;
    const workspace = this.workspace();
    this.saving.set(doing);
    this.error.set('');
    try {
      if (!from || this.attempt?.from !== from)
        this.attempt = { from, key: crypto.randomUUID(), opened: await open() };
      const { key, opened } = this.attempt;
      const { files } = opened.project;
      const list = parseList(textOf(opened.project, CONTENTS) ?? '');
      const body = {
        title: textIn(list, 'title').trim() || 'Untitled',
        initialDraft: { files: files.filter((file) => 'text' in file) },
      };
      const item = await firstValueFrom(
        this.http.post<StudioTitle>(
          `/api/workspaces/${encodeURIComponent(workspace.id)}/works`,
          body,
          { ...inlineErrors(), headers: { 'Idempotency-Key': key } }
        )
      );
      if (this.destroyed || this.auth.userId() !== this.author) return;
      this.created = true;
      if (opened.leftOut.length) this.toast.info(leftOutText(opened.leftOut));
      await this.router.navigate(studioPath(workspace.slug, item), {
        info: new OpenedWork(item.id, opened, idea),
      });
    } catch (error) {
      this.error.set(reasonOf(error));
    } finally {
      this.saving.set('');
    }
  }

  /** The file is a new title, or another version of one that has its `id`. */
  protected async added({ workId, releaseId }: WorkUpload): Promise<void> {
    if (!workId || this.destroyed) return;
    this.created = true;
    await this.router.navigate(studioPath(this.workspace().slug, { id: workId }), {
      queryParams: { release: releaseId },
    });
  }
}
