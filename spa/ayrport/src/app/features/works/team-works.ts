import { HttpClient } from '@angular/common/http';
import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { inlineErrors } from '@jagveerllc/platform/http';
import { LoadMore, type Page, pagedList } from '@jagveerllc/platform/lists';
import { LoadErrorComponent } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import type { PublicationKind } from '@/api/types';
import { Instance } from '@/core/instance';
import { kindName } from '@/core/kinds';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { WorkTile } from './work-tile';
import type { Card } from './works';

/** The titles shown before the shelf is opened. */
const SHELF = 6;

/** `GET /api/workspaces/{id}/team-works`: what a Team shares with its members, which no public list has. */
export const teamWorksUrl = (workspaceId: string) =>
  `/api/workspaces/${encodeURIComponent(workspaceId)}/team-works`;

/** On a page that lists titles: those that the current Team shares with its members. Without any there is no shelf. */
@Component({
  selector: 'app-team-works',
  imports: [LoadErrorComponent, LoadMore, WorkTile],
  template: `
    @if (team(); as team) {
      @if (works.error() || works.items().length) {
        <section class="mb-12" aria-labelledby="team-works" data-testid="team-works">
          <h2 class="section-title mb-4.5" id="team-works" i18n>Shared with {{ team.name }}</h2>
          @if (works.error(); as error) {
            <app-load-error compact [message]="error" (retry)="works.load()" />
          } @else {
            <div #tiles class="tiles">
              @for (card of shown(); track card.id) {
                <app-work-tile [card]="card" [line]="detail(card)" />
              }
            </div>
            @if (open()) {
              <app-load-more [list]="works" [within]="tiles" label="More works" i18n-label />
            } @else if (shown().length < works.items().length || works.cursor()) {
              <button class="btn btn-secondary mt-5" type="button" (click)="open.set(true)" i18n>
                Show all from this team
              </button>
            }
          }
        </section>
      }
    }
  `,
})
export class TeamWorks {
  private readonly http = inject(HttpClient);
  private readonly instance = inject(Instance);
  /** Only titles of this kind. */
  readonly kind = input<PublicationKind>();
  /** The page's own search, in the API's words. */
  readonly query = input<Record<string, string | readonly string[]>>({});
  protected readonly team = inject(WorkspaceService).team;
  protected readonly works = pagedList<Card>({
    fetch: (cursor) =>
      firstValueFrom(
        this.http.get<Page<Card>>(teamWorksUrl(this.team()!.id), {
          ...inlineErrors(),
          params: {
            ...this.query(),
            ...(this.kind() && { kind: this.kind()! }),
            ...(cursor && { cursor }),
          },
        })
      ),
    noun: [$localize`work`, $localize`works`],
  });
  protected readonly open = signal(false);
  protected readonly shown = computed(() =>
    this.open() ? this.works.items() : this.works.items().slice(0, SHELF)
  );

  /** What the list depends on: the page's order, for one, doesn't change it. */
  private readonly scope = computed(() =>
    JSON.stringify([this.team()?.id, this.kind(), this.query()])
  );

  constructor() {
    effect(() => {
      this.scope();
      untracked(() => {
        this.open.set(false);
        if (this.team()) void this.works.load();
        else this.works.clear();
      });
    });
  }

  /** What there is to say about a title that its page's name doesn't say yet. */
  protected detail(card: Card): string {
    const labels = this.instance.labels(card.kind).brief(card.labels);
    return this.kind() ? labels : [kindName(card.kind), labels].filter(Boolean).join(', ');
  }
}
