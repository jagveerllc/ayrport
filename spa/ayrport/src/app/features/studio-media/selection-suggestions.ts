import { HttpClient } from '@angular/common/http';
import { Directive, inject, input, signal, type OnInit } from '@angular/core';
import { inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';

export interface Offer {
  enabled: boolean;
  notice: string;
  actions: string[];
  provider: string;
  disclosure: string;
}

@Directive()
export abstract class SelectionSuggestions implements OnInit {
  protected abstract readonly action: 'notes' | 'layout';
  protected abstract selectionKey(): string;
  private readonly http = inject(HttpClient);
  readonly base = input.required<string>();
  readonly revision = input.required<number>();
  protected readonly offer = signal<Offer | null>(null);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  async ngOnInit() {
    this.busy.set(true);
    try {
      const service = await firstValueFrom(
        this.http.get<Offer>(this.base() + '/draft/suggestions', inlineErrors())
      );
      if (service.enabled && service.actions.includes(this.action)) this.offer.set(service);
    } catch {
      this.offer.set(null);
    } finally {
      this.busy.set(false);
    }
  }

  protected async propose<T extends { requestId: string }>(
    service: Offer,
    kind: string,
    brief: string,
    selection: string,
    revision: number,
    payload: object
  ) {
    const requestId = crypto.randomUUID(),
      draft = this.base() + '/draft';
    const snapshot = await firstValueFrom(
      this.http.get<{ revision: string; releaseId: string | null }>(draft, {
        ...inlineErrors(),
        observe: 'response',
      })
    );
    if (revision !== this.revision() || selection !== this.selectionKey()) return;
    const result = await firstValueFrom(
      this.http.post<T>(
        draft + '/suggestions',
        {
          requestId,
          notice: service.notice,
          kind,
          action: this.action,
          brief,
          ...payload,
          revision: snapshot.body?.revision ?? null,
          releaseId: snapshot.body?.releaseId ?? null,
          releaseRevision: snapshot.headers.get('X-Ayrport-Release-Revision'),
        },
        inlineErrors()
      )
    );

    if (result.requestId !== requestId) throw new Error('Unexpected suggestion.');
    if (revision === this.revision() && selection === this.selectionKey()) return result;
    return;
  }
}
