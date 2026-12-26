import { HttpClient } from '@angular/common/http';
import { Component, DestroyRef, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ReportButton } from '@jagveerllc/platform/accounts';
import { inlineErrors } from '@jagveerllc/platform/http';
import { PageTitle } from '@jagveerllc/platform/shell';
import { Instance } from '@/core/instance';
import { AuthService } from '@jagveerllc/platform/auth';
import { AUTOSAVE, AutosaveStore } from '@/core/autosave-store';
import { onReturn } from '@/core/page-history';
import { TitleUnavailableComponent } from '@/shared/components/title-unavailable';
import { ConfirmDialogComponent } from '@jagveerllc/platform/ui';
import { Icon } from '@/shared/components/icon';
import { Buy } from '@/shared/titles/buy';
import { KindLine } from '@/shared/titles/kind-line';
import { MadeBy } from '@/shared/titles/made-by';
import { opening } from '@/shared/titles/opening';
import { SaveRound } from '@/shared/titles/save-round';
import { ShareRound } from '@/shared/titles/share-round';
import { TitleColor, colorBar } from '@/shared/titles/title-color';
import { TitleName } from '@/shared/titles/title-name';
import { LabelLinks } from '@/shared/components/label-links';
import { SupportLinkComponent } from '@/shared/components/support-link';
import { DiscussionComponent } from '../discussion/discussion';
import { PlayerDataApi, type SavedSlot } from '../saves/player-data-api';
import { GameGalleryComponent } from '../games/game-gallery';
import { CoverComponent } from './cover';
import {
  bookmarkLabel,
  deviceBookmark,
  isStory,
  languageName,
  type StoryCard,
  StoryApi,
  studioLink,
  verbFor,
} from './story';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';
import { likesOf, needsNotice } from '../games/game-card';
import { ContentNoticeComponent, ContentNotesComponent } from '../games/content-notice';
import { FeatureButton } from '../games/feature-button';
import { formatDuration } from '@/shared/utils/duration';

interface Sample {
  gameletId: string;
  title: string;
  durationSeconds: number;
}
type Action = 'restart' | 'remove';

@Component({
  selector: 'app-story-detail',
  imports: [
    RouterLink,
    Buy,
    ConfirmDialogComponent,
    ReportButton,
    CoverComponent,
    GameGalleryComponent,
    Icon,
    KindLine,
    MadeBy,
    SaveRound,
    ShareRound,
    TitleColor,
    TitleName,
    DiscussionComponent,
    RegionDatePipe,
    TitleUnavailableComponent,
    ContentNoticeComponent,
    ContentNotesComponent,
    FeatureButton,
    SupportLinkComponent,
    LabelLinks,
  ],
  templateUrl: './story-detail.page.html',
})
export class StoryDetailPage {
  protected readonly auth = inject(AuthService);
  private readonly instance = inject(Instance);
  /** Where the list of stories is, or the front page where stories aren't listed. */
  protected readonly list = this.instance.listPath('story');
  private readonly title = inject(PageTitle);
  private readonly http = inject(HttpClient);
  private readonly api = inject(StoryApi);
  private readonly data = inject(PlayerDataApi);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly params = toSignal(this.route.paramMap, {
    initialValue: this.route.snapshot.paramMap,
  });
  private readonly query = toSignal(this.route.queryParamMap, {
    initialValue: this.route.snapshot.queryParamMap,
  });
  protected readonly preview = computed(() => this.query().get('preview') === 'true');
  protected readonly studio = computed(() =>
    studioLink(this.query().get('workspace'), this.params().get('storyId'))
  );
  protected readonly launchQuery = computed(() =>
    this.preview()
      ? {
          preview: true,
          release: this.query().get('release'),
          workspace: this.query().get('workspace'),
        }
      : {}
  );
  protected readonly card = signal<StoryCard | null>(null);
  /** Why the page can't show the story. */
  protected readonly failure = signal<unknown>(null);
  protected readonly refresh = signal(0);
  protected readonly bookmarksReady = signal(false);
  protected readonly usingCloud = computed(() => this.auth.isAuthenticated());
  protected readonly slot = signal<SavedSlot | null>(null);
  protected readonly bookmark = computed(() => bookmarkLabel(this.slot()));
  protected readonly samples = signal<Sample[]>([]);
  protected readonly dialog = signal<Action | null>(null);
  protected readonly busy = signal(false);
  protected readonly problem = signal('');
  protected readonly likesOf = likesOf;
  protected readonly time = (value: number, unit: 'second' | 'minute') =>
    formatDuration(value, unit, 'short');
  protected readonly language = languageName;
  protected readonly notice = needsNotice;
  protected readonly opening = opening;
  /** Whether the first screen of a phone has said all of it. */
  protected readonly said = (text: string) => opening(text) === text.trim() || null;
  /** How long it takes, and whether somebody reads it aloud. */
  protected readonly facts = computed(() => {
    const story = this.card()?.story;
    if (!story) return [];
    return [this.time(story.minutes, 'minute'), ...(story.narrated ? [$localize`narrated`] : [])];
  });
  private epoch = 0;
  protected readonly action = computed(() => {
    if (this.preview()) return $localize`Open preview`;
    // A terminal scene may still contain unread paragraphs or an unfinished narration.
    return this.bookmark() ? $localize`Resume` : verbFor(this.card()!);
  });
  protected readonly restartLabel = computed(() =>
    this.bookmark()?.completed ? $localize`Read again` : $localize`Start again`
  );
  protected readonly confirm = computed(() => {
    switch (this.dialog()) {
      case 'remove':
        return {
          title: $localize`Remove this bookmark?`,
          message: this.usingCloud()
            ? $localize`This clears your account bookmark for this story on every device.`
            : $localize`This clears the bookmark for everyone using this browser.`,
          button: $localize`Remove bookmark`,
        };
      default:
        return {
          title: $localize`Start again?`,
          message: $localize`Open the first chapter. Your previous place stays protected until you choose to replace it.`,
          button: $localize`Start again`,
        };
    }
  });

  constructor() {
    colorBar(() => {
      const card = this.card();
      return card && !needsNotice(card) ? (card.color ?? null) : undefined;
    });
    inject(DestroyRef).onDestroy(() => this.epoch++);
    onReturn(() => {
      const card = this.card();
      if (card && !this.preview() && !needsNotice(card) && !card.purchase)
        void this.readBookmarks(card.id, this.epoch);
    });
    effect(() => {
      const id = this.params().get('storyId') ?? '';
      const preview = this.preview();
      this.auth.userId();
      this.refresh();
      const epoch = ++this.epoch;
      this.card.set(null);
      this.samples.set([]);
      this.slot.set(null);
      this.bookmarksReady.set(false);
      this.failure.set(null);
      this.problem.set('');
      this.dialog.set(null);
      this.busy.set(false);
      this.title.set($localize`Story`);
      if (this.auth.loading()) return;
      untracked(() => void this.fetch(id, preview, epoch));
    });
  }

  private async fetch(id: string, preview: boolean, epoch: number) {
    try {
      const card = await firstValueFrom(this.api.story(id, preview));
      if (epoch !== this.epoch) return;
      if (!isStory(card)) throw new Error('Unavailable');
      this.card.set(card);
      if (needsNotice(card)) return;
      this.title.set(card.title);
      if (preview || card.purchase) return;
      void this.readBookmarks(card.id, epoch);
      if (this.instance.storyExcerpts && card.suitability !== 'mature') {
        this.http
          .get<Sample[]>(
            '/api/stories/' + encodeURIComponent(card.id) + '/excerpts',
            inlineErrors()
          )
          .subscribe({
            next: (samples) => {
              if (epoch === this.epoch) this.samples.set(samples);
            },
            error: () => undefined,
          });
      }
    } catch (error) {
      if (epoch !== this.epoch) return;
      this.failure.set(error);
    }
  }

  private async readBookmarks(id: string, epoch: number) {
    try {
      const active = this.usingCloud()
        ? await this.data.autosave(id)
        : this.auth.isAuthenticated()
          ? null
          : await deviceBookmark(id).catch(() => null);
      if (epoch !== this.epoch) return;
      this.slot.set(active);
      this.bookmarksReady.set(true);
    } catch {
      if (epoch === this.epoch)
        this.problem.set($localize`Couldn’t check your bookmark. Try again before making changes.`);
    }
  }

  protected open(intent: 'listen' | 'restart' | 'resume' = 'resume') {
    const card = this.card();
    if (!card || needsNotice(card)) return;
    void this.router.navigate(['/stories', card.id, 'read'], {
      queryParams: this.launchQuery(),
      state: { storyIntent: intent },
    });
  }

  protected async apply() {
    const item = this.card(),
      epoch = this.epoch;
    if (!item || this.busy()) return;
    if (this.dialog() === 'restart') {
      this.dialog.set(null);
      this.open('restart');
      return;
    }
    this.busy.set(true);
    this.problem.set('');
    try {
      const slot = this.slot();
      if (slot && this.usingCloud())
        await firstValueFrom(this.data.deleteAutosave(item.id, slot.revision));
      else if (slot)
        await AutosaveStore.forGuest(item.id)?.guestRequest('deleteSave', {
          slot: AUTOSAVE,
          expectedRevision: slot.revision,
        });
      if (epoch === this.epoch) this.refresh.update((n) => n + 1);
    } catch {
      if (epoch === this.epoch)
        this.problem.set(
          $localize`This bookmark may have changed. Reload and review it before trying again.`
        );
    } finally {
      if (epoch === this.epoch) {
        this.dialog.set(null);
        this.busy.set(false);
      }
    }
  }

  protected download() {
    const item = this.card(),
      slot = this.slot();
    if (!item || !slot) return;
    const url = URL.createObjectURL(
      new Blob([JSON.stringify(slot.data, null, 2)], { type: 'application/json' })
    );
    const a = document.createElement('a');
    a.href = url;
    a.download = item.slug + '-bookmark.json';
    a.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  }

  protected async like() {
    if (!this.auth.isAuthenticated()) {
      void this.auth.login();
      return;
    }
    const item = this.card(),
      epoch = this.epoch;
    if (!item || this.busy() || needsNotice(item)) return;
    this.busy.set(true);
    try {
      const url = '/api/games/' + encodeURIComponent(item.id) + '/like';
      type Like = { liked: boolean; likes: number };
      const result = await firstValueFrom(
        item.liked
          ? this.http.delete<Like>(url, inlineErrors())
          : this.http.put<Like>(url, null, inlineErrors())
      );
      if (epoch === this.epoch)
        this.card.set({ ...item, liked: result.liked, likes: result.likes });
    } catch {
      if (epoch === this.epoch)
        this.problem.set($localize`Your like could not be saved. Please try again.`);
    } finally {
      if (epoch === this.epoch) this.busy.set(false);
    }
  }
}
