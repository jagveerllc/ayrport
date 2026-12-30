import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, OnInit, computed, effect, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { AuthService } from '@jagveerllc/platform/auth';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { LoadMore, pagedList } from '@jagveerllc/platform/lists';
import { Dialog } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import { Instance } from '@/core/instance';
import { kindName } from '@/core/kinds';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { studioPath } from '../studio/studio-game';
import { STARTERS, starterDraft, type Starter } from '../studio/studio-starters';
import { RemixOffer, type Offer } from './offer';

type Selection = Starter | Offer;

@Component({
  selector: 'app-remixes',
  imports: [RouterLink, FormsModule, Dialog, RemixOffer, LoadMore],
  templateUrl: './remixes.page.html',
})
export class RemixesPage implements OnInit {
  protected readonly instance = inject(Instance);
  protected readonly auth = inject(AuthService);
  protected readonly workspaces = inject(WorkspaceService);
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly ref = inject(DestroyRef);
  protected readonly kind = kindName;
  protected readonly bundled = STARTERS.filter((s) => s.enabled && this.instance.canRemix(s.kind));
  protected readonly offers = pagedList<Offer>({
    fetch: async (cursor) => {
      const response = await firstValueFrom(
        this.http.get<Offer[]>('/api/remixes', {
          ...inlineErrors(),
          params: cursor ? { cursor } : {},
          observe: 'response',
        })
      );
      return {
        items: (response.body ?? []).filter((item) => this.eligible(item)),
        nextCursor: response.headers.get('X-Ayrport-Next-Cursor'),
      };
    },
    key: (item) => item.grantId!,
    noun: [$localize`title`, $localize`titles`],
  });
  protected readonly selection = signal<Selection | null>(null);
  protected readonly checking = signal(false);
  protected readonly offer = signal<Offer | null>(null);
  protected readonly starter = computed(() => {
    const item = this.selection();
    return item && 'revision' in item ? item : null;
  });
  protected readonly destinations = computed(() =>
    this.workspaces.status() === 'ready'
      ? this.workspaces
          .workspaces()
          .filter((w) => ['Owner', 'Admin', 'Member'].includes(w.role) && w.canPublish)
      : []
  );
  protected readonly destination = signal('');
  protected readonly workspace = computed(() =>
    this.destinations().find((w) => w.id === this.destination())
  );
  protected readonly title = signal('');
  protected readonly accepted = signal(false);
  protected readonly saving = signal(false);
  protected readonly created = signal<string[] | null>(null);
  protected readonly error = signal('');
  protected readonly ready = computed(
    () =>
      !!this.workspace() &&
      !!this.title().trim() &&
      this.title().length <= 200 &&
      (!!this.starter() || (!!this.offer()?.grantId && this.accepted())) &&
      !this.saving() &&
      !this.created()
  );

  // Keep an uncertain request retryable in this page, without storing a title or consent in the browser.
  private attempt?: { fingerprint: string; key: string };
  private read = 0;

  constructor() {
    effect(() => {
      if (this.destination() && !this.workspace()) {
        this.destination.set('');
        this.accepted.set(false);
      }
    });
    let author = this.auth.userId();
    effect(() => {
      if (author === this.auth.userId()) return;
      author = this.auth.userId();
      this.attempt = undefined;
      this.close();
      this.load();
    });
  }

  ngOnInit() {
    this.load();
  }

  protected load() {
    if (this.instance.remixesEnabled) void this.offers.load();
    else this.offers.clear();
  }

  private eligible(item: Offer) {
    return (
      !!item.grantId &&
      (item.kind === 'poem' || item.kind === 'game') &&
      this.instance.canRemix(item.kind)
    );
  }

  protected close() {
    this.read++;
    this.selection.set(null);
    this.offer.set(null);
    this.destination.set('');
    this.accepted.set(false);
    this.title.set('');
    this.error.set('');
    this.created.set(null);
    this.checking.set(false);
  }

  protected async review(item: Selection) {
    this.close();
    const read = this.read;
    this.selection.set(item);
    this.title.set(item.title);
    if (this.auth.isAuthenticated()) void this.workspaces.ensureLoaded();
    if (!('grantId' in item) || !item.grantId) return;
    this.checking.set(true);
    try {
      const offer = await firstValueFrom(
        this.http.get<Offer>('/api/remixes/' + encodeURIComponent(item.grantId), inlineErrors())
      );
      if (read !== this.read) return;
      if (offer.grantId !== item.grantId || !this.eligible(offer)) throw new Error();
      this.offer.set(offer);
      this.title.set(offer.title);
    } catch {
      if (read !== this.read) return;
      this.unavailable();
    } finally {
      if (read === this.read) this.checking.set(false);
    }
  }

  private unavailable() {
    this.error.set(
      $localize`This offer is unavailable. Check the updated list for another starter.`
    );
    this.offer.set(null);
    this.accepted.set(false);
    this.load();
  }

  protected async create() {
    const author = this.auth.userId();
    const ws = this.workspace();
    const offer = this.offer();
    const starter = this.starter();
    const title = this.title().trim();
    if (!this.ready() || !ws || !author || (!starter && !offer)) return;
    const kind = (starter ?? offer!).kind;
    const base = '/api/workspaces/' + encodeURIComponent(ws.id);
    const fingerprint = JSON.stringify([
      ws.id,
      title,
      starter?.id,
      starter?.revision,
      offer?.grantId,
      offer?.digest,
      offer?.termsVersion,
    ]);
    if (this.attempt?.fingerprint !== fingerprint)
      this.attempt = { fingerprint, key: crypto.randomUUID() };
    const requestId = this.attempt.key;
    this.saving.set(true);
    this.error.set('');
    try {
      const result = await firstValueFrom(
        starter
          ? this.http.post<{ id: string }>(
              base + '/games',
              { title, kind, initialDraft: starterDraft(starter, title) },
              { ...inlineErrors(), headers: { 'Idempotency-Key': requestId } }
            )
          : this.http.post<{ id: string }>(
              base + '/remixes',
              {
                grantId: offer!.grantId,
                requestId,
                digest: offer!.digest,
                termsVersion: offer!.termsVersion,
                accepted: true,
                title,
              },
              inlineErrors()
            )
      );
      if (this.ref.destroyed || this.auth.userId() !== author || this.workspace()?.id !== ws.id)
        return;
      const path = studioPath(ws.slug, result);
      if (kind === 'game') path.push('design');
      if (kind === 'story') path.push('write');
      this.created.set(path);
      this.attempt = undefined;
      await this.router.navigate(path);
    } catch (e) {
      if (this.ref.destroyed || this.auth.userId() !== author) return;
      if (e instanceof HttpErrorResponse && (e.status === 403 || e.status === 404)) {
        this.accepted.set(false);
        this.destination.set('');
        void this.workspaces.reload();
        if (offer && e.status === 404) return this.unavailable();
      }
      this.error.set(errorMessage(e));
    } finally {
      this.saving.set(false);
    }
  }
}
