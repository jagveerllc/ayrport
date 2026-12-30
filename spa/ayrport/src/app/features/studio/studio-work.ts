import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  Component,
  OnDestroy,
  computed,
  effect,
  inject,
  input,
  signal,
  untracked,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { errorMessage, inlineErrors, problemCode } from '@jagveerllc/platform/http';
import { ConfirmDialogComponent } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import { MediaSrcDirective } from '@/features/games/game-media';
import { poll } from '@/shared/utils/poll';
import { type StudioGame, WORDS } from './studio-game';
import {
  DEFAULT_MEDIA_LIMITS,
  type MediaLimits,
  type StudioMedia,
  type StudioMediaList,
  maxSvgKiB,
  processingErrorMessage,
} from './studio-media';
import type { StudioReleasesComponent } from './studio-releases';

/** What a version of a poem, graphic or track holds. */
interface Edition {
  text: string | null;
  excerpt: string | null;
  direction: 'auto' | 'ltr' | 'rtl';
  mediaIds: string[];
  coverIndex: number;
  allowDownload: boolean;
  audioId: string | null;
  clipAudioId: string | null;
  lyrics: string | null;
}
const EMPTY: Edition = {
  text: null,
  excerpt: null,
  direction: 'auto',
  mediaIds: [],
  coverIndex: 0,
  allowDownload: false,
  audioId: null,
  clipAudioId: null,
  lyrics: null,
};
/** A picture that was chosen and isn't uploaded yet. */
interface Picture {
  file: File;
  alt: string;
  caption: string;
}
interface Upload {
  id: string;
  status: string;
  clipAudioId?: string;
  /** Why it failed. */
  errorCode?: string | null;
}

const isSvg = (file: File): boolean => file.type === 'image/svg+xml' || /[.]svg$/i.test(file.name);

/**
 * Where a poem is written and a graphic or track is put together. Saving makes a version of it and uploads what was chosen
 * first. The page has the button.
 */
@Component({
  selector: 'app-studio-work',
  imports: [ConfirmDialogComponent, FormsModule, MediaSrcDirective],
  templateUrl: './studio-work.html',
})
export class StudioWorkComponent implements OnDestroy {
  readonly base = input.required<string>();
  readonly game = input.required<StudioGame>();
  readonly releases = input.required<StudioReleasesComponent>();

  private readonly http = inject(HttpClient);
  protected readonly edition = signal<Edition>(EMPTY);
  /** The version that is in the editor. */
  readonly open = signal<string | null>(null);
  /** What is happening, in words. */
  readonly busy = signal('');
  protected readonly error = signal('');
  protected readonly notice = signal('');
  protected readonly media = signal<StudioMedia[]>([]);
  protected readonly limits = signal<MediaLimits>(DEFAULT_MEDIA_LIMITS);
  protected readonly pending = signal<Picture[]>([]);
  protected readonly recording = signal<File | null>(null);
  protected readonly sample = signal(false);
  protected readonly start = signal(0);
  protected readonly length = signal(15);
  protected readonly confirmDelete = signal<StudioMedia | null>(null);
  protected readonly kind = computed(() => this.game().kind);
  protected readonly words = computed(() => WORDS[this.kind()]);
  protected readonly svgKiB = computed(() => maxSvgKiB(this.limits()));
  protected readonly unused = computed(() =>
    this.media().filter(
      ({ id, status }) => status === 'Ready' && !this.edition().mediaIds.includes(id)
    )
  );
  private readonly before = signal<Edition>(EMPTY);
  /** The versions were read, so nothing takes the place of what is written from here on. */
  readonly ready = signal(false);
  private alive = true;

  /** It has something that no version has. */
  readonly hasEdits = computed(
    () =>
      JSON.stringify(this.edition()) !== JSON.stringify(this.before()) ||
      !!this.pending().length ||
      !!this.recording()
  );
  protected readonly undescribed = computed(() => this.pending().some(({ alt }) => !alt.trim()));
  /** Why it can't be saved, or nothing. */
  readonly issue = computed(() => {
    const { text, audioId, mediaIds } = this.edition();
    if (this.undescribed()) return 'Describe each picture you chose.';
    switch (this.kind()) {
      case 'poem':
        return text?.trim() ? '' : 'Write the poem first.';
      case 'track':
        return audioId || this.recording() ? '' : 'Choose the recording first.';
      default:
        return mediaIds.length || this.pending().length ? '' : 'Add a graphic first.';
    }
  });
  /** What the free part still misses before it can be sold. */
  readonly freePart = computed(() => {
    const { mediaIds, coverIndex, audioId, clipAudioId, excerpt, text } = this.edition();
    switch (this.kind()) {
      case 'image':
        return mediaIds.length + this.pending().length > 1 && coverIndex === 0
          ? ''
          : 'The first graphic stays free as the cover. Put the cover first and add at least one more for buyers.';
      case 'track':
        return (this.recording() ? this.sample() : !audioId || clipAudioId)
          ? ''
          : 'A short sample stays free. Choose the recording again and turn on “Cut a sample”.';
      default:
        return excerpt?.trim() && excerpt.trim() === text?.trim()
          ? 'The excerpt is the whole poem. Shorten it, or leave it empty.'
          : '';
    }
  });
  /** How many more pictures this version takes. */
  protected readonly room = computed(() =>
    this.kind() === 'image' ? this.limits().maxGalleryImages - this.edition().mediaIds.length : 1
  );
  /** The service keeps room for a second full set while an earlier version still uses the first. */
  protected readonly uploads = computed(() => {
    if (this.kind() !== 'image') return this.room();
    const used = this.media().filter((item) => item.status !== 'Failed').length;
    return Math.max(0, Math.min(this.room(), 2 * this.limits().maxGalleryImages - used));
  });

  constructor() {
    effect(() => {
      if (this.releases().loading() || this.ready()) return;
      const [newest] = this.releases().releases();
      untracked(() => {
        this.ready.set(true);
        if (this.kind() !== 'poem') void this.run('', () => this.readMedia());
        if (newest) void this.show(newest.id);
      });
    });
  }

  ngOnDestroy(): void {
    this.alive = false;
  }

  protected patch(change: Partial<Edition>): void {
    this.edition.update((edition) => ({ ...edition, ...change }));
  }

  /** Puts a version in the editor, over what is there. */
  show(release: string): Promise<boolean> {
    return this.run('Opening…', async () => {
      const { edition } = await this.get<{ edition: Edition }>(
        `/api/works/${encodeURIComponent(this.game().id)}?preview=true&releaseId=${encodeURIComponent(release)}`
      );
      if (!this.alive) return;
      const kept = Object.fromEntries(
        (Object.keys(EMPTY) as (keyof Edition)[]).map((key) => [key, edition[key] ?? EMPTY[key]])
      ) as unknown as Edition;
      this.edition.set(kept);
      this.before.set(kept);
      this.pending.set([]);
      this.recording.set(null);
      this.open.set(release);
    });
  }

  /** Uploads what was chosen and saves everything as a new version. Null when it wasn't saved. */
  async save(): Promise<string | null> {
    if (this.issue()) return null;
    let release: string | null = null;
    await this.run('Saving…', async () => {
      if (this.recording()) await this.sendRecording();
      if (this.pending().length) await this.sendPictures();
      this.busy.set('Saving…');
      const edition = this.edition();
      const { releaseId } = await firstValueFrom(
        this.http.post<{ releaseId: string }>(this.base() + '/editions', edition, inlineErrors())
      );
      this.before.set(edition);
      this.open.set(releaseId);
      release = releaseId;
    });
    return release;
  }

  private async run(message: string, action: () => Promise<void>): Promise<boolean> {
    if (!this.alive || this.busy()) return false;
    this.busy.set(message);
    this.notice.set('');
    this.error.set('');
    try {
      await action();
      return true;
    } catch (error) {
      if (this.alive)
        this.error.set(
          error instanceof HttpErrorResponse
            ? errorMessage(error)
            : error instanceof Error
              ? error.message
              : 'Something went wrong. Please try again.'
        );
      return false;
    } finally {
      this.busy.set('');
    }
  }
  private get<T>(url: string): Promise<T> {
    return firstValueFrom(this.http.get<T>(url, inlineErrors()));
  }
  private async readMedia(): Promise<void> {
    const { items, limits } = await this.get<StudioMediaList>(this.base() + '/media');
    if (!this.alive) return;
    this.media.set(items);
    this.limits.set({ ...DEFAULT_MEDIA_LIMITS, ...limits });
  }

  protected image(id: string): StudioMedia | undefined {
    return this.media().find((item) => item.id === id);
  }
  protected add(id: string): void {
    const { mediaIds } = this.edition();
    if (mediaIds.includes(id)) return;
    if (this.kind() === 'track') this.patch({ mediaIds: [id] });
    else if (this.room() > 0) this.patch({ mediaIds: [...mediaIds, id] });
  }
  /** Moves a picture, or with no offset takes it out. The cover stays the same picture. */
  protected move(index: number, offset: number): void {
    const { mediaIds, coverIndex } = this.edition();
    const ids = [...mediaIds];
    const [id] = ids.splice(index, 1);
    if (offset) ids.splice(index + offset, 0, id);
    this.patch({ mediaIds: ids, coverIndex: Math.max(0, ids.indexOf(mediaIds[coverIndex])) });
  }

  protected deleteUnused(asset: StudioMedia): void {
    void this.run('Deleting the file…', async () => {
      try {
        await firstValueFrom(
          this.http.delete(this.base() + '/media/' + encodeURIComponent(asset.id), inlineErrors())
        );
      } catch (error) {
        throw problemCode(error) === 'game-conflict'
          ? new Error('A saved version may use this file. Delete that version first.', {
              cause: error,
            })
          : error;
      } finally {
        this.confirmDelete.set(null);
      }
      await this.readMedia();
      this.notice.set('The file is deleted.');
    });
  }

  protected choose(field: HTMLInputElement): void {
    const files = Array.from(field.files ?? []);
    field.value = '';
    this.notice.set('');
    this.error.set('');
    if (files.length > this.uploads() - this.pending().length) {
      this.error.set(
        this.uploads() === this.room()
          ? 'Choose fewer files, or take some out of this version first.'
          : 'Choose fewer files, or delete unused files first.'
      );
      return;
    }
    const wrong = files.map((file) => this.refusal(file)).find(Boolean);
    if (wrong) this.error.set(wrong);
    else
      this.pending.update((pictures) => [
        ...pictures,
        ...files.map((file) => ({ file, alt: '', caption: '' })),
      ]);
  }
  private refusal(file: File): string {
    if (isSvg(file) && this.kind() !== 'image') return 'Choose a PNG, JPEG or WebP cover.';
    if (
      !isSvg(file) &&
      !/^image\/(png|jpeg|webp)$/.test(file.type) &&
      !/[.](png|jpe?g|webp)$/i.test(file.name)
    )
      return `${file.name} is not a PNG, JPEG, WebP${this.kind() === 'image' ? ' or SVG' : ''} picture.`;
    const [limit, size] = isSvg(file)
      ? [this.svgKiB() * 1024, `${this.svgKiB()} KiB`]
      : [this.limits().maxBytes, `${this.limits().maxBytes / 1048576} MiB`];
    return file.size && file.size <= limit
      ? ''
      : `Check the size of ${file.name}. Choose a file with something in it, up to ${size}.`;
  }
  protected describe(picture: Picture, change: Partial<Picture>): void {
    this.pending.update((pictures) =>
      pictures.map((other) => (other === picture ? { ...other, ...change } : other))
    );
  }
  protected forget(picture: Picture): void {
    this.pending.update((pictures) => pictures.filter((other) => other !== picture));
  }

  /** Uploads the pictures now, so that they can be put in order before the version is saved. */
  protected uploadPictures(): void {
    if (this.undescribed()) return;
    void this.run('Uploading…', () => this.sendPictures());
  }
  private async sendPictures(): Promise<void> {
    const total = this.pending().length;
    // A picture leaves the queue once it is in the version, so what worked is kept when a later one fails.
    while (this.alive && this.pending().length) {
      const [picture] = this.pending();
      const step = total > 1 ? ` ${1 + total - this.pending().length} of ${total}` : '';
      const form = new FormData();
      form.set('file', picture.file);
      form.set('kind', 'illustration');
      form.set('altText', picture.alt.trim());
      if (picture.caption.trim()) form.set('caption', picture.caption.trim());
      const { id } = await this.send('/media', form, step, isSvg(picture.file));
      await this.readMedia();
      this.add(id);
      this.pending.update(([, ...rest]) => rest);
    }
  }

  protected uploadRecording(): void {
    void this.run('Uploading…', () => this.sendRecording());
  }
  private async sendRecording(): Promise<void> {
    const [file, start, length] = [this.recording()!, this.start(), this.length()];
    if (
      this.sample() &&
      !(
        Number.isInteger(start) &&
        start >= 0 &&
        Number.isInteger(length) &&
        length >= 5 &&
        length <= 30
      )
    )
      throw new Error('A sample starts at a whole second and is 5 to 30 seconds long.');
    const query = this.sample() ? `?clipStartSeconds=${start}&clipDurationSeconds=${length}` : '';
    const { id, clipAudioId } = await this.send('/audio' + query, file);
    this.patch({ audioId: id, clipAudioId: clipAudioId ?? null });
    this.recording.set(null);
    this.sample.set(false);
  }

  /** Uploads one file and waits until it is checked. */
  private async send(path: string, body: File | FormData, step = '', svg = false): Promise<Upload> {
    this.busy.set(`Uploading${step}…`);
    const uploaded = await firstValueFrom(
      this.http.post<Upload>(this.base() + path, body, {
        ...inlineErrors(),
        ...(body instanceof File && {
          headers: { 'Content-Type': /[.]wav$/i.test(body.name) ? 'audio/wav' : 'audio/mpeg' },
        }),
      })
    );
    this.busy.set(`Checking${step}…`);
    const checked = await poll(
      () => this.get<Upload>(`${this.base()}${path.split('?')[0]}/${uploaded.id}`),
      ({ status }) => status === 'Ready' || status === 'Failed',
      { deadlineMs: 5 * 60 * 1000, active: () => this.alive }
    );
    if (!checked) throw new Error('The upload is still being checked. Try again later.');
    if (checked.status === 'Failed') {
      const code = checked.errorCode ?? null;
      throw new Error(
        svg && code?.includes('image')
          ? 'Use a self-contained SVG with a viewBox or dimensions, without scripts, embedded files, stylesheets or external links.'
          : processingErrorMessage(code, this.limits())
      );
    }
    return { ...checked, clipAudioId: uploaded.clipAudioId };
  }
}
