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
import type { LegacyImages } from '../art-editor/art-files';
import { ProjectSources } from './project-sources';
import { trackUnsavedChanges } from '@jagveerllc/platform/ui';
import { Library, type Asset, type SelectedAsset } from './library';

interface PortableProject {
  projectFile(references?: Map<string, string>, legacy?: LegacyImages): File;
  importProject(file: File, sources?: ProjectSources): Promise<void>;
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
  private readonly legacy = signal<ProjectSources['legacy']>(undefined);
  private readonly retained = computed(() => {
    const legacy = this.legacy();
    if (!legacy) return;
    const images = this.sourceIds().filter((id) => legacy.images.has(id));
    return images.length ? { images, assets: legacy.assets } : undefined;
  });
  protected readonly dependencies = computed(() => {
    const ids = this.sourceIds();
    const active = new Map<string, Asset>();
    for (const id of ids) {
      const asset = this.origins().get(id);
      if (asset) active.set(asset.id, asset);
    }
    for (const asset of this.retained()?.assets ?? []) active.set(asset.id, asset);
    return [...active.values()];
  });
  protected readonly project = computed(() => ({
    build: () => {
      const sources = new Map<string, string>();
      for (const id of this.sourceIds()) {
        const pinned = this.origins().get(id);
        if (pinned) sources.set(id, pinned.id);
      }
      const legacy = this.retained();
      const file = this.editor().projectFile(
        sources,
        legacy && {
          images: legacy.images,
          versions: legacy.assets.map((a) => a.id),
        }
      );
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
    trackUnsavedChanges(() => this.hasUnsavedWork() || this.busy());
    afterRenderEffect(() => {
      const modal = this.modal().nativeElement;
      if (this.visible()) modal.showModal();
      else modal.close();
    });
  }
  ngOnDestroy() {
    this.clearPreview();
  }
  protected hasUnsavedWork() {
    return this.dirty();
  }
  protected close() {
    if (this.busy()) return;
    if (this.hasUnsavedWork() && !this.discard()) {
      this.discard.set(true);
      return;
    }
    this.closed.emit();
  }
  protected changed() {
    this.dirty.set(true);
    this.invalidate();
  }
  protected invalidate() {
    this.revision.update((n) => n + 1);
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
    if (asset.kind === this.projectKind && this.hasUnsavedWork() && !confirmed) {
      this.replace.set({ asset, file });
      return;
    }
    this.replace.set(null);
    await this.attempt(async () => {
      if (asset.kind === this.projectKind) {
        const sources = new ProjectSources(this.library, this.base(), asset);
        await this.editor().importProject(file, sources);
        this.legacy.set(sources.legacy);
        this.origins.set(sources.origins);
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
