import { ArtButton } from '../studio-media/art-button';
import type { ArtPlacement } from '../studio-media/art-studio';
import { HttpClient } from '@angular/common/http';
import {
  Component,
  OnDestroy,
  OnInit,
  computed,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { ToastService } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import type { MediaKind } from '@/features/games/game-media';
import { type MediaLimits, type StudioMedia, inFlight, maxSvgKiB } from './studio-media';

const ACCEPTED_TYPES = ['image/png', 'image/jpeg', 'image/webp'];
const ACCEPTED_EXTENSIONS = /\.(png|jpe?g|webp)$/i;
const isSvg = (file: File): boolean => file.type === 'image/svg+xml' || /\.svg$/i.test(file.name);

/** Adds an image to a title's logo or gallery. The server checks and converts it afterwards. */
@Component({
  selector: 'app-studio-media-upload',
  imports: [FormsModule, ArtButton],
  template: `
    <form class="mt-6 border-t border-line pt-6" (ngSubmit)="upload()">
      <h3 class="text-sm font-semibold text-fg">Add an image</h3>
      <label for="media-kind" class="mt-4 block text-sm font-medium text-fg">Type</label>
      <select
        id="media-kind"
        name="kind"
        class="mt-2 select"
        [(ngModel)]="kind"
        (ngModelChange)="kindChosen()"
      >
        <option value="screenshot">
          {{ story() ? 'Scene still' : 'Gameplay screenshot' }}
        </option>
        <option value="illustration">
          {{ story() ? 'Illustration or cover' : 'Illustration' }}
        </option>
        <option value="logo">Logo{{ hasLogo() ? ' (replaces the current one)' : '' }}</option>
      </select>
      <app-art-button
        [base]="base().slice(0, -6)"
        [kind]="story() ? 'story' : 'game'"
        [destination]="kind === 'logo' ? 'Logo' : 'Gallery'"
        [disabled]="!!blockedReason() || uploading()"
        (placed)="useArt($event)"
      />
      <label for="media-file" class="mt-4 block text-sm font-medium text-fg">Image</label>
      <input
        id="media-file"
        type="file"
        [accept]="
          'image/png,image/jpeg,image/webp' + (kind === 'logo' ? '' : ',image/svg+xml,.svg')
        "
        (change)="chooseFile($event)"
        class="mt-2 block w-full text-sm text-fg-2 file:mr-4 file:rounded-full file:border-0 file:bg-surface-2 file:px-4 file:py-2 file:text-fg"
      />
      <p class="mt-2 text-xs text-fg-3">
        PNG, JPEG or WebP, up to {{ limits().maxBytes / 1048576 }} MiB and
        {{ limits().maxSide }} pixels on a side.
        @if (kind === 'logo') {
          Logos are cropped to a square.
        } @else {
          Or an SVG drawing of up to {{ maxSvgKiB(limits()) }} KiB, without scripts, text or linked
          files.
        }
      </p>
      @if (previewUrl(); as url) {
        <img
          [src]="url"
          alt="The chosen image"
          class="mt-3 max-h-40 rounded-md border border-line"
        />
      }
      <label for="media-alt" class="mt-4 block text-sm font-medium text-fg">Alt text</label>
      <input
        id="media-alt"
        name="altText"
        class="mt-2 input"
        required
        [maxlength]="limits().maxAltText"
        [(ngModel)]="altText"
        aria-describedby="media-alt-help"
      />
      <p id="media-alt-help" class="mt-1 text-xs text-fg-3">
        Describe what the image shows, for people who can’t see it.
        {{ altText.length }}/{{ limits().maxAltText }}
      </p>
      @if (kind !== 'logo') {
        <label for="media-caption" class="mt-4 block text-sm font-medium text-fg"
          >Caption (optional)</label
        >
        <input
          id="media-caption"
          name="caption"
          class="mt-2 input"
          [maxlength]="limits().maxCaption"
          [(ngModel)]="caption"
        />
      }
      @if (blockedReason(); as reason) {
        <p class="mt-4 text-sm text-fg-2">{{ reason }}</p>
      }
      @if (error()) {
        <p class="mt-4 text-sm text-danger-fg" role="alert">{{ error() }}</p>
      }
      <button
        type="submit"
        class="btn btn-primary mt-5"
        [disabled]="!canSubmit()"
        data-testid="media-upload"
      >
        {{ uploading() ? 'Uploading…' : 'Upload image' }}
      </button>
    </form>
  `,
})
export class StudioMediaUploadComponent implements OnInit, OnDestroy {
  private readonly http = inject(HttpClient);
  private readonly toast = inject(ToastService);
  /** `/api/workspaces/{workspaceId}/games/{gameId}/media`. */
  readonly base = input.required<string>();
  /** The images there are, for what still fits. */
  readonly items = input.required<StudioMedia[]>();
  readonly limits = input.required<MediaLimits>();
  readonly story = input(false);
  readonly canEdit = input(false);
  readonly uploaded = output<StudioMedia>();

  protected readonly maxSvgKiB = maxSvgKiB;
  protected readonly error = signal('');
  protected readonly uploading = signal(false);
  protected readonly selectedFile = signal<File | null>(null);
  protected readonly previewUrl = signal<string | null>(null);
  protected readonly hasLogo = computed(() => this.items().some((item) => item.kind === 'logo'));
  protected kind: MediaKind = 'screenshot';
  protected altText = '';
  protected caption = '';
  private fileInput: HTMLInputElement | null = null;
  private destroyed = false;

  ngOnInit(): void {
    if (this.story()) this.kind = 'illustration';
  }

  ngOnDestroy(): void {
    this.destroyed = true;
    this.setPreview(null);
  }

  hasEdits(): boolean {
    return !!(this.selectedFile() || this.altText || this.caption);
  }

  /** Why the chosen type can't be uploaded now, if it can't. */
  protected blockedReason(): string | null {
    if (!this.canEdit()) return 'Images can’t change right now.';
    if (this.kind === 'logo') {
      return this.items().some((item) => item.kind === 'logo' && inFlight(item))
        ? 'A new logo is still being processed.'
        : null;
    }
    const counted = this.items().filter(
      (item) => item.kind !== 'logo' && item.status !== 'Failed'
    ).length;
    return counted >= this.limits().maxGalleryImages
      ? `The gallery is full (${this.limits().maxGalleryImages} images). Remove one to add another.`
      : null;
  }

  protected canSubmit(): boolean {
    return (
      !!this.selectedFile() &&
      !!this.altText.trim() &&
      this.altText.trim().length <= this.limits().maxAltText &&
      this.caption.trim().length <= this.limits().maxCaption &&
      !this.uploading() &&
      !this.blockedReason()
    );
  }

  private origins: string[] = [];
  protected useArt({ file, alt, credit, sources }: ArtPlacement) {
    this.origins = sources;
    this.take(file);
    if (this.selectedFile()) {
      if (this.fileInput) this.fileInput.value = '';
      this.altText = alt;
      this.caption = credit;
    }
  }

  protected chooseFile(event: Event): void {
    this.origins = [];
    this.fileInput = event.target as HTMLInputElement;
    this.take(this.fileInput.files?.[0] ?? null);
  }

  /** A drawing that was chosen for the gallery can't be the logo. */
  protected kindChosen(): void {
    this.error.set('');
    const file = this.selectedFile();
    if (file) this.take(file);
  }

  private take(file: File | null): void {
    const problem = file && this.problemWith(file);
    this.error.set(problem ?? '');
    this.selectedFile.set(problem ? null : file);
    this.setPreview(file && !problem ? URL.createObjectURL(file) : null);
    if (problem && this.fileInput) this.fileInput.value = '';
  }

  private problemWith(file: File): string | null {
    const svg = isSvg(file);
    if (svg && this.kind === 'logo') return 'Choose a PNG, JPEG or WebP image for the logo.';
    if (
      !svg &&
      !(file.type ? ACCEPTED_TYPES.includes(file.type) : ACCEPTED_EXTENSIONS.test(file.name))
    )
      return this.kind === 'logo'
        ? 'Choose a PNG, JPEG or WebP image.'
        : 'Choose a PNG, JPEG, WebP or SVG image.';
    if (file.size === 0) return 'This file is empty. Choose another.';
    if (svg && file.size > maxSvgKiB(this.limits()) * 1024)
      return `Choose an SVG drawing of at most ${maxSvgKiB(this.limits())} KiB.`;
    if (file.size > this.limits().maxBytes)
      return `Choose an image of at most ${this.limits().maxBytes / 1048576} MiB.`;
    return null;
  }

  protected async upload(): Promise<void> {
    const file = this.selectedFile();
    if (!file || !this.canSubmit()) return;
    this.uploading.set(true);
    this.error.set('');
    const form = new FormData();
    form.append('file', file, file.name);
    form.append('kind', this.kind);
    if (this.origins.length) form.append('assetVersionIds', this.origins.join(','));
    form.append('altText', this.altText.trim());
    if (this.kind !== 'logo' && this.caption.trim()) form.append('caption', this.caption.trim());
    try {
      const item = await firstValueFrom(
        this.http.post<StudioMedia>(this.base(), form, inlineErrors())
      );
      if (this.destroyed) return;
      this.selectedFile.set(null);
      this.setPreview(null);
      if (this.fileInput) this.fileInput.value = '';
      this.altText = '';
      this.caption = '';
      this.toast.info('Image uploaded. It appears once it has been checked.');
      this.uploaded.emit(item);
    } catch (error) {
      this.error.set(errorMessage(error));
    } finally {
      this.uploading.set(false);
    }
  }

  private setPreview(url: string | null): void {
    const previous = this.previewUrl();
    if (previous) URL.revokeObjectURL(previous);
    this.previewUrl.set(url);
  }
}
