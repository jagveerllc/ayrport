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
import { sha256 } from '@/shared/utils/sha256';
import { trackUnsavedChanges } from '@jagveerllc/platform/ui';
import { Library, type Asset, type SelectedAsset } from './library';

interface PortableProject {
  projectFile(references?: Map<string, string>): File;
  importProject(file: File, load?: (id: string) => Promise<File>): Promise<void>;
  sourceName(): string;
}

/** A modal owns the lifetime of the editable project, independent of rendition uploads. */
@Directive()
export abstract class ProjectSession implements OnDestroy {
  protected abstract readonly editor: () => PortableProject;
  protected abstract sourceIds(): string[];
  protected abstract bytes(id: string): Uint8Array<ArrayBuffer>;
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
  protected readonly parent = signal<Asset | undefined>(undefined);
  private readonly origins = signal(new Map<string, Asset[]>());
  protected readonly dependencies = computed(() =>
    Array.from(new Set(this.sourceIds().flatMap((id) => this.origins().get(id) ?? [])))
  );
  protected readonly project = computed(() => ({
    build: () => {
      const sources = new Map<string, string>();
      for (const id of this.sourceIds()) {
        const pinned = this.origins().get(id)?.[0];
        if (pinned) sources.set(id, pinned.id);
      }
      return this.editor().projectFile(sources);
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
    this.clearPreview();
  }
  protected replaced() {
    this.parent.set(undefined);
    this.origins.set(new Map());
    this.replace.set(null);
  }
  protected save({ asset }: SelectedAsset) {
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
        const references = this.library.all().filter((a) => asset.dependencies.includes(a.id));
        await this.editor().importProject(file, async (id) => {
          const pinned = references.find((a) => a.id === id && a.kind === 'audio');
          if (!pinned) throw new Error('The saved recording is missing from this project.');
          return (await this.library.read(this.base(), pinned)).file;
        });
        this.parent.set(asset);
        this.dirty.set(false);
        this.clearPreview();
        // Reconnect private library references by content. Portable projects contain no workspace IDs.
        const origins = new Map<string, Asset[]>();
        for (const id of this.sourceIds()) {
          const digest = await sha256(new Blob([this.bytes(id)]));
          origins.set(
            id,
            references.filter((a) => a.sha256 === digest)
          );
        }
        this.origins.set(origins);
      } else await this.add(asset, file);
      this.hidePanel();
    });
  }
  protected remember(id: string, asset: Asset) {
    this.origins.update((map) => new Map(map).set(id, [asset]));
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
