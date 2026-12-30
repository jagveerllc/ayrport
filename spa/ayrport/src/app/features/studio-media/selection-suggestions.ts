import { HttpClient } from '@angular/common/http';
import { DestroyRef, Directive, inject, input, signal, type OnInit } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom, type Observable } from 'rxjs';

export interface Offer {
  enabled: boolean;
  notice: string;
  actions: string[];
  provider: string;
  disclosure: string;
}

export interface SelectionSnapshot {
  base: string;
  revision: number;
  selectionKey: string;
  brief: string;
}

@Directive()
export abstract class SelectionSuggestions<Selection, Review> implements OnInit {
  protected abstract readonly action: 'notes' | 'layout';
  protected abstract readonly editor: () => { selection(): Selection };
  private readonly http = inject(HttpClient);
  private readonly destroy = inject(DestroyRef);
  readonly base = input.required<string>();
  readonly revision = input.required<number>();
  protected readonly offer = signal<Offer | null>(null);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly review = signal<Review | null>(null);
  protected brief = '';

  private request<T>(source: Observable<T>) {
    return firstValueFrom(source.pipe(takeUntilDestroyed(this.destroy)));
  }

  async ngOnInit() {
    this.busy.set(true);
    const base = this.base();
    try {
      const service = await this.request(
        this.http.get<Offer>(base + '/draft/suggestions', inlineErrors())
      );
      if (this.destroy.destroyed || base !== this.base()) return;
      if (service.enabled && service.actions.includes(this.action)) this.offer.set(service);
    } catch {
      // The default unavailable state leaves the editor usable.
    } finally {
      if (!this.destroy.destroyed) this.busy.set(false);
    }
  }

  protected selectionKey(selection: Selection) {
    return JSON.stringify(selection);
  }

  protected current(source: SelectionSnapshot) {
    return (
      !this.destroy.destroyed &&
      source.base === this.base() &&
      source.revision === this.revision() &&
      source.brief === this.brief &&
      source.selectionKey === this.selectionKey(this.editor().selection())
    );
  }

  private checkSelection(source: SelectionSnapshot) {
    if (this.current(source)) return true;
    if (!this.destroy.destroyed) this.error.set('The selection changed. Review it and ask again.');
    return false;
  }

  protected async propose<T extends { requestId: string }>(
    service: Offer,
    kind: string,
    selection: Selection,
    payload: object,
    toReview: (result: T, source: SelectionSnapshot) => Review
  ) {
    if (this.destroy.destroyed || this.busy() || !this.brief.trim()) return;
    this.busy.set(true);
    this.error.set('');
    this.review.set(null);
    const source = {
      base: this.base(),
      revision: this.revision(),
      selectionKey: this.selectionKey(selection),
      brief: this.brief,
    };
    const draft = source.base + '/draft';
    try {
      const snapshot = await this.request(
        this.http.get<{ revision: string; releaseId: string | null }>(draft, {
          ...inlineErrors(),
          observe: 'response',
        })
      );
      // A completed request can still resume after the panel closes.
      if (!this.checkSelection(source)) return;
      const requestId = crypto.randomUUID();
      const result = await this.request(
        this.http.post<T>(
          draft + '/suggestions',
          {
            requestId,
            notice: service.notice,
            kind,
            action: this.action,
            brief: source.brief,
            ...payload,
            revision: snapshot.body?.revision ?? null,
            releaseId: snapshot.body?.releaseId ?? null,
            releaseRevision: snapshot.headers.get('X-Ayrport-Release-Revision'),
          },
          inlineErrors()
        )
      );
      if (!this.checkSelection(source)) return;
      if (result.requestId !== requestId) throw new Error('Unexpected suggestion.');
      this.review.set(toReview(result, source));
    } catch (e) {
      if (!this.destroy.destroyed) this.error.set(errorMessage(e));
    } finally {
      if (!this.destroy.destroyed) this.busy.set(false);
    }
  }
}
