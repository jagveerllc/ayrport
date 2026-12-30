import { HttpClient, HttpErrorResponse, httpResource } from '@angular/common/http';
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
import { ConfirmDialogComponent, LoadErrorComponent } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import { Instance } from '@/core/instance';
import { MediaSrcDirective } from '@/features/games/game-media';
import { poll } from '@/shared/utils/poll';
import { AuthService } from '@jagveerllc/platform/auth';
import { originalRange, poemIssue, type WritingEditor } from './writing';
import { SoundButton } from '../studio-media/sound-button';
import { ArtButton } from '../studio-media/art-button';
import type { ArtPlacement } from '../studio-media/art-studio';
import { StudioInspector } from './studio-inspector';
import { DraftAutosave } from './draft-autosave';
import { DraftNoteComponent } from './draft-note';
import { type StudioGame, WORDS } from './studio-game';
import {
  DEFAULT_MEDIA_LIMITS,
  type MediaLimits,
  type StudioMedia,
  type StudioMediaList,
  inFlight,
  maxSvgKiB,
  processingErrorMessage,
} from './studio-media';
import type { StudioReleasesComponent } from './studio-releases';
import { StudioSound } from './studio-sound';

/** What somebody who can't see a picture reads, and what stands below it. */
interface PictureText {
  altText: string;
  caption: string;
}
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
/** Describe and check the same free preview, whether saved or still in the editor. */
function sample(kind: StudioGame['kind'], edition: Edition) {
  const { mediaIds, coverIndex, audioId, clipAudioId, excerpt, text } = edition;
  switch (kind) {
    case 'image':
      return {
        preview: edition.allowDownload ? 'Cover download enabled.' : 'Cover download disabled.',
        issue:
          mediaIds.length > 1 && coverIndex === 0
            ? ''
            : 'The first graphic stays free as the cover. Put the cover first and add at least one more for buyers.',
      };
    case 'track':
      return {
        preview: clipAudioId ? 'Sample attached.' : 'No sample attached.',
        issue:
          !audioId || clipAudioId ? '' : 'A short sample stays free. Cut one from the recording.',
      };
    default:
      return {
        preview: excerpt?.trim() || 'No excerpt selected.',
        issue:
          excerpt?.trim() && excerpt.trim() === text?.trim()
            ? 'The excerpt is the whole poem. Shorten it, or leave it empty.'
            : '',
      };
  }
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
/** All of it that is in the editor. */
interface Master {
  id: string;
  credit: string;
}
interface Work {
  /** Private recovery data, never sent to edition or listing APIs. */
  pending?: Master;
  master?: Master;
  edition: Edition;
  /** By the picture's ID. */
  pictures: Record<string, PictureText>;
}
/** A recording on its way. */
interface Recording {
  id: string;
  status: string;
  /** Why it failed. */
  errorCode?: string | null;
}

const isSvg = (file: File): boolean => file.type === 'image/svg+xml' || /[.]svg$/i.test(file.name);

/** A version or a draft as the editor holds it, with each of its pictures described or not. */
function work(
  edition: Partial<Edition>,
  pictures: Record<string, PictureText>,
  meta?: Partial<Work>
): Work {
  const kept = Object.fromEntries(
    (Object.keys(EMPTY) as (keyof Edition)[]).map((key) => [key, edition[key] ?? EMPTY[key]])
  ) as unknown as Edition;
  return {
    edition: kept,
    ...(meta?.pending && /^[a-zA-Z0-9-]{1,64}$/.test(meta.pending.id)
      ? { pending: meta.pending }
      : {}),
    ...(meta?.master && meta.master.id === kept.audioId ? { master: meta.master } : {}),
    pictures: Object.fromEntries(
      kept.mediaIds.map((id) => [
        id,
        { altText: pictures[id]?.altText ?? '', caption: pictures[id]?.caption ?? '' },
      ])
    ),
  };
}

/**
 * Where a poem is written and a graphic or track is put together. A file is uploaded as soon as it is chosen, and what is
 * written is kept as the title's draft. The page has the button that makes a version of it.
 */
@Component({
  selector: 'app-studio-work',
  imports: [
    ConfirmDialogComponent,
    DraftNoteComponent,
    StudioInspector,
    ArtButton,
    SoundButton,
    FormsModule,
    StudioSound,
    LoadErrorComponent,
    MediaSrcDirective,
  ],
  templateUrl: './studio-work.html',
})
export class StudioWorkComponent implements OnDestroy {
  readonly base = input.required<string>();
  readonly checkSample = input(false);
  readonly canRelease = input(true);
  readonly canDeliver = input(true);
  protected readonly authoring = inject(Instance).authoring;
  private readonly auth = inject(AuthService);
  private readonly author = this.auth.userId();
  readonly game = input.required<StudioGame>();
  readonly releases = input.required<StudioReleasesComponent>();

  private readonly http = inject(HttpClient);
  protected readonly work = signal<Work>(work({}, {}));
  private readonly before = signal({ release: null as string | null, work: work({}, {}) });
  protected readonly edition = computed(() => this.work().edition);
  /** The version that is in the editor. */
  readonly open = signal<string | null>(null);
  /** What is happening, in words. Nothing can be changed until it is done. */
  readonly busy = signal('');
  protected readonly loadError = signal('');
  protected readonly error = signal('');
  protected readonly notice = signal('');
  protected readonly media = signal<StudioMedia[]>([]);
  protected readonly limits = signal<MediaLimits>(DEFAULT_MEDIA_LIMITS);
  /** Pictures that were chosen and are being uploaded, one after the other. */
  protected readonly sending = signal<File[]>([]);
  /** What happens to the recording, in words. */
  protected readonly recording = signal('');
  protected readonly start = signal(0);
  protected readonly length = signal(15);
  /** Where the recording plays, in seconds. */
  protected readonly heard = signal(0);
  protected readonly confirmDelete = signal<StudioMedia | null>(null);
  protected readonly kind = computed(() => this.game().kind);
  protected readonly words = computed(() => WORDS[this.kind()]);
  protected readonly svgKiB = computed(() => maxSvgKiB(this.limits()));
  protected readonly unused = computed(() =>
    this.media().filter(
      ({ id, status }) => status === 'Ready' && !this.edition().mediaIds.includes(id)
    )
  );
  /** The versions and the draft were read, so nothing takes the place of what is written from here on. */
  readonly ready = signal(false);
  /** The draft started from a version that isn't the newest. */
  protected readonly newer = signal(false);
  protected readonly newest = computed(() => this.releases().releases()[0]?.id ?? null);
  private alive = true;

  /** It has something that no version has. */
  readonly hasEdits = computed(
    () => JSON.stringify(this.work()) !== JSON.stringify(this.before().work)
  );
  /** Every edit replaces the work. Keep its identity and the open version together during a save. */
  readonly version = computed(() => ({
    work: this.work(),
    release: this.open(),
    edited: this.hasEdits(),
  }));
  /** First publication saves edits. Switching a live title uses the saved version as it stands. */
  readonly publishesDraft = computed(() => !this.game().isPublished && this.hasEdits());
  readonly draftSample = computed(() => sample(this.kind(), this.edition()));
  /** Reading a different selection must never replace what is in the editor. */
  private readonly selectedUrl = computed(() => {
    if (!this.checkSample() || !this.ready() || this.publishesDraft()) return;
    const id = this.releases().target()?.id;
    return id && id !== this.before().release ? this.editionUrl(id) : undefined;
  });
  private readonly selected = httpResource<{ edition: Edition }>(() => {
    const url = this.selectedUrl();
    return url ? { url, ...inlineErrors() } : undefined;
  });
  readonly publicationSample = computed(() => {
    if (!this.ready())
      return { preview: '', issue: this.loadError() || 'Checking the free preview…' };
    if (this.publishesDraft()) return this.draftSample();
    const id = this.releases().target()?.id;
    if (!id) return { preview: '', issue: '' };
    if (id === this.before().release) return sample(this.kind(), this.before().work.edition);
    if (this.selected.hasValue()) return sample(this.kind(), this.selected.value().edition);
    return {
      preview: '',
      issue: this.selected.error()
        ? 'Couldn’t check the free preview. Reload this page to try again.'
        : 'Checking the free preview…',
    };
  });
  private writingDraft = false;
  readonly draft = new DraftAutosave(
    () => this.base(),
    () =>
      this.hasEdits() || this.writingDraft
        ? { content: this.work(), releaseId: this.open() }
        : null,
    () => this.open.set(null)
  );
  protected readonly writing: WritingEditor = {
    releaseId: () => this.open(),
    base: () => this.base(),
    draft: this.draft,
    target: () => ({
      kind: 'poem',
      text: this.edition().text ?? '',
      excerpt: this.edition().excerpt ?? '',
    }),
    prepare: () => {
      this.writingDraft = true;
    },
    install: (next) => {
      if (next.kind === 'poem')
        this.patch({ text: next.text || null, excerpt: next.excerpt || null });
    },
  };
  protected useExcerpt(field: HTMLTextAreaElement): void {
    const text = this.edition().text ?? '';
    const { start, end } = originalRange(text, field);
    if (start < end) this.patch({ excerpt: text.slice(start, end) });
    else field.focus();
  }
  private readonly uploading = computed(
    () =>
      !!this.sending().length ||
      !!this.recording() ||
      this.edition().mediaIds.some((id) => this.isChecked(id))
  );
  /** Something would be lost by leaving. */
  readonly unsaved = computed(
    () => this.draft.unsaved() || !!this.sending().length || !!this.recording()
  );
  /** Why it can't be saved, or nothing. */
  readonly issue = computed(() => {
    const { text, audioId, mediaIds } = this.edition();
    if (this.draft.state() === 'conflict')
      return 'Resolve the draft conflict before saving a version.';
    if (this.uploading()) return 'Wait until your files are here.';
    if (this.work().pending) return 'Check or forget the pending recording first.';
    if (mediaIds.some((id) => !this.described(id).altText.trim())) return 'Describe each picture.';
    switch (this.kind()) {
      case 'poem':
        return poemIssue(text ?? '', this.edition().excerpt ?? '');
      case 'track':
        return audioId ? '' : 'Choose the recording first.';
      default:
        return mediaIds.length ? '' : 'Add a graphic first.';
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
    let started = false;
    effect(() => {
      if (this.releases().loading() || started) return;
      started = true;
      untracked(() => void this.load());
    });
    effect(() => {
      this.work();
      if (this.ready()) untracked(() => this.draft.changed());
    });
  }

  ngOnDestroy(): void {
    this.alive = false;
  }

  /** Opens the draft, or the newest version when there is none. */
  protected async load(): Promise<void> {
    this.writingDraft = false;
    this.ready.set(false);
    this.loadError.set('');
    try {
      if (this.canRelease() && this.kind() !== 'poem') await this.readMedia();
      const draft = await this.draft.open();
      if (!this.alive) return;
      // The initial list can predate a commit seen by the draft revision check.
      const versions = this.releases();
      if (this.draft.tracksReleases) await versions.load();
      if (!this.alive) return;
      if (versions.error()) throw new Error(versions.error());
      const newest = this.newest();
      const linked = versions.linkedRelease();
      const requested = linked && versions.releases().some((r) => r.id === linked) ? linked : null;
      if (linked && !requested && !draft) {
        this.loadError.set(
          'That version is no longer available. Open another version from Studio.'
        );
        return;
      }
      const starting = draft ? newest : (requested ?? newest);
      if (starting && (this.canDeliver() || !draft)) await this.read(starting);
      if (!this.alive) return;
      if (draft) {
        const { edition, pictures } = draft.content as Partial<Work>;
        this.work.set(work(edition ?? {}, pictures ?? {}, draft.content as Partial<Work>));
        this.open.set(draft.releaseId);
      }
      this.newer.set(!!draft && draft.releaseId !== newest);
      this.ready.set(true);
      if (this.canRelease()) this.followUploads();
    } catch (error) {
      if (this.alive) this.loadError.set(errorMessage(error));
    }
  }

  /** Reads the title again, after somebody else changed its draft or made a version of it. */
  protected async openOther(): Promise<void> {
    if (this.recording()) return;
    await this.releases().refreshAll();
    await this.load();
  }

  /** Lets go of the draft, for the newest version or an empty page. */
  protected async discard(): Promise<void> {
    if (this.recording()) return;
    this.writingDraft = false;
    const newest = this.newest();
    if (newest) await this.show(newest);
    else {
      this.work.set(work({}, {}));
      this.open.set(null);
    }
    await this.draft.flush();
  }

  protected patch(change: Partial<Edition>): void {
    this.work.update((state) => work({ ...state.edition, ...change }, state.pictures, state));
  }

  /** Puts a version in the editor, over what is there. */
  show(release: string): Promise<boolean> {
    if (this.recording()) return Promise.resolve(false);
    return this.run('Opening…', async () => {
      await this.read(release);
      if (this.alive && this.draft.state() === 'conflict') await this.draft.replaceWithVersion();
    });
  }

  private editionUrl(release: string): string {
    return this.canDeliver()
      ? `/api/works/${encodeURIComponent(this.game().id)}?preview=true&releaseId=${encodeURIComponent(release)}`
      : this.base() + '/editions/' + encodeURIComponent(release) + '/export';
  }

  private async read(release: string): Promise<void> {
    const { edition, images } = await this.get<{
      edition: Edition;
      images?: (PictureText & { id: string })[];
    }>(this.editionUrl(release));
    if (!this.alive) return;
    const kept = work(
      edition,
      Object.fromEntries((images ?? []).map((picture) => [picture.id, picture]))
    );
    this.writingDraft = false;
    this.work.set(kept);
    this.before.set({ release, work: kept });
    this.open.set(release);
    this.newer.set(false);
  }

  /** Saves everything as a new version. Null when it wasn't saved. */
  async save(): Promise<string | null> {
    if (!this.canRelease() || this.issue()) return null;
    const reviewed = this.version();
    const active = () =>
      this.alive &&
      this.ready() &&
      this.canRelease() &&
      !!this.author &&
      this.auth.userId() === this.author;
    let release: string | null = null;
    await this.run('Saving…', async () => {
      const saved = reviewed.work;
      const snapshot = this.draft.tracksReleases ? await this.draft.flushAndSnapshot() : null;
      const current = () =>
        active() &&
        this.version() === reviewed &&
        (!this.draft.tracksReleases || (!!snapshot && this.draft.isCurrent(snapshot)));
      for (const id of saved.edition.mediaIds) {
        if (!current()) return;
        await this.describeOnServer(id);
      }
      if (!current()) return;
      const options = snapshot
        ? {
            ...inlineErrors(),
            headers: {
              'If-Ayrport-Release-Revision': snapshot.releaseRevision,
              'If-Ayrport-Draft-Revision': snapshot.revision,
            },
          }
        : inlineErrors();
      const { releaseId } = await firstValueFrom(
        this.http.post<{ releaseId: string }>(this.base() + '/editions', saved.edition, options)
      );
      if (!active()) return;
      release = releaseId;
      // The request succeeded, but a later edit must keep its own draft and base version.
      if (this.version() !== reviewed) return;
      this.writingDraft = false;
      this.before.set({ release: releaseId, work: saved });
      this.open.set(releaseId);
      this.newer.set(false);
    });
    // A version has it now.
    if (release) {
      this.draft.acceptOwnRelease();
      await this.draft.flush();
      if (
        !active() ||
        this.draft.unsaved() ||
        this.work() !== reviewed.work ||
        this.open() !== release
      ) {
        this.error.set('A version was saved. Resolve the draft changes before publishing.');
        return null;
      }
    }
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
      if (problemCode(error) === 'draft-conflict') this.draft.state.set('conflict');
      this.fail(error);
      return false;
    } finally {
      this.busy.set('');
    }
  }
  private fail(error: unknown, file = ''): void {
    if (!this.alive) return;
    const reason =
      error instanceof Error && !(error instanceof HttpErrorResponse)
        ? error.message
        : errorMessage(error);
    this.error.set((file && `${file}: `) + reason);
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
  protected described(id: string): PictureText {
    return this.work().pictures[id];
  }
  protected describe(id: string, change: Partial<PictureText>): void {
    this.work.update((state) =>
      work(state.edition, { ...state.pictures, [id]: { ...state.pictures[id], ...change } }, state)
    );
  }
  /** A version freezes what the pictures say, so the server has to know it first. */
  private async describeOnServer(id: string): Promise<void> {
    const [altText, caption] = [
      this.described(id).altText.trim(),
      this.described(id).caption.trim(),
    ];
    const asset = this.image(id);
    if (asset?.altText === altText && (asset.caption ?? '') === caption) return;
    this.keep(
      await firstValueFrom(
        this.http.patch<StudioMedia>(
          `${this.base()}/media/${encodeURIComponent(id)}`,
          { altText, caption: caption || null },
          inlineErrors()
        )
      )
    );
  }
  private keep(asset: StudioMedia): void {
    this.media.update((media) =>
      media.some(({ id }) => id === asset.id)
        ? media.map((item) => (item.id === asset.id ? asset : item))
        : [...media, asset]
    );
  }

  protected add(asset: StudioMedia): void {
    const { mediaIds } = this.edition();
    if (mediaIds.includes(asset.id)) return;
    const ids = this.kind() === 'track' ? [asset.id] : [...mediaIds, asset.id];
    if (ids.length > this.limits().maxGalleryImages) return;
    this.work.update((state) =>
      work(
        { ...state.edition, mediaIds: ids },
        { ...state.pictures, [asset.id]: { altText: asset.altText, caption: asset.caption ?? '' } },
        state
      )
    );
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

  protected readonly artworkRoom = computed(
    () =>
      this.kind() !== 'image' ||
      this.media().filter((item) => item.status !== 'Failed').length <
        2 * this.limits().maxGalleryImages
  );
  protected async useArt({ file, alt, credit, sources, replaceId }: ArtPlacement) {
    const issue = this.refusal(file);
    if (issue) return this.error.set(issue);
    if (this.sending().length || !this.artworkRoom()) return;
    const version = this.open();
    this.sending.set([file]);
    this.error.set('');
    try {
      const item = await this.uploadPicture(file, sources);
      if (!this.alive) return;
      this.keep(item);
      const asset = inFlight(item) ? await this.follow<StudioMedia>('/media/' + item.id) : item;
      if (!this.alive || !asset) return;
      this.keep(asset);
      if (asset.status !== 'Ready')
        throw new Error(processingErrorMessage(asset.errorCode, this.limits()));
      const ids = this.edition().mediaIds;
      if (version !== this.open() || (replaceId && !ids.includes(replaceId))) {
        this.notice.set('The version changed. Choose your artwork from unused pictures.');
        return;
      }
      if (replaceId) this.patch({ mediaIds: ids.map((id) => (id === replaceId ? asset.id : id)) });
      else this.add(asset);
      this.describe(asset.id, { altText: alt, caption: credit });
    } catch (error) {
      this.fail(error, file.name);
    } finally {
      this.sending.update((files) => files.filter((other) => other !== file));
      if (this.sending().length) void this.sendPictures();
    }
  }

  private uploadPicture(file: File, sources: string[] = []) {
    const form = new FormData();
    form.set('file', file);
    form.set('kind', 'illustration');
    if (sources.length) form.set('assetVersionIds', sources.join(','));
    return firstValueFrom(
      this.http.post<StudioMedia>(this.base() + '/media', form, inlineErrors())
    );
  }

  protected choose(field: HTMLInputElement): void {
    const files = Array.from(field.files ?? []);
    field.value = '';
    this.enqueue(files);
  }

  private enqueue(files: File[]) {
    this.notice.set('');
    this.error.set('');
    if (files.length > this.uploads() - this.sending().length) {
      this.error.set(
        this.uploads() === this.room()
          ? 'Choose fewer files, or take some out of this version first.'
          : 'Choose fewer files, or delete unused files first.'
      );
      return;
    }
    const wrong = files.map((file) => this.refusal(file)).find(Boolean);
    if (wrong) return this.error.set(wrong);
    const idle = !this.sending().length;
    this.sending.update((waiting) => [...waiting, ...files]);
    if (idle) void this.sendPictures();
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
  private async sendPictures(): Promise<void> {
    while (this.alive && this.sending().length) {
      const [file] = this.sending();
      try {
        const asset = await this.uploadPicture(file);
        if (!this.alive) return;
        this.keep(asset);
        this.add(asset);
        void this.followPicture(asset, file);
      } catch (error) {
        this.fail(error, file.name);
      }
      this.sending.update(([, ...rest]) => rest);
    }
  }
  /** The server is still looking at a picture of this version. */
  protected isChecked(id: string): boolean {
    const asset = this.image(id);
    return !!asset && inFlight(asset);
  }
  /** Waits until a picture is checked. One that isn't accepted leaves the version. */
  private async followPicture(asset: StudioMedia, file?: File): Promise<void> {
    try {
      const checked = await this.follow<StudioMedia>('/media/' + asset.id);
      if (!checked) return;
      this.keep(checked);
      if (checked.status !== 'Failed') return;
      this.patchOut(asset.id);
      throw new Error(
        file && isSvg(file) && checked.errorCode?.includes('image')
          ? 'Use a self-contained SVG with a viewBox or dimensions, without scripts, embedded files, stylesheets or external links.'
          : processingErrorMessage(checked.errorCode, this.limits())
      );
    } catch (error) {
      this.fail(error, file?.name);
    }
  }
  private patchOut(id: string): void {
    const index = this.edition().mediaIds.indexOf(id);
    if (index >= 0) this.move(index, 0);
  }

  protected readonly trackCredit = computed(() => this.work().master?.credit ?? '');
  protected chooseRecording(field: HTMLInputElement): void {
    const file = field.files?.item(0);
    field.value = '';
    if (file) this.useRecording({ file });
  }
  protected useRecording({
    file,
    sources = [],
    credit = '',
  }: {
    file: File;
    sources?: string[];
    credit?: string;
  }) {
    if (this.recording() || this.busy() || this.work().pending) return;
    const version = this.open();
    void this.record('Uploading the recording…', async () => {
      const { id } = await firstValueFrom(
        this.http.post<Recording>(this.base() + '/audio', file, {
          ...inlineErrors(),
          headers: {
            'Content-Type': /[.]wav$/i.test(file.name) ? 'audio/wav' : 'audio/mpeg',
            ...(sources.length ? { 'X-Ayrport-Asset-Versions': sources.join(',') } : {}),
          },
        })
      );
      if (!this.alive || version !== this.open()) return;
      const pending = { id, credit };
      this.work.update((state) => ({ ...state, pending }));
      await this.finishMaster(pending);
    });
  }
  protected forgetMaster() {
    this.work.update((state) => work(state.edition, state.pictures, { master: state.master }));
  }
  protected retryMaster() {
    const pending = this.work().pending;
    if (pending && !this.recording() && !this.busy())
      void this.record('Checking the recording…', () => this.finishMaster(pending));
  }
  private async finishMaster(pending: Master) {
    const ready = await this.follow<Recording>('/audio/' + pending.id);
    if (!ready || !this.alive || pending !== this.work().pending) return;
    if (ready.status !== 'Ready' || ready.id !== pending.id) {
      this.forgetMaster();
      throw new Error(processingErrorMessage(ready.errorCode ?? null, this.limits()));
    }
    this.work.update((state) =>
      work({ ...state.edition, audioId: pending.id, clipAudioId: null }, state.pictures, {
        master: pending,
      })
    );
    this.heard.set(0);
    this.start.set(0);
  }
  /** The sample starts where the recording plays now. */
  protected startHere(): void {
    this.start.set(Math.floor(this.heard()));
  }
  protected cutSample(): void {
    if (this.recording() || this.busy() || this.work().pending) return;
    const version = this.open();
    const [startSeconds, durationSeconds] = [this.start(), this.length()];
    if (
      !Number.isInteger(startSeconds) ||
      startSeconds < 0 ||
      !Number.isInteger(durationSeconds) ||
      durationSeconds < 5 ||
      durationSeconds > 30
    )
      return this.error.set('A sample starts at a whole second and is 5 to 30 seconds long.');
    const { audioId } = this.edition();
    void this.record('Cutting the sample…', async () => {
      const { clipAudioId } = await firstValueFrom(
        this.http.post<{ clipAudioId: string }>(
          `${this.base()}/audio/${audioId}/clips`,
          { startSeconds, durationSeconds },
          inlineErrors()
        )
      );
      if (this.alive && version === this.open() && this.edition().audioId === audioId)
        this.patch({ clipAudioId });
    });
  }
  /** Waits until the recording is checked. One that isn't accepted leaves the version. */
  private async followRecording(): Promise<void> {
    const { audioId } = this.edition();
    const checked = await this.follow<Recording>('/audio/' + audioId);
    if (checked?.status !== 'Failed') return;
    this.patch({ audioId: null, clipAudioId: null });
    throw new Error(processingErrorMessage(checked.errorCode ?? null, this.limits()));
  }
  private async record(message: string, action: () => Promise<void>): Promise<void> {
    this.error.set('');
    this.recording.set(message);
    try {
      await action();
    } catch (error) {
      this.fail(error);
    } finally {
      this.recording.set('');
    }
  }

  /** A draft can hold files that were still being checked when somebody left. */
  private followUploads(): void {
    const { mediaIds, audioId } = this.edition();
    for (const id of mediaIds) if (this.isChecked(id)) void this.followPicture(this.image(id)!);
    if (this.work().pending) this.retryMaster();
    else if (audioId && audioId !== this.before().work.edition.audioId)
      void this.record('Checking the recording…', () => this.followRecording());
  }
  /** Asks until a file is checked. Null when the page was left in the meantime. */
  private async follow<T extends { status: string }>(path: string): Promise<T | null> {
    const checked = await poll(
      () => this.get<T>(this.base() + path),
      ({ status }) => status === 'Ready' || status === 'Failed',
      { deadlineMs: 10 * 60 * 1000, active: () => this.alive }
    );
    if (!checked && this.alive)
      throw new Error('The file is still being checked. Reload this page later.');
    return checked;
  }
}
