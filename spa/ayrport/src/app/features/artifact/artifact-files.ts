import {
  Component,
  DestroyRef,
  Injector,
  afterNextRender,
  computed,
  inject,
  input,
  model,
  output,
  signal,
  viewChild,
  type ElementRef,
} from '@angular/core';
import { ConfirmDialogComponent } from '@jagveerllc/platform/ui';
import type { OpenFile } from './change';
import { videoSnippet } from './video';
import { Icon } from '@/shared/components/icon';
import { KeptMedia } from './kept-media';
import { mediaKind } from './media-type';
import { Packer } from './packer';
import { StudioProblem } from './problem';
import { reasonOf } from './reason';
import {
  type ArtifactFile,
  type ArtifactProject,
  type Drawn,
  pathIssue,
  bringFiles,
  putFile,
  removeFile,
  renameFile,
} from './project';
import type { Change } from './project-session';

/** What a page needs to show or play a file. */
const snippetOf = (path: string): string => {
  const src = path.replaceAll(' ', '%20');
  const kind = mediaKind(path);
  return kind === 'image'
    ? `<img src="${src}" alt="">`
    : `<${kind} controls src="${src}"></${kind}>`;
};

type Operation = 'new' | 'rename' | 'delete';

@Component({
  selector: 'app-artifact-files',
  imports: [ConfirmDialogComponent, Icon, KeptMedia],
  templateUrl: './artifact-files.html',
  styleUrl: './artifact-files.css',
})
export class ArtifactFiles {
  readonly project = input.required<ArtifactProject>();
  readonly read = input.required<(hash: string) => Promise<Blob>>();
  readonly changed = output<Change>();
  /** The AI model can be asked about a file. */
  readonly asks = input(false);
  readonly ask = output<OpenFile>();
  readonly drawn = input<Drawn>(new Map());
  readonly disabled = input(false);
  private readonly destroy = inject(DestroyRef);
  private readonly injector = inject(Injector);
  private readonly packer = inject(Packer);
  /** The file that is open. */
  readonly selected = model('index.html');
  private readonly editor = viewChild<ElementRef<HTMLTextAreaElement>>('editor');
  private readonly path = viewChild<ElementRef<HTMLInputElement>>('path');
  /** What opened the field for a name, and gets the focus back. */
  private opener: HTMLElement | undefined;
  protected readonly query = signal('');
  protected readonly assetsOnly = signal(false);
  readonly importing = model(false);
  protected readonly locked = computed(() => this.disabled() || this.importing());
  protected readonly operation = signal<Operation | null>(null);
  protected readonly error = signal('');
  protected readonly message = signal('');
  protected readonly position = signal('Ln 1 · Col 1');
  protected readonly dragging = signal(false);
  protected readonly selectedFile = computed<ArtifactFile | undefined>(
    () => this.project().files.find((f) => f.path === this.selected()) ?? this.project().files[0]
  );
  protected readonly code = computed(() => {
    const file = this.selectedFile();
    return file && 'text' in file ? file : null;
  });
  protected readonly files = computed(() => {
    const q = this.query().trim().toLowerCase();
    return this.project().files.filter(
      (f) => (!this.assetsOnly() || 'sha256' in f) && f.path.toLowerCase().includes(q)
    );
  });
  protected readonly hasPage = computed(() =>
    this.project().files.some((f) => f.path === 'index.html' && 'text' in f)
  );
  protected readonly kind = mediaKind;
  protected readonly snippet = snippetOf;
  protected readonly captions = computed(() =>
    this.project().files.filter((f) => 'text' in f && /\.vtt$/i.test(f.path))
  );
  protected readonly posters = computed(() =>
    this.project().files.filter((f) => 'sha256' in f && /\.(jpe?g|png|webp|avif)$/i.test(f.path))
  );
  protected insertVideo(clip: string, cues: string, poster: string) {
    try {
      this.insert(videoSnippet(this.project(), clip, cues, poster));
    } catch (error) {
      this.report(error);
    }
  }
  protected readonly lines = computed(() => this.code()?.text.split('\n').length ?? 0);
  protected choose(path: string): void {
    this.selected.set(path);
    this.operation.set(null);
    this.opener = undefined;
    this.message.set('');
    this.error.set('');
    this.position.set('Ln 1 · Col 1');
    const box = this.editor()?.nativeElement;
    if (box) {
      box.setSelectionRange(0, 0);
      box.scrollTop = 0;
      box.scrollLeft = 0;
    }
  }
  /** The dialog that deletes takes care of the focus itself, so it has no `opener`. */
  protected begin(operation: Operation | null, opener?: HTMLElement): void {
    const back = this.opener;
    this.error.set('');
    this.message.set('');
    this.operation.set(operation);
    this.opener = opener;
    if (operation) this.focus(() => this.path()?.nativeElement);
    else this.focus(() => back);
  }
  private focus(target: () => HTMLElement | undefined): void {
    afterNextRender(
      () => {
        const element = target();
        element?.focus();
        if (element instanceof HTMLInputElement) element.select();
      },
      { injector: this.injector }
    );
  }
  private publish(change: Change, path: string): void {
    this.changed.emit(change);
    this.query.set('');
    this.assetsOnly.set(false);
    this.choose(path);
  }
  protected apply(path: string): void {
    const op = this.operation();
    if (!op || this.locked()) return;
    const project = this.project();
    const selected = this.selectedFile();
    try {
      if (op === 'delete') {
        if (!selected) return;
        const next = removeFile(project, selected.path);
        this.publish({ project: next }, next.files[0]?.path ?? '');
        this.message.set('File deleted. A page or a script that names it has to change too.');
        return;
      }
      const issue = pathIssue(path);
      if (issue) throw new StudioProblem(issue);
      if (op === 'new' && project.files.some((file) => file.path === path))
        throw new StudioProblem('There is a file with this name already.');
      const next =
        op === 'new'
          ? putFile(project, { path, text: '' })
          : renameFile(project, selected?.path ?? '', path);
      const back = this.opener;
      this.publish({ project: next }, path);
      if (op === 'rename')
        this.message.set('File renamed. A page or a script that names it has to change too.');
      this.focus(() => (op === 'new' ? this.editor()?.nativeElement : back));
    } catch (error) {
      this.report(error);
    }
  }
  protected moveCursor(box: HTMLTextAreaElement): void {
    const before = box.value.slice(0, box.selectionStart);
    this.position.set(
      'Ln ' + before.split('\n').length + ' · Col ' + (before.length - before.lastIndexOf('\n'))
    );
  }
  /** Asks about the file, or about the lines that are selected in it. */
  protected askAbout({ path }: ArtifactFile): void {
    const box = this.editor()?.nativeElement;
    if (!box || box.selectionStart === box.selectionEnd) return this.ask.emit({ path });
    const line = (index: number) => box.value.slice(0, index).split('\n').length;
    // A selection that ends with a line break ends in that line.
    this.ask.emit({ path, from: line(box.selectionStart), to: line(box.selectionEnd - 1) });
  }
  /** `path` is the file that the box shows. On a busy page somebody can choose another one and type before it is drawn. */
  protected edit(box: HTMLTextAreaElement, path: string): void {
    const file = this.code();
    if (!file || this.locked()) return;
    if (file.path !== path) {
      box.value = file.text;
      return;
    }
    this.error.set('');
    this.message.set('');
    // A text field only has \n.
    const text = file.text.includes('\r\n') ? box.value.replaceAll('\n', '\r\n') : box.value;
    try {
      this.changed.emit({ project: putFile(this.project(), { path, text }) });
      this.moveCursor(box);
    } catch (error) {
      box.value = file.text;
      this.report(error);
    }
  }
  protected insert(snippet: string): void {
    const project = this.project();
    const page = project.files.find((f) => f.path === 'index.html');
    if (!page || !('text' in page) || this.locked()) return;
    const end = page.text.search(/<\/body\s*>/i);
    const split = end < 0 ? page.text.length : end;
    const text = page.text.slice(0, split) + '\n' + snippet + '\n' + page.text.slice(split);
    try {
      this.publish({ project: putFile(project, { path: page.path, text }) }, page.path);
      this.message.set(
        'Added at the end of index.html. Move it to where it belongs, and say in “alt” what it shows.'
      );
    } catch (error) {
      this.report(error);
    }
  }
  protected drop(event: DragEvent): void {
    event.preventDefault();
    this.dragging.set(false);
    if (event.dataTransfer) void this.importFiles(event.dataTransfer.files);
  }
  /** Adds files beside the one that is chosen. One with the same name takes the place of the old one. */
  protected async importFiles(files: FileList | null): Promise<void> {
    if (!files?.length || this.locked()) return;
    const chosen = this.selectedFile()?.path ?? '';
    const folder = chosen.slice(0, chosen.lastIndexOf('/') + 1);
    const incoming = Array.from(files, (file) => ({ name: folder + file.name, content: file }));
    const initial = this.project();
    this.begin(null);
    this.importing.set(true);
    try {
      const { project, attachments } = await this.packer.run('readFiles', incoming);
      if (this.destroy.destroyed) return;
      if (this.disabled() || initial !== this.project())
        throw new StudioProblem('The files changed meanwhile. Add yours again.');
      const next = bringFiles(initial, project.files, this.drawn());
      const replaced = initial.files.length + project.files.length - next.files.length;
      this.publish({ project: next, attachments }, project.files[0].path);
      if (replaced)
        this.message.set(
          replaced === 1 ? 'One file was replaced.' : `${replaced} files were replaced.`
        );
    } catch (error) {
      this.report(error);
    } finally {
      if (!this.destroy.destroyed) this.importing.set(false);
    }
  }
  private report(error: unknown): void {
    this.error.set(reasonOf(error));
  }
}
