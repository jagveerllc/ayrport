import {
  Directive,
  computed,
  ElementRef,
  inject,
  input,
  output,
  signal,
  viewChild,
  afterRenderEffect,
  type OnDestroy,
} from '@angular/core';
import type { LinkImage } from '../art-editor/art-files';
import type { LoadSource } from '../sound-editor/sound-files';
import { trackUnsavedChanges } from '@jagveerllc/platform/ui';
import { Library, type Asset, type SelectedAsset } from './library';

interface PortableProject {
  projectFile(references?: Map<string, string>): File;
  importProject(file: File, sources?: { audio: LoadSource; image: LinkImage }): Promise<void>;
  sourceName(): string;
}

/** A modal owns the lifetime of the editable project, independent of rendition uploads. */
@Directive()
export abstract class ProjectSession implements OnDestroy {
  protected abstract readonly editor: () => PortableProject;
  protected abstract sourceIds(): string[];
  protected abstract clearPreview(): void;
  protected abstract readonly projectKind: 'graphics' | 'sound';
  protected abstract add(asset: Asset, file: File): Promise<void>;
  protected abstract hidePanel(): void;
  readonly base = input.required<string>();
  readonly visible = input(true);
  readonly disabled = input(false);
  readonly closed = output<void>();
  protected readonly modal = viewChild.required<ElementRef<HTMLDialogElement>>('modal');
  private readonly library = inject(Library);
  protected readonly error = signal('');
  protected readonly panelBusy = signal(false);
  protected readonly opening = signal(false);
  protected readonly busy = computed(() => this.opening() || this.panelBusy());
  protected readonly preview = signal('');
  protected readonly discard = signal(false);
  protected readonly replace = signal<SelectedAsset | null>(null);
  protected readonly dirty = signal(false);
  protected readonly revision = signal(0);
  private readonly snapshots = new WeakMap<File, number>();
  protected readonly parent = signal<Asset | undefined>(undefined);
  private readonly origins = signal(new Map<string, Asset>());
  private readonly legacy = signal<{ images: Set<string>; assets: Asset[] } | undefined>(undefined);
  protected readonly dependencies = computed(() => {
    const ids = this.sourceIds();
    const active = new Map<string, Asset>();
    for (const id of ids) {
      const asset = this.origins().get(id);
      if (asset) active.set(asset.id, asset);
    }
    const legacy = this.legacy();
    if (legacy && ids.some((id) => legacy.images.has(id)))
      for (const asset of legacy.assets) active.set(asset.id, asset);
    return [...active.values()];
  });
  protected readonly project = computed(() => ({
    build: () => {
      const sources = new Map<string, string>();
      for (const id of this.sourceIds()) {
        const pinned = this.origins().get(id);
        if (pinned) sources.set(id, pinned.id);
      }
      const file = this.editor().projectFile(sources);
      this.snapshots.set(file, this.revision());
      return file;
    },
    dependencies: this.dependencies().map((asset) => asset.id),
    previous: this.parent(),
    name: this.editor().sourceName() || 'Untitled project',
  }));
  protected readonly credits = computed(() => [
    ...new Set([...this.dependencies(), this.parent()].map((a) => a?.rights).filter(Boolean)),
  ]);
  constructor() {
    trackUnsavedChanges(() => this.dirty() || this.busy());
    afterRenderEffect(() => {
      const modal = this.modal().nativeElement;
      if (this.visible()) modal.showModal();
      else modal.close();
    });
  }
  ngOnDestroy() {
    this.clearPreview();
  }
  protected close() {
    if (this.busy()) return;
    if (this.dirty() && !this.discard()) {
      this.discard.set(true);
      return;
    }
    this.closed.emit();
  }
  protected changed() {
    this.revision.update((n) => n + 1);
    this.dirty.set(true);
    this.discard.set(false);
    this.replace.set(null);
    this.clearPreview();
  }
  protected replaced() {
    this.parent.set(undefined);
    this.origins.set(new Map());
    this.legacy.set(undefined);
    this.replace.set(null);
  }
  protected save({ asset, file }: SelectedAsset) {
    // A local import may settle while the earlier snapshot is uploading.
    if (this.snapshots.get(file) !== this.revision()) return;
    this.parent.set(asset);
    this.dirty.set(false);
  }
  protected async use({ asset, file }: SelectedAsset, confirmed = false) {
    if (asset.kind === this.projectKind && this.dirty() && !confirmed) {
      this.replace.set({ asset, file });
      return;
    }
    this.replace.set(null);
    await this.attempt(async () => {
      if (asset.kind === this.projectKind) {
        const kind = asset.kind === 'sound' ? 'audio' : 'image';
        const references = this.library
          .all()
          .filter((a) => a.kind === kind && asset.dependencies.includes(a.id));
        const origins = new Map<string, Asset>();
        const pin = (versionId: string, sourceId: string) => {
          const pinned = references.find((a) => a.id === versionId);
          if (!pinned) throw new Error('A saved source is missing from this project.');
          origins.set(sourceId, pinned);
          return pinned;
        };
        await this.editor().importProject(file, {
          audio: async (versionId, id) =>
            (await this.library.read(this.base(), pin(versionId, id))).file,
          image: (versionId, id, digest) => {
            if (pin(versionId, id).sha256 !== digest)
              throw new Error('The saved picture could not be verified.');
          },
        });
        // Older artwork files recorded dependencies without linking them to images.
        // Keep these rights while any original remains, without guessing links from pixels.
        const linked = new Set(origins.values());
        const assets = references.filter((a) => !linked.has(a));
        const images = new Set(this.sourceIds().filter((id) => !origins.has(id)));
        this.legacy.set(kind === 'image' && assets.length ? { images, assets } : undefined);
        this.origins.set(origins);
        this.parent.set(asset);
        this.dirty.set(false);
        this.clearPreview();
      } else await this.add(asset, file);
      this.hidePanel();
    });
  }
  protected remember(id: string, asset: Asset) {
    this.origins.update((map) => new Map(map).set(id, asset));
  }
  protected async attempt(fn: () => Promise<void>) {
    this.error.set('');
    this.opening.set(true);
    try {
      await fn();
    } catch (error) {
      this.error.set(error instanceof Error ? error.message : 'Unable to open the file.');
    } finally {
      this.opening.set(false);
    }
  }
}
