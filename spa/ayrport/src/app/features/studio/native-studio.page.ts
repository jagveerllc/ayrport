import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  Component,
  OnInit,
  OnDestroy,
  computed,
  effect,
  inject,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { HiddenNotice } from '@jagveerllc/platform/accounts';
import { PageTitle } from '@jagveerllc/platform/shell';
import { ConfirmDialogComponent, trackUnsavedChanges } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import { errorMessage, inlineErrors, problemCode } from '@jagveerllc/platform/http';
import { AuthService } from '@jagveerllc/platform/auth';
import { Instance } from '@/core/instance';
import { BackLink, PageHistory } from '@/core/page-history';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { poll } from '@/shared/utils/poll';
import { type TitleLabels, labelKeys, titleLabels } from '@/core/labels';
import { MediaSrcDirective } from '@/features/games/game-media';
import { StudioColorComponent } from './studio-color';
import { StudioPriceComponent, accessText, priceIssue } from './studio-price';
import { StudioSale, StudioSaleComponent, priceCents, priceText } from './studio-sale';
import { StudioDeleteGameComponent } from './studio-delete-game';
import { StudioLabelsComponent } from './studio-labels';
import { type Audience, audienceOf, publishing, studioKind } from './studio-game';
import {
  DEFAULT_MEDIA_LIMITS,
  type MediaLimits,
  type StudioMedia,
  type StudioMediaList,
  processingErrorMessage,
} from './studio-media';
import { StudioPeopleComponent } from './studio-people';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';

type Kind = 'poem' | 'image' | 'track';
interface Draft {
  id: string;
  slug: string;
  kind: Kind;
  title: string;
  description: string;
  supportUrl: string;
  color: string;
  labels?: TitleLabels;
  audience: Audience;
  isPublished: boolean;
  creatorSales?: boolean;
  paid?: boolean;
  price?: number;
  isHidden: boolean;
  activeReleaseId: string | null;
  stateToken: string;
  metadataRevision: number;
  liveMetadataRevision: number;
}
interface Edition {
  author: string;
  language: string;
  tags: string[];
  accessibility: string[];
  credits: string | null;
  license: string | null;
  contentNotes: string | null;
  process: string | null;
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
interface Release {
  id: string;
  createdAt: string;
  bytes: number;
}
interface Artwork {
  file: File;
  alt: string;
  caption: string;
}
interface Upload {
  clipAudioId?: string;
  id: string;
  status: string;
  /** Why it failed. */
  errorCode?: string | null;
}
function emptyEdition(): Edition {
  return {
    author: '',
    language: 'en',
    tags: [],
    accessibility: [],
    credits: null,
    license: null,
    process: null,
    contentNotes: null,
    text: null,
    direction: 'auto',
    excerpt: null,
    mediaIds: [],
    coverIndex: 0,
    allowDownload: false,
    audioId: null,
    clipAudioId: null,
    lyrics: null,
  };
}
const listed = (text: string) =>
  text
    .split(',')
    .map((item) => item.trim())
    .filter(Boolean);

@Component({
  selector: 'app-native-studio',
  templateUrl: './native-studio.page.html',
  providers: [StudioSale],
  imports: [
    RegionDatePipe,
    FormsModule,
    BackLink,
    RouterLink,
    StudioColorComponent,
    StudioPriceComponent,
    StudioSaleComponent,
    StudioDeleteGameComponent,
    StudioLabelsComponent,
    StudioPeopleComponent,
    MediaSrcDirective,
    ConfirmDialogComponent,
    HiddenNotice,
  ],
})
export class NativeStudioPage implements OnInit, OnDestroy {
  private readonly http = inject(HttpClient);
  private readonly pageTitle = inject(PageTitle);
  private readonly router = inject(Router);
  private readonly history = inject(PageHistory);
  private readonly auth = inject(AuthService);
  private readonly id = inject(ActivatedRoute).snapshot.paramMap.get('gameId') ?? '';
  protected readonly workspaces = inject(WorkspaceService);
  protected readonly workspace = this.workspaces.current();
  /** The Studio, with the search that this title was found by. */
  protected readonly studioLink = computed(() => {
    const path = `/w/${this.workspace?.slug}`;
    return this.history.openedFrom(path) ?? path;
  });
  private readonly instance = inject(Instance);
  protected readonly base = `/api/workspaces/${encodeURIComponent(this.workspace?.id ?? '')}/games/${encodeURIComponent(this.id)}`;
  protected readonly work = signal<Draft | null>(null);
  protected readonly busy = signal('');
  protected readonly error = signal('');
  protected readonly notice = signal('');
  protected readonly releases = signal<Release[]>([]);
  protected readonly media = signal<StudioMedia[]>([]);
  /** The listing that the person began to edit, when somebody else has saved another since. */
  protected readonly conflict = signal<Draft | null>(null);
  private readonly people = viewChild(StudioPeopleComponent);
  protected title = '';
  protected description = '';
  protected supportUrl = '';
  protected color = '';
  protected labels: readonly string[] = [];
  protected audience: Audience = 'Public';
  protected paid = false;
  protected price = '';
  protected readonly sale = inject(StudioSale);
  protected edition = emptyEdition();
  protected tags = '';
  protected access = '';
  protected readonly name = studioKind;
  protected limits: MediaLimits = DEFAULT_MEDIA_LIMITS;
  protected pending: Artwork[] = [];
  protected readonly confirmEditionRemoval = signal<Release | null>(null);
  protected readonly confirmDelete = signal<StudioMedia | null>(null);
  /** Asks before a live work costs something else or opens to others. */
  protected readonly confirmAccess = signal(false);
  protected audioFile: File | null = null;
  protected addClip = false;
  protected startSeconds = 0;
  protected durationSeconds = 15;
  protected selectedRelease = '';
  protected readonly previewPath: Record<Kind, string> = {
    poem: '/poetry',
    image: '/graphics',
    track: '/music',
  };
  private saved = '';
  private alive = true;

  constructor() {
    trackUnsavedChanges(() => this.hasEdits());
    const author = this.auth.userId();
    effect(() => {
      if (
        author !== this.auth.userId() ||
        (this.workspaces.status() === 'ready' &&
          (this.workspaces.current()?.id !== this.workspace?.id || !this.workspaces.canEdit()))
      ) {
        this.alive = false;
        this.work.set(null);
        this.edition = emptyEdition();
        this.media.set([]);
        this.pending = [];
        this.confirmDelete.set(null);
        this.confirmEditionRemoval.set(null);
        this.audioFile = null;
        this.error.set('Your access changed. Reopen this work from Studio.');
      }
    });
    effect(() => {
      const work = this.work();
      if (work && this.canSell(work)) untracked(() => this.sale.load(work.id));
    });
  }
  ngOnInit() {
    void this.run('Loading work…', async () => {
      const work = await this.readDraft();
      if (!this.alive) return;
      this.showListing(work);
      await this.refresh(work);
      if (!work.isHidden && this.releases().length) await this.openEdition(this.releases()[0].id);
      else this.saved = this.snapshot();
    });
  }
  ngOnDestroy() {
    this.alive = false;
  }

  private showListing(work: Draft) {
    this.title = work.title;
    this.description = work.description;
    this.supportUrl = work.supportUrl;
    this.color = work.color;
    this.labels = this.labelsOf(work);
    this.audience = audienceOf(work);
    this.paid = !!work.paid;
    this.price = priceText(work.price);
    this.conflict.set(null);
  }

  /** Puts what the person changed over the listing that somebody else saved. Who can open it stays as that one says. */
  protected keepEdits() {
    const [base, latest] = [this.conflict(), this.work()];
    if (!base || !latest) return;
    const { title, description, supportUrl, color, labels, paid, price } = this;
    this.showListing(latest);
    if (title !== base.title) this.title = title;
    if (description !== base.description) this.description = description;
    if (supportUrl.trim() !== base.supportUrl) this.supportUrl = supportUrl;
    if (color !== base.color) this.color = color;
    if (String(labels) !== String(this.labelsOf(base))) this.labels = labels;
    if (paid !== !!base.paid || price !== priceText(base.price))
      [this.paid, this.price] = [paid, price];
  }
  protected discardEdits() {
    this.showListing(this.work()!);
  }
  /** Somebody else saved this work since it was read: reads it again, for its state, and leaves what is typed here. */
  private async readChanged() {
    const [base, edited] = [this.conflict() ?? this.work()!, this.listingChanged()];
    const latest = await this.readDraft();
    if (edited) this.conflict.set(base);
    else {
      this.showListing(latest);
      this.error.set('Someone else changed this work. Check it, then try again.');
    }
    await this.refresh(latest);
  }

  private labelsOf({ kind, labels }: Draft) {
    return this.instance.labels(kind).chosen(labelKeys(labels));
  }

  protected canWrite() {
    const item = this.work();
    return (
      !!item && this.workspaces.canPublish() && this.instance.publishes(item.kind) && !item.isHidden
    );
  }
  protected readonly listingChanged = () => {
    const work = this.work();
    return (
      !!work &&
      (this.title !== work.title ||
        this.description !== work.description ||
        this.supportUrl.trim() !== work.supportUrl ||
        this.color !== work.color ||
        String(this.labels) !== String(this.labelsOf(work)) ||
        this.repriced(work) ||
        this.opensTo() !== audienceOf(work))
    );
  };
  private repriced(work: Draft) {
    return this.paid !== !!work.paid || this.price.trim() !== priceText(work.price);
  }
  /** Everyone can find a paid work. Only buyers open all of it. */
  private opensTo(): Audience {
    return this.paid ? 'Public' : this.audience;
  }
  /** What it costs and who can open it once this is saved. */
  protected accessChange() {
    return `This changes as soon as you save. ${accessText(this.work()!, this.paid, this.price, this.audience)}`;
  }
  protected canSell(work: Draft) {
    return !!work.creatorSales && !work.isHidden && this.workspaces.isOwner();
  }
  /** What the free part of a paid work still misses. */
  protected freePartIssue() {
    if (!this.paid) return '';
    const { mediaIds, coverIndex, audioId, clipAudioId, excerpt, text } = this.edition;
    switch (this.work()?.kind) {
      case 'image':
        return mediaIds.length > 1 && coverIndex === 0
          ? ''
          : 'The first graphic stays free as the cover. Put the cover first and add at least one more for buyers.';
      case 'track':
        return !audioId || clipAudioId
          ? ''
          : 'A short clip stays free. Upload the recording again and choose “Prepare an excerpt”.';
      default:
        return excerpt?.trim() && excerpt.trim() === text?.trim()
          ? 'The excerpt is the whole poem. Shorten it, or leave it empty.'
          : '';
    }
  }
  /** Why what is in the editor can't be saved as a version. */
  protected versionIssue() {
    const { kind } = this.work()!;
    const { author, language, text, audioId, mediaIds } = this.edition;
    if (this.audioFile) return 'Upload the recording you chose first.';
    if (this.pending.length) return 'Upload or remove the pictures you chose first.';
    if (kind === 'poem' && !text?.trim()) return 'Write the poem first.';
    if (kind === 'track' && !audioId) return 'Upload the recording first.';
    if (kind === 'image' && !mediaIds.length) return 'Upload a graphic first.';
    if (!author.trim()) return 'Enter the public byline first.';
    return language.trim() ? '' : 'Enter the language first.';
  }
  /** Why the details can't be saved. */
  protected detailsIssue() {
    if (!this.title.trim()) return 'Enter a title first.';
    const work = this.work()!;
    if (!this.repriced(work)) return '';
    const issue = priceIssue(this.paid, this.price, this.sale);
    // What is live closes for everyone as soon as it has a price, so the sale has to be possible.
    return issue || !this.paid || !work.isPublished
      ? issue
      : this.sale.step()?.blocks || this.freePartIssue();
  }
  /** Why it can't be published yet. */
  protected publishIssue() {
    return (
      (this.unsavedVersion() ? this.versionIssue() : '') ||
      this.detailsIssue() ||
      (this.needsReview({ id: this.unsavedVersion() ? '' : this.selectedRelease })
        ? 'People may have bought it, so a new version is reviewed first. Save it and send it for review.'
        : '') ||
      (this.paid
        ? priceIssue(true, this.price, this.sale) ||
          this.freePartIssue() ||
          this.sale.step()?.blocks
        : '') ||
      (this.people()?.hasEdits() ? 'Send or clear the invitation you typed first.' : '')
    );
  }
  /** The editor has something that no version has. */
  protected unsavedVersion() {
    return this.editionChanged() || !this.releases().length;
  }
  /** Buyers get only versions that a review approved. */
  protected needsReview(version: Pick<Release, 'id'>) {
    const approved = this.sale.offer()?.approved;
    return !!this.work()?.paid && !!approved && approved !== version.id;
  }
  private snapshot() {
    return JSON.stringify([this.edition, this.tags, this.access]);
  }
  protected readonly editionChanged = () => this.saved !== '' && this.saved !== this.snapshot();
  protected readonly hasEdits = () =>
    this.alive &&
    !!this.work() &&
    (this.listingChanged() ||
      this.editionChanged() ||
      !!this.pending.length ||
      !!this.audioFile ||
      !!this.people()?.hasEdits());
  private async run(message: string, action: () => Promise<void>) {
    if (!this.alive || this.busy()) return;
    this.busy.set(message);
    this.notice.set('');
    this.error.set('');
    try {
      await action();
    } catch (error) {
      const changed = ['game-conflict', 'publication-conflict'].includes(problemCode(error) ?? '');
      if (changed && this.alive) await this.readChanged().catch((e: unknown) => this.fail(e));
      else this.fail(error);
    } finally {
      this.busy.set('');
    }
  }
  private fail(error: unknown) {
    if (!this.alive) return;
    this.error.set(
      error instanceof HttpErrorResponse
        ? errorMessage(error)
        : error instanceof Error
          ? error.message
          : 'Something went wrong. Please try again.'
    );
  }
  private get<T>(url: string) {
    return firstValueFrom(this.http.get<T>(url, inlineErrors()));
  }
  private async readDraft() {
    const work = await this.get<Draft>(this.base);
    if (
      !this.alive ||
      !this.workspace ||
      !this.workspaces.canEdit() ||
      !Object.hasOwn(this.previewPath, work.kind) ||
      !this.instance.kinds.includes(work.kind)
    )
      throw new Error('This medium is unavailable on this Ayrport.');
    return work;
  }
  private async refresh(draft?: Draft) {
    const work = draft ?? (await this.readDraft());
    if (!this.alive) return;
    this.work.set(work);
    this.pageTitle.set(`${work.title} · Studio`);
    const [versions, images] = await Promise.all([
      this.get<Release[]>(this.base + '/releases'),
      work.kind === 'poem'
        ? Promise.resolve({ items: [], limits: DEFAULT_MEDIA_LIMITS })
        : this.get<StudioMediaList>(this.base + '/media'),
    ]);
    if (!this.alive) return;
    this.releases.set(versions);
    this.media.set(images.items);
    this.limits = { ...DEFAULT_MEDIA_LIMITS, ...images.limits };
  }

  private async storeDetails() {
    const current = this.work()!;
    const updated = await firstValueFrom(
      this.http.put<Draft>(
        this.base,
        {
          title: this.title,
          description: this.description,
          supportUrl: this.supportUrl,
          color: this.color,
          labels: titleLabels(this.labels),
          kind: current.kind,
          audience: this.opensTo(),
          ...(this.repriced(current) && {
            paid: this.paid,
            price: priceCents(this.price) ?? 0,
          }),
          stateToken: current.stateToken,
        },
        inlineErrors()
      )
    );
    this.showListing(updated);
    await this.refresh(updated);
  }
  protected saveDetails(confirmed = false) {
    const work = this.work()!;
    if (!confirmed && (this.paid !== !!work.paid || this.opensTo() !== audienceOf(work))) {
      this.confirmAccess.set(true);
      return;
    }
    this.confirmAccess.set(false);
    void this.run('Saving…', async () => {
      const live = this.work()!.isPublished;
      await this.storeDetails();
      // Opening a live work to more people takes it offline until it is published again.
      if (live && !this.work()!.isPublished) await this.goLive();
      this.notice.set('Saved.');
    });
  }
  /** Keeps a draft: what changed in its details, and what is in the editor as a private version. */
  protected saveDraft() {
    void this.run('Saving…', async () => {
      if (this.listingChanged()) await this.storeDetails();
      if (this.editionChanged()) {
        const issue = this.versionIssue();
        if (issue) throw new Error(issue);
        await this.storeVersion();
      }
      this.notice.set('Draft saved. Only you and your workspace can open it.');
    });
  }

  private async openEdition(releaseId: string) {
    const result = await this.get<{ edition: Edition }>(
      `/api/works/${this.id}?preview=true&releaseId=${releaseId}`
    );
    if (!this.alive) return;
    const edition = emptyEdition();
    // Keep only publisher-editable properties, never generated metadata or image URLs.
    const copy = <K extends keyof Edition>(key: K) => {
      edition[key] = result.edition[key];
    };
    (Object.keys(edition) as (keyof Edition)[]).forEach(copy);
    this.edition = edition;
    this.tags = this.edition.tags.join(', ');
    this.access = this.edition.accessibility.join(', ');
    this.saved = this.snapshot();
    this.selectedRelease = releaseId;
  }
  protected loadEdition(id: string) {
    void this.run('Opening…', () => this.openEdition(id));
  }

  private async storeVersion() {
    const release = await firstValueFrom(
      this.http.post<{ releaseId: string }>(
        this.base + '/editions',
        {
          ...this.edition,
          tags: listed(this.tags),
          accessibility: listed(this.access),
          stateToken: this.work()!.stateToken,
        },
        inlineErrors()
      )
    );
    this.saved = this.snapshot();
    this.selectedRelease = release.releaseId;
    await this.refresh();
  }
  protected saveVersion() {
    void this.run('Saving…', async () => {
      await this.storeVersion();
      this.notice.set(
        'Version saved. Everyone still sees the live one until you publish this one below.'
      );
    });
  }
  private async use(releaseId: string) {
    await firstValueFrom(
      this.http.put(
        this.base + '/active-release',
        { releaseId, stateToken: this.work()!.stateToken },
        inlineErrors()
      )
    );
    await this.refresh();
  }
  protected activate(releaseId: string) {
    void this.run('Working…', async () => {
      await this.use(releaseId);
      this.notice.set('This version is live.');
    });
  }
  private async goLive(live = true) {
    const work = this.work()!;
    await this.refresh(
      await firstValueFrom(
        this.http.put<Draft>(
          this.base + '/publication',
          live ? publishing(work) : { published: false },
          inlineErrors()
        )
      )
    );
  }
  /** Saves everything that is on the page and puts it live. */
  protected publish() {
    void this.run('Publishing…', async () => {
      const work = this.work()!;
      if (this.listingChanged() || this.opensTo() !== work.audience) await this.storeDetails();
      if (this.unsavedVersion()) await this.storeVersion();
      if (this.work()!.activeReleaseId !== this.selectedRelease)
        await this.use(this.selectedRelease);
      await this.goLive();
      this.notice.set(this.paid ? 'Published. Its sale starts once it is approved.' : 'Published.');
    });
  }
  protected takeOffline() {
    void this.run('Working…', async () => {
      await this.goLive(false);
      this.notice.set('It is offline. Only you and your workspace can open it.');
    });
  }

  protected image(id: string) {
    return this.media().find((item) => item.id === id);
  }
  protected addImage(id: string) {
    if (this.edition.mediaIds.includes(id)) return;
    if (this.work()?.kind === 'track') this.edition.mediaIds = [id];
    else if (this.edition.mediaIds.length < this.limits.maxGalleryImages)
      this.edition.mediaIds.push(id);
  }
  protected move(index: number, offset: number) {
    const ids = this.edition.mediaIds;
    const cover = ids[this.edition.coverIndex];
    const [id] = ids.splice(index, 1);
    if (offset) ids.splice(index + offset, 0, id);
    this.edition.coverIndex = Math.max(0, ids.indexOf(cover));
  }
  protected get slots() {
    return this.work()?.kind === 'image'
      ? this.limits.maxGalleryImages - this.edition.mediaIds.length
      : 1;
  }

  /** The service keeps room for a second full set while an earlier edition still uses the first. */
  protected get uploadSlots() {
    if (this.work()?.kind !== 'image') return this.slots;
    const used = this.media().filter((item) => item.status !== 'Failed').length;
    return Math.max(0, Math.min(this.slots, 2 * this.limits.maxGalleryImages - used));
  }

  protected removeInactiveEdition(version: Release) {
    const work = this.work();
    if (
      !this.canWrite() ||
      work?.kind !== 'image' ||
      version.id === work.activeReleaseId ||
      version.id === this.selectedRelease ||
      version.id !== this.confirmEditionRemoval()?.id ||
      this.hasEdits()
    )
      return;
    void this.run('Deleting…', async () => {
      try {
        await firstValueFrom(
          this.http.delete(
            this.base + '/releases/' + encodeURIComponent(version.id),
            inlineErrors()
          )
        );
      } finally {
        this.confirmEditionRemoval.set(null);
      }
      if (!this.alive) return;
      await this.refresh();
      this.notice.set(
        'The version is being deleted. After that you can delete files that no other version uses.'
      );
    });
  }

  protected deleteUnused(asset: StudioMedia) {
    if (this.edition.mediaIds.includes(asset.id)) return;
    void this.run('Deleting file…', async () => {
      try {
        await firstValueFrom(
          this.http.delete(this.base + '/media/' + encodeURIComponent(asset.id), inlineErrors())
        );
      } catch (error) {
        if (problemCode(error) === 'game-conflict')
          throw new Error(
            'This file may belong to a saved version. Files that a saved version uses can’t be deleted.',
            { cause: error }
          );
        throw error;
      } finally {
        this.confirmDelete.set(null);
      }
      if (!this.alive) return;
      await this.refresh();
      this.notice.set('Unused file deleted.');
    });
  }

  protected get maxSvgKiB() {
    return (this.limits.maxSvgBytes ?? DEFAULT_MEDIA_LIMITS.maxSvgBytes) / 1024;
  }

  protected selectFiles(input: HTMLInputElement) {
    const files = Array.from(input.files ?? []);
    input.value = '';
    this.notice.set('');
    this.error.set('');
    if (files.length > this.uploadSlots - this.pending.length) {
      this.error.set(
        this.uploadSlots === this.slots
          ? 'Choose fewer files or remove some from this version first.'
          : 'Choose fewer files or delete unused files from this post first.'
      );
      return;
    }
    for (const file of files) {
      const svg = file.type === 'image/svg+xml' || /[.]svg$/i.test(file.name);
      if (svg && this.work()?.kind !== 'image') {
        this.error.set('Choose a PNG, JPEG or WebP cover.');
        return;
      }
      if (
        !svg &&
        !/^image\/(png|jpeg|webp)$/.test(file.type) &&
        !/[.](png|jpe?g|webp)$/i.test(file.name)
      ) {
        this.error.set(`Unsupported file format for ${file.name}.`);
        return;
      }
      const limit = svg ? this.maxSvgKiB * 1024 : this.limits.maxBytes;
      if (!file.size || file.size > limit) {
        this.error.set(
          `Check the size of ${file.name}. Choose a nonempty file up to ${svg ? this.maxSvgKiB + ' KiB' : limit / 1048576 + ' MiB'}.`
        );
        return;
      }
    }
    for (const file of files) this.pending.push({ file, alt: '', caption: '' });
  }

  protected canUpload() {
    return (
      this.pending.length > 0 &&
      this.pending.length <= this.uploadSlots &&
      this.pending.every(({ alt }) => alt.trim())
    );
  }

  protected uploadGraphics() {
    if (!this.canUpload()) return;
    void this.run('Uploading…', async () => {
      const total = this.pending.length;
      // Keep the order chosen by the publisher. Only remove a file from the queue after
      // it has passed the processor and joined the edition, so partial success is retained.
      while (this.alive && this.pending.length) {
        if (!this.uploadSlots)
          throw new Error('Delete an unused file or reuse existing artwork before uploading more.');
        const { file, alt, caption } = this.pending[0];
        const form = new FormData();
        form.set('file', file);
        form.set('kind', 'illustration');
        form.set('altText', alt.trim());
        if (caption.trim()) form.set('caption', caption.trim());
        const progress = `${1 + total - this.pending.length} of ${total}`;
        this.busy.set(`Uploading ${progress}…`);
        const svg = file.type === 'image/svg+xml' || /[.]svg$/i.test(file.name);
        const id = await this.processUpload(this.base + '/media', form, '', progress, svg);
        if (!id) return;
        this.addImage(id);
        this.pending.shift();
      }
      this.notice.set('Your artwork is ready. Save or publish to keep it.');
    });
  }

  protected uploadAudio(input: HTMLInputElement) {
    void this.run('Uploading…', async () => {
      const file = this.audioFile;
      if (!file) return;
      if (
        this.addClip &&
        (!Number.isInteger(this.startSeconds) ||
          this.startSeconds < 0 ||
          !Number.isInteger(this.durationSeconds) ||
          this.durationSeconds < 5 ||
          this.durationSeconds > 30)
      ) {
        throw new Error('Use whole seconds for the start and a duration of 5 to 30 seconds.');
      }
      const query = this.addClip
        ? `?clipStartSeconds=${this.startSeconds}&clipDurationSeconds=${this.durationSeconds}`
        : '';
      const id = await this.processUpload(this.base + '/audio', file, query);
      if (!id) return;
      this.edition.audioId = id;
      this.addClip = false;
      this.audioFile = null;
      input.value = '';
      this.notice.set('Your recording is ready. Save or publish to keep it.');
    });
  }

  private async processUpload(
    path: string,
    body: File | FormData,
    query: string,
    progress = '',
    svg = false
  ) {
    const options =
      body instanceof File
        ? {
            ...inlineErrors(),
            headers: {
              'Content-Type': body.name.toLowerCase().endsWith('.wav') ? 'audio/wav' : 'audio/mpeg',
            },
          }
        : inlineErrors();
    const uploaded = await firstValueFrom(this.http.post<Upload>(path + query, body, options));
    this.busy.set(`Processing ${progress || 'upload'}…`);
    const asset = await poll(
      () => this.get<Upload>(path + '/' + uploaded.id),
      (item) => item.status === 'Ready' || item.status === 'Failed',
      { deadlineMs: 5 * 60 * 1000, active: () => this.alive }
    );
    if (!this.alive) return;
    if (!asset) throw new Error('The upload is still processing. Check again later.');
    if (asset.status === 'Failed') {
      if (
        svg &&
        ['invalid-image', 'unsupported-image', 'image-dimensions', 'image-too-large'].includes(
          asset.errorCode ?? ''
        )
      ) {
        throw new Error(
          'Use a self-contained SVG with a viewBox or dimensions, without scripts, embedded files, stylesheets or external links.'
        );
      }
      throw new Error(processingErrorMessage(asset.errorCode ?? null, this.limits));
    }
    const before = this.work()!;
    const current = await this.readDraft();
    if (
      current.activeReleaseId !== before.activeReleaseId ||
      current.title !== before.title ||
      current.description !== before.description ||
      current.supportUrl !== before.supportUrl ||
      current.color !== before.color ||
      String(labelKeys(current.labels)) !== String(labelKeys(before.labels)) ||
      current.audience !== before.audience ||
      current.price !== before.price ||
      current.paid !== before.paid ||
      current.isPublished !== before.isPublished
    )
      throw new Error('The work changed during upload. Reopen Studio to review it.');
    await this.refresh(current);
    if (!this.alive) return;
    if (body instanceof File) this.edition.clipAudioId = uploaded.clipAudioId ?? null;
    return asset.id;
  }

  protected leave() {
    this.alive = false;
    void this.router.navigateByUrl(this.studioLink());
  }
}
