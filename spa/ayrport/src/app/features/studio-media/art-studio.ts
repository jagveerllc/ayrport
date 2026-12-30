import {
  Component,
  computed,
  ElementRef,
  inject,
  input,
  output,
  signal,
  viewChild,
  type AfterViewInit,
  type OnDestroy,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { trackUnsavedChanges } from '@jagveerllc/platform/ui';
import { ArtEditor, type ArtExport } from '../art-editor/art-editor';
import { AssetPicker } from './asset-picker';
import { Library, type Asset, type SelectedAsset } from './library';
import { ImageRequests } from './image-requests';
import { LayoutSuggestions } from './layout-suggestions';

@Component({
  selector: 'app-art-studio',
  imports: [FormsModule, ArtEditor, AssetPicker, ImageRequests, LayoutSuggestions],
  providers: [Library],
  templateUrl: './art-studio.html',
})
export class ArtStudio implements AfterViewInit, OnDestroy {
  protected readonly tabs = [
    { id: 'library', label: 'Library' },
    { id: 'assist', label: 'Layout suggestions' },
    { id: 'image', label: 'Generate image' },
  ] as const;
  readonly base = input.required<string>();
  readonly kind = input.required<string>();
  readonly destination = input.required<string>();
  readonly placed = output<ArtExport>();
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
  private readonly dependencies = signal<string[]>([]);
  protected readonly project = computed(() => ({
    build: () => this.editor().projectFile(),
    dependencies: this.dependencies(),
    previous: this.parent(),
    name: this.editor().sourceName() || 'Untitled artwork',
  }));
  protected readonly credits = signal<string[]>([]);
  protected alt = '';
  protected credit = '';
  private result?: ArtExport;
  protected readonly panel = signal<'library' | 'assist' | 'image' | null>(null);
  constructor() {
    trackUnsavedChanges(() => this.dirty() || this.busy());
  }
  ngAfterViewInit() {
    this.modal().nativeElement.showModal();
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
  protected replaced(){
    this.parent.set(undefined);
    this.dependencies.set([]);
    this.credits.set([]);
    this.replace.set(null);
  }
  protected save({ asset }: SelectedAsset) {
    this.parent.set(asset);
    this.dirty.set(false);
  }
  protected clearPreview() {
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
        this.dependencies.set(asset.dependencies);
        this.credits.set(
          this.library
            .all()
            .filter((a) => asset.dependencies.includes(a.id))
            .map((a) => a.rights)
        );
      } else {
        await this.editor().addImage(file, asset.rights);
        this.dependencies.update((ids) => [...new Set([...ids, asset.id])]);
        this.credits.update((items) => [...new Set([...items, asset.rights])]);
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
  protected review(result: ArtExport) {
    this.clearPreview();
    this.error.set('');
    if (
      result.file.type === 'image/svg+xml' &&
      ['Track cover', 'Logo'].includes(this.destination())
    ) {
      this.error.set('Export a still PNG for this destination.');
      return;
    }
    this.result = result;
    this.alt = result.alt;
    this.credit = result.credit;
    this.preview.set(URL.createObjectURL(result.file));
    this.modal().nativeElement.scrollTop = 0;
  }
  protected place() {
    if (this.result && this.alt.trim() && !this.busy()) {
      this.placed.emit({ ...this.result, alt: this.alt.trim(), credit: this.credit.trim() });
      this.closed.emit();
    }
  }
}
