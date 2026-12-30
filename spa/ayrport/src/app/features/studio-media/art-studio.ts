import { Component, computed, input, output, signal, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ProjectSession } from './project-session';
import { ArtEditor, type ArtExport } from '../art-editor/art-editor';
import { AssetPicker } from './asset-picker';
import { Library, type Asset } from './library';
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
export class ArtStudio extends ProjectSession {
  protected readonly tabs = [
    { id: 'library', label: 'Library' },
    { id: 'assist', label: 'Layout suggestions' },
    { id: 'image', label: 'Generate image' },
  ] as const;
  readonly kind = input.required<string>();
  readonly destination = input.required<string>();
  readonly placed = output<ArtPlacement>();
  readonly pictures = input<string[]>([]);
  readonly full = input(false);
  protected replaceId = '';
  protected readonly editor = viewChild.required(ArtEditor);
  protected readonly poster = signal('');
  protected readonly animate = signal(false);
  protected readonly captioned = computed(
    () => !['Logo', 'Story scene'].includes(this.destination())
  );
  protected alt = '';
  protected credit = '';
  private result?: ArtExport;
  protected readonly panel = signal<'library' | 'assist' | 'image' | null>(null);
  protected clearPreview() {
    if (this.poster()) URL.revokeObjectURL(this.poster());
    this.poster.set('');
    this.animate.set(false);
    if (this.preview()) URL.revokeObjectURL(this.preview());
    this.preview.set('');
    this.result = undefined;
  }
  protected readonly projectKind = 'graphics';
  protected override hasUnsavedWork() {
    return this.dirty() || this.editor().hasPath();
  }
  protected sourceIds() {
    return this.editor().originalIds();
  }
  protected hidePanel() {
    this.panel.set(null);
  }
  protected async add(asset: Asset, file: File) {
    if (file.type === 'image/svg+xml') {
      this.review({ file, width: 0, height: 0, credit: '', alt: '' }, asset);
    } else this.remember(await this.editor().addImage(file), asset);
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
