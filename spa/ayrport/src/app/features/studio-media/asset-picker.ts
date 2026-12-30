import { Component, computed, inject, input, output, signal, type OnInit } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { errorMessage } from '@jagveerllc/platform/http';
import { Library, type Asset, type AssetKind, type NewAsset, type SelectedAsset } from './library';
import { ProjectSources } from './project-sources';

/** A Library download must open on disk without access to this workspace. */
export async function downloadFile(library: Library, base: string, item: Asset) {
  const { file } = await library.read(base, item);
  if (item.kind === 'image' || item.kind === 'audio') return file;
  const sources = new ProjectSources(library, base, item);
  if (item.kind === 'graphics') {
    const { projectFile, readProject } = await import('../art-editor/art-files');
    return projectFile(await readProject(file, sources));
  }
  const { projectFile, readProject } = await import('../sound-editor/sound-files');
  return projectFile(await readProject(file, sources.audio));
}

export interface ProjectSave {
  build: () => File;
  dependencies: string[];
  name: string;
  previous?: Asset;
}

@Component({
  selector: 'app-asset-picker',
  imports: [FormsModule],
  templateUrl: './asset-picker.html',
})
export class AssetPicker implements OnInit {
  readonly base = input.required<string>();
  readonly kind = input<'image' | 'audio'>('image');
  readonly project = input<ProjectSave>();
  readonly selected = output<SelectedAsset>();
  readonly saved = output<{ asset: Asset; file: File }>();
  readonly busy = output<boolean>();
  protected readonly library = inject(Library);
  protected readonly search = signal('');
  protected readonly error = signal('');
  protected readonly status = signal('');
  protected readonly working = signal(false);
  protected readonly pending = signal<Asset | null>(null);
  protected readonly opened = signal<Asset | null>(null);
  protected readonly source = signal<File | 'project' | null>(null);
  protected name = '';
  protected rights = '';
  protected tags = '';
  protected revise = false;
  protected readonly format = computed<AssetKind>(() =>
    this.kind() === 'image' ? 'graphics' : 'sound'
  );
  protected readonly matches = computed(() => {
    const term = this.search().trim().toLowerCase();
    return this.library
      .latest()
      .filter(
        (a) =>
          (a.kind === this.kind() || a.kind === this.format()) &&
          [a.name, ...a.tags].some((t) => t.toLowerCase().includes(term))
      );
  });
  protected readonly versions = computed(() =>
    this.library
      .all()
      .filter((a) => a.assetId === this.opened()?.assetId)
      .sort((a, b) => b.version - a.version)
  );
  protected readonly uses = computed(() => {
    const references = new Set(this.versions().flatMap((a) => a.usedBy));
    return this.library
      .all()
      .filter((a) => references.has(a.id))
      .map((a) => a.name + ' v' + a.version);
  });
  protected readonly placements = computed(() => this.versions().flatMap((a) => a.titleUses ?? []));
  protected download(item: Asset) {
    void this.run(async () => {
      const file = await downloadFile(this.library, this.base(), item);
      const link = document.createElement('a');
      link.download = file.name;
      link.href = URL.createObjectURL(new Blob([file], { type: 'application/octet-stream' }));
      link.click();
      setTimeout(() => URL.revokeObjectURL(link.href), 30000);
    });
  }
  ngOnInit() {
    void this.refresh();
  }
  protected refresh() {
    return this.run(() => this.library.list(this.base()));
  }
  protected edit(file: File | 'project', previous?: Asset) {
    this.source.set(file);
    const item = file === 'project' ? this.project() : undefined;
    this.revise = !!previous;
    this.name = previous?.name ?? (file === 'project' ? (item?.name ?? '') : file.name);
    this.rights = previous?.rights ?? '';
    this.tags = previous?.tags.join(', ') ?? '';
  }
  protected async run(operation: () => Promise<void>) {
    if (this.working()) return;
    this.busy.emit(true);
    this.working.set(true);
    this.error.set('');
    this.status.set('');
    try {
      await operation();
    } catch (e) {
      this.error.set(e instanceof Error && !('status' in e) ? e.message : errorMessage(e));
    } finally {
      this.working.set(false);
      this.busy.emit(false);
    }
  }
  protected use(item: Asset) {
    void this.run(async () => this.selected.emit(await this.library.read(this.base(), item)));
  }
  protected remove(item: Asset) {
    void this.run(async () => {
      await this.library.remove(this.base(), item);
      this.opened.set(null);
      this.pending.set(null);
      this.status.set('Removed from the library.');
    });
  }
  protected save() {
    const source = this.source();
    if (!source) return;
    void this.run(async () => {
      const project = source === 'project' ? this.project() : undefined;
      const file = source === 'project' ? project!.build() : source;
      const body: NewAsset = {
        file,
        kind: project ? this.format() : this.kind(),
        name: this.name.trim(),
        tags: this.tags
          .split(',')
          .map((t) => t.trim())
          .filter(Boolean),
        rights: this.rights.trim(),
        previousId: this.revise ? project?.previous?.id : undefined,
        dependencies: project?.dependencies ?? [],
      };
      const asset = await this.library.save(this.base(), body);
      this.source.set(null);
      this.status.set('Saved ' + asset.name + ' · v' + asset.version);
      if (project) this.saved.emit({ asset, file });
    });
  }
}
