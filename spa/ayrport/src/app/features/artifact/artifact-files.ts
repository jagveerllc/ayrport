import {
  Component,
  DestroyRef,
  computed,
  effect,
  inject,
  input,
  model,
  output,
  signal,
  viewChild,
  type ElementRef,
} from '@angular/core';
import { ConfirmDialogComponent } from '@jagveerllc/platform/ui';
import { selection, shareable, type Scope } from './assistant-scope';
import { videoSnippet } from './video';
import { Icon } from '@/shared/components/icon';
import { sha256 } from '@/shared/utils/sha256';
import { MIB } from '@/shared/utils/format-size';
import {
  type ArtifactFile,
  type ArtifactProject,
  isProject,
  putFile,
  removeFile,
  renameFile,
  isSource,
  validPath,
} from './project';

const mediaTypes: Record<string, string> = {
  png: 'image/png',
  jpg: 'image/jpeg',
  jpeg: 'image/jpeg',
  webp: 'image/webp',
  avif: 'image/avif',
  gif: 'image/gif',
  wav: 'audio/wav',
  ogg: 'audio/ogg',
  mp3: 'audio/mpeg',
  m4a: 'audio/mp4',
  flac: 'audio/flac',
  webm: 'video/webm',
  mp4: 'video/mp4',
  mov: 'video/quicktime',
};
const textFile = /\.(html?|css|js|mjs|json|ts|txt|md|svg|gd|godot|tscn|tres|vtt|glsl|xml|csv)$/i;
const mediaType = (path: string) => {
  const ext = path.slice(path.lastIndexOf('.') + 1).toLowerCase();
  return Object.hasOwn(mediaTypes, ext) ? mediaTypes[ext] : '';
};

interface Preview {
  kind: string;
  url: string;
  bytes: number;
  snippet: string;
}

/** Preview only inert media. Never mount authored markup or trust a blob's supplied type. */
function preview(path: string, type: string, blob: Blob): Preview {
  const kind = type.split('/')[0];
  const src = path.replaceAll(' ', '%20');
  const snippet =
    kind === 'image' ? `<img src="${src}" alt="">` : `<${kind} controls src="${src}"></${kind}>`;
  const url = URL.createObjectURL(blob.slice(0, blob.size, type));
  return { kind, url, bytes: blob.size, snippet };
}

type Change = { project: ArtifactProject; attachments?: Map<string, Blob> };
type Operation = 'new' | 'rename' | 'delete';

@Component({
  selector: 'app-artifact-files',
  imports: [Icon, ConfirmDialogComponent],
  templateUrl: './artifact-files.html',
  styleUrl: './artifact-files.css',
})
export class ArtifactFiles {
  readonly project = input.required<ArtifactProject>();
  readonly read = input.required<(hash: string) => Promise<Blob>>();
  readonly changed = output<Change>();
  readonly ask = output<Scope>();
  protected readonly shareable = shareable;
  protected askEditor() {
    const file = this.code();
    const editor = this.editor()?.nativeElement;
    const scope = file && editor && selection(file, editor);
    if (scope) this.ask.emit(scope);
    else this.error.set('Check the selected text and try again.');
  }
  readonly disabled = input(false);
  private readonly destroy = inject(DestroyRef);
  private readonly selected = signal('index.html');
  private readonly editor = viewChild<ElementRef<HTMLTextAreaElement>>('editor');
  protected readonly query = signal('');
  protected readonly assetsOnly = signal(false);
  readonly importing = model(false);
  protected readonly locked = computed(() => this.disabled() || this.importing());
  protected readonly operation = signal<Operation | null>(null);
  protected readonly error = signal('');
  protected readonly message = signal('');
  protected readonly media = signal<Preview | null>(null);
  protected readonly previewError = signal('');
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
  protected readonly type = mediaType;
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
  constructor() {
    effect((cleanup) => {
      const asset = this.selectedFile();
      this.media.set(null);
      this.previewError.set('');
      if (!asset || !('sha256' in asset)) return;
      const type = mediaType(asset.path);
      if (!type) return;
      let removed = false;
      let objectUrl = '';
      cleanup(() => {
        removed = true;
        if (objectUrl) URL.revokeObjectURL(objectUrl);
      });
      this.read()(asset.sha256)
        .then(async (blob) => {
          if (removed) return;
          if (blob.size > 64 * MIB || (await sha256(blob)) !== asset.sha256) throw new Error();
          if (removed) return;
          const result = preview(asset.path, type, blob);
          objectUrl = result.url;
          this.media.set(result);
        })
        .catch(() => {
          if (!removed)
            this.previewError.set(
              'This asset could not be verified. Reopen the project to try again.'
            );
        });
    });
  }
  protected choose(path: string): void {
    this.selected.set(path);
    this.operation.set(null);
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
  protected begin(operation: Operation | null): void {
    this.error.set('');
    this.message.set('');
    this.operation.set(operation);
  }
  private publish(change: Change, path: string): void {
    if (!isSource(change.project))
      throw new Error('The dist folder is reserved for generated files.');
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
        this.message.set('File removed. Check references before testing.');
        return;
      }
      if (!validPath(path))
        throw new Error(
          'Use a relative path with letters, numbers, spaces, dots, underscores or hyphens.'
        );
      if (op === 'new' && project.files.some((file) => file.path === path))
        throw new Error('A file already uses this path.');
      const next =
        op === 'new'
          ? putFile(project, { path, text: '' })
          : renameFile(project, selected?.path ?? '', path);
      this.publish({ project: next }, path);
      if (op === 'rename') this.message.set('File renamed. Update references in your code.');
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
  protected edit(box: HTMLTextAreaElement): void {
    const file = this.code();
    if (!file || this.locked()) return;
    this.error.set('');
    this.message.set('');
    try {
      this.changed.emit({ project: putFile(this.project(), { path: file.path, text: box.value }) });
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
        'Inserted into index.html. Check placement and add any descriptions or captions.'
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
  protected async importFiles(files: FileList | null): Promise<void> {
    if (!files?.length || this.locked()) return;
    const incoming = Array.from(files);
    const initial = this.project();
    this.begin(null);
    this.importing.set(true);
    try {
      if (
        incoming.length + initial.files.length > 1000 ||
        incoming.reduce((sum, file) => sum + file.size, 0) > 256 * MIB
      )
        throw new Error('Use at most 1,000 files per project and import up to 256 MiB at once.');
      const attachments = new Map<string, Blob>();
      const additions: ArtifactFile[] = [];
      const paths = new Set(initial.files.map((f) => f.path.toLowerCase()));
      for (const file of incoming) {
        if (this.destroy.destroyed) return;
        const path = file.name;
        if (!validPath(path) || path.includes('/'))
          throw new Error('Rename ' + path + ' to a portable filename before adding it.');
        if (paths.has(path.toLowerCase()))
          throw new Error('Rename ' + path + ' first. It already exists.');
        paths.add(path.toLowerCase());
        if (textFile.test(path)) {
          if (file.size > 2 * MIB) throw new Error('Source text must fit within 2 MiB.');
          const text = new TextDecoder('utf-8', { fatal: true, ignoreBOM: true }).decode(
            await file.arrayBuffer()
          );
          additions.push({ path, text });
        } else {
          if (!file.size || file.size > 64 * MIB)
            throw new Error('Each asset must be nonempty and at most 64 MiB.');
          const hash = await sha256(file);
          additions.push({ path, sha256: hash });
          attachments.set(hash, file);
        }
      }
      if (this.destroy.destroyed) return;
      if (this.disabled() || initial !== this.project())
        throw new Error('Import cancelled because the editor changed. Try adding the files again.');
      const next = { ...initial, files: [...initial.files, ...additions] };
      if (!isProject(next)) throw new Error('Check paths and the 2 MiB total source limit.');
      this.publish({ project: next, attachments }, additions[0].path);
    } catch (error) {
      this.report(error);
    } finally {
      if (!this.destroy.destroyed) this.importing.set(false);
    }
  }
  private report(error: unknown): void {
    this.error.set(
      error instanceof Error ? error.message : 'Check the selected files and try again.'
    );
  }
}
