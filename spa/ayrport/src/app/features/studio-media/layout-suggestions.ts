import { HttpClient } from '@angular/common/http';
import { Component, inject, input, signal, type OnInit } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';
import type { ArtEditor, ArtEdit } from '../art-editor/art-editor';

interface Offer {
  enabled: boolean;
  notice: string;
  actions: string[];
  provider: string;
  disclosure: string;
}
interface Proposal {
  requestId: string;
  edits: { index: number; x: number; y: number; fill?: string }[];
}

@Component({
  selector: 'app-layout-suggestions',
  imports: [FormsModule],
  template: ` <h3 class="font-semibold">Suggest a layout</h3>
    @if (offer(); as service) {
      <p class="mt-2 text-sm">{{ service.provider }} · {{ service.disclosure }}</p>
      <p class="my-3 text-sm">
        The brief and these positions, sizes and fill colors will be sent for review. Select up to
        16 layers.
      </p>
      @for (layer of editor().selection(); track layer.id) {
        <p class="text-sm">
          {{ $index + 1 }} · {{ layer.x }}, {{ layer.y }} · {{ layer.width }} × {{ layer.height }}
          {{ layer.fill }}
        </p>
      }
      <label class="mt-3 block"
        >Layout or palette brief
        <textarea
          class="input mt-1"
          maxlength="800"
          [(ngModel)]="brief"
          (ngModelChange)="proposal.set(null)"
          [disabled]="busy()"
        ></textarea>
      </label>
      <button
        type="button"
        class="btn btn-secondary my-3"
        (click)="ask(service)"
        [disabled]="
          busy() ||
          !brief.trim() ||
          !editor().selection().length ||
          editor().selection().length > 16
        "
      >
        Send selected settings
      </button>
      @if (proposal(); as result) {
        @if (result.revision === revision() && result.selection === selectionKey()) {
          <p>Proposed positions and colors</p>
          @for (change of result.edits; track change.id) {
            <p class="text-sm">
              {{ change.index + 1 }} · {{ change.x }}, {{ change.y }} {{ change.fill }}
            </p>
          }
          <button class="btn btn-primary mt-3" type="button" (click)="apply(result.edits)">
            Apply changes
          </button>
          <button class="btn btn-secondary" type="button" (click)="proposal.set(null)">
            Reject
          </button>
        } @else {
          <p>The selection changed. Review a new suggestion.</p>
        }
      }
    } @else {
      <p class="my-2 text-sm">
        {{
          busy()
            ? 'Checking availability…'
            : 'Layout suggestions are unavailable. You can still edit all layers.'
        }}
      </p>
    }
    @if (error()) {
      <p role="alert" class="text-danger-fg">{{ error() }}</p>
    }`,
})
export class LayoutSuggestions implements OnInit {
  private readonly http = inject(HttpClient);
  readonly base = input.required<string>();
  readonly kind = input.required<string>();
  readonly editor = input.required<ArtEditor>();
  readonly revision = input.required<number>();
  protected readonly offer = signal<Offer | null>(null);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly proposal = signal<{
    revision: number;
    selection: string;
    edits: (ArtEdit & { index: number })[];
  } | null>(null);
  protected brief = '';
  protected selectionKey() {
    return JSON.stringify(this.editor().selection());
  }
  async ngOnInit() {
    this.busy.set(true);
    try {
      const service = await firstValueFrom(
        this.http.get<Offer>(this.base() + '/draft/suggestions', inlineErrors())
      );
      if (service.enabled && service.actions.includes('layout')) this.offer.set(service);
    } catch {
      this.offer.set(null);
    } finally {
      this.busy.set(false);
    }
  }
  protected async ask(service: Offer) {
    this.proposal.set(null);
    this.error.set('');
    this.busy.set(true);
    const revision = this.revision(),
      selection = this.selectionKey(),
      items = this.editor().selection();
    const brief = this.brief,
      requestId = crypto.randomUUID(),
      draft = this.base() + '/draft';
    try {
      const snapshot = await firstValueFrom(
        this.http.get<{ revision: string; releaseId: string | null }>(draft, {
          ...inlineErrors(),
          observe: 'response',
        })
      );
      if (revision !== this.revision() || selection !== this.selectionKey()) return;
      const boxes = items.map(({ x, y, width, height, fill }) => ({
        x: Math.round(x!),
        y: Math.round(y!),
        width: Math.round(width!),
        height: Math.round(height!),
        fill: fill || null,
      }));
      const result = await firstValueFrom(
        this.http.post<Proposal>(
          draft + '/suggestions',
          {
            requestId,
            notice: service.notice,
            kind: this.kind(),
            action: 'layout',
            brief,
            boxes,
            revision: snapshot.body?.revision ?? null,
            releaseId: snapshot.body?.releaseId ?? null,
            releaseRevision: snapshot.headers.get('X-Ayrport-Release-Revision'),
          },
          inlineErrors()
        )
      );
      if (result.requestId !== requestId || result.edits.some((e) => !items[e.index]))
        throw new Error('Invalid selection');
      const edits = result.edits.map(({ index, x, y, fill }) => ({
        index,
        id: items[index].id,
        x,
        y,
        ...(fill ? { fill } : {}),
      }));
      this.proposal.set({ revision, selection, edits });
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
  protected apply(edits: (ArtEdit & { index: number })[]) {
    try {
      this.editor().applyEdits(
        edits.map((e) => ({ id: e.id, x: e.x, y: e.y, ...(e.fill ? { fill: e.fill } : {}) }))
      );
      this.proposal.set(null);
    } catch {
      this.error.set('Could not apply these changes to the selected layers.');
    }
  }
}
