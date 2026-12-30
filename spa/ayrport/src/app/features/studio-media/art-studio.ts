import {
  Component,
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
import { FormsModule } from '@angular/forms';
import { trackUnsavedChanges } from '@jagveerllc/platform/ui';
import { ArtEditor, type ArtExport } from '../art-editor/art-editor';
import { AssetPicker } from './asset-picker';
import { Library, type Asset, type SelectedAsset } from './library';
import { ImageRequests } from './image-requests';
import { LayoutSuggestions } from './layout-suggestions';

export interface ArtPlacement extends ArtExport {
  sources: string[];
  replaceId: string;
}

export function placementIssue(file: File, width: number, height: number, target: string) {
  if (file.type === 'image/svg+xml') {
    if (['Track cover', 'Logo'].includes(target)) return 'Export a still PNG for this destination.';
    if (file.size > 512 * 1024) return 'Keep an animation within 512 KiB.';
    return '';
  }
  if (file.size > 16 * 1024 * 1024) return 'Reduce this image to 16 MiB or smaller.';
  const short = Math.min(width, height);
  if (target === 'Logo' && short < 128) return 'A logo needs at least 128 pixels on each side.';
  if (
    target !== 'Logo' &&
    target !== 'Story scene' &&
    (short < 180 || Math.max(width, height) < 320)
  )
    return 'Use at least 320 pixels on the longer side and 180 on the shorter side.';
  return '';
}

@Component({
  selector: 'app-art-studio',
  imports: [FormsModule, ArtEditor, AssetPicker, ImageRequests, LayoutSuggestions],
  providers: [Library],
  templateUrl: './art-studio.html',
})
export class ArtStudio implements OnDestroy {
  protected readonly tabs = [
    { id: 'library', label: 'Library' },
    { id: 'assist', label: 'Layout suggestions' },
    { id: 'image', label: 'Generate image' },
  ] as const;
  readonly base = input.required<string>();
  readonly kind = input.required<string>();
  readonly destination = input.required<string>();
  readonly placed = output<ArtPlacement>();
  readonly visible = input(true);
  readonly disabled = input(false);
  readonly pictures = input<string[]>([]);
  readonly full = input(false);
  protected replaceId = '';
  readonly closed = output<void>();
  private readonly modal = viewChild.required<ElementRef<HTMLDialogElement>>('modal');
  protected readonly editor = viewChild.required(ArtEditor);
  private readonly library = inject(Library);
  protected readonly error = signal('');
  protected readonly busy = signal(false);
  protected readonly preview = signal('');
  protected readonly discard = signal(false);
  protected readonly replace = signal<SelectedAsset | null>(null);
  protected readonly dirty = signal(false);
  protected readonly revision = signal(0);
  private readonly parent = signal<Asset | undefined>(undefined);
  private readonly origins = signal(new Map<string, Asset[]>());
  private readonly dependencies = computed(() =>
    Array.from(
      new Set(
        this.editor()
          .originalIds()
          .flatMap((id) => this.origins().get(id) ?? [])
      )
    )
  );
  protected readonly poster = signal('');
  protected readonly animate = signal(false);
  protected readonly captioned = computed(
    () => !['Logo', 'Story scene'].includes(this.destination())
  );
  protected readonly project = computed(() => ({
    build: () => this.editor().projectFile(),
    dependencies: this.dependencies().map((asset) => asset.id),
    previous: this.parent(),
    name: this.editor().sourceName() || 'Untitled artwork',
  }));
  protected readonly credits = computed(() => [
    ...new Set([...this.dependencies(), this.parent()].map((a) => a?.rights).filter(Boolean)),
  ]);
  protected alt = '';
  protected credit = '';
  private result?: ArtExport;
  protected readonly panel = signal<'library' | 'assist' | 'image' | null>(null);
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
  protected clearPreview() {
    if (this.poster()) URL.revokeObjectURL(this.poster());
    this.poster.set('');
    this.animate.set(false);
    if (this.preview()) URL.revokeObjectURL(this.preview());
    this.preview.set('');
    this.result = undefined;
  }
  protected async use({ asset, file }: SelectedAsset, confirmed = false) {
    if (asset.kind === 'graphics' && this.dirty() && !confirmed) {
      this.replace.set({ asset, file });
      return;
    }
    this.replace.set(null);
    await this.attempt(async () => {
      if (asset.kind === 'graphics') {
        await this.editor().importProject(file);
        this.parent.set(asset);
        this.dirty.set(false);
        this.clearPreview();
        // Reconnect private library references by content. Portable projects contain no workspace IDs.
        const references = this.library.all().filter((a) => asset.dependencies.includes(a.id));
        const origins = new Map<string, Asset[]>();
        for (const id of this.editor().originalIds()) {
          const digest = await sha256(new Blob([this.editor().originalBytes(id)]));
          origins.set(
            id,
            references.filter((a) => a.sha256 === digest)
          );
        }
        this.origins.set(origins);
      } else if (file.type === 'image/svg+xml') {
        this.review({ file, width: 0, height: 0, credit: '', alt: '' }, asset);
      } else {
        const id = await this.editor().addImage(file);
        this.origins.update((map) => new Map(map).set(id, [asset]));
      }
      this.panel.set(null);
    });
  }
  protected async attempt(fn: () => Promise<void>) {
    this.error.set('');
    this.busy.set(true);
    try {
      await fn();
    } catch (error) {
      this.error.set(error instanceof Error ? error.message : 'Unable to open the file.');
    } finally {
      this.busy.set(false);
    }
  }
  protected readonly direct = signal<Asset | undefined>(undefined);
  protected review(result: ArtExport, direct?: Asset) {
    this.clearPreview();
    this.error.set(placementIssue(result.file, result.width, result.height, this.destination()));
    if (this.error()) return;
    this.direct.set(direct);
    if (result.poster) this.poster.set(URL.createObjectURL(result.poster));
    this.replaceId = '';
    this.result = result;
    this.alt = result.alt;
    this.credit = result.credit;
    this.preview.set(URL.createObjectURL(result.file));
    this.modal().nativeElement.scrollTop = 0;
  }
  protected place() {
    if (!this.result || !this.alt.trim() || this.busy() || this.disabled()) return;
    const items = this.direct() ? [this.direct()] : [this.parent(), ...this.dependencies()];
    const sources = [...new Set(items.flatMap((a) => (a ? [a.id] : [])))];
    const result = {
      ...this.result,
      replaceId: this.replaceId,
      alt: this.alt.trim(),
      credit: this.captioned() ? this.credit.trim() : '',
      sources,
    };
    this.clearPreview();
    this.panel.set(null);
    this.placed.emit(result);
  }
}
