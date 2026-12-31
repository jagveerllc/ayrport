import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  Component,
  ElementRef,
  Injectable,
  computed,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';
import { Instance } from '@/core/instance';
import { takeFreeFocus } from '@/shared/utils/free-focus';
import { type WorkAccessibility, type WorkView, flashes } from './work-view';

/** What the notice is about: a card of Explore has it beside its content, the work's page in the file. */
export type NoticeCard = Pick<
  WorkView,
  'id' | 'language' | 'content' | 'requiresAcknowledgement'
> & {
  accessibility?: WorkAccessibility;
};

/** The works that flash which the person said yes to. It holds until the page is loaded anew. */
@Injectable({ providedIn: 'root' })
export class FlashingConsent {
  private readonly agreed = signal<ReadonlySet<string>>(new Set());

  /** Whether the person still has to say yes before anything of the work runs. */
  asks({ id, accessibility }: NoticeCard): boolean {
    return flashes(accessibility) && !this.agreed().has(id);
  }

  agree(id: string): void {
    this.agreed.update((ids) => new Set(ids).add(id));
  }
}

/**
 * Asks before a work with mature themes shows, and before one that flashes starts, with what its maker says about it.
 * The server remembers the first answer for the browser session.
 */
@Component({
  selector: 'app-content-notice',
  host: { class: 'block' },
  imports: [RouterLink],
  template: `
    <div class="max-w-xl" [class.card]="!inFeed()">
      @if (card().requiresAcknowledgement) {
        <p class="eyebrow mb-3" i18n>Mature themes</p>
      }
      <p class="section-title" role="heading" tabindex="-1" [attr.aria-level]="level()">
        <ng-container i18n>Before you open</ng-container>
      </p>
      @if (card().requiresAcknowledgement) {
        <p class="mt-3 text-base" data-asks="mature" i18n>
          Its maker says that it is for adults, because of this:
        </p>
        <ul class="mt-2 list-disc pl-5 text-base">
          @for (note of card().content?.notes; track $index) {
            <li>
              <bdi [attr.lang]="card().language">{{ note }}</bdi>
            </li>
          }
        </ul>
      }
      @if (flashing()) {
        <p class="mt-3 text-base" data-asks="flashing" i18n>
          Its maker says that it flashes. That can cause a seizure in people with photosensitive
          epilepsy.
        </p>
      }
      @if (problem()) {
        <p class="mt-3 text-sm text-danger-fg" role="alert">{{ problem() }}</p>
      }
      <div class="mt-6 flex flex-wrap gap-3">
        <button
          type="button"
          class="btn btn-primary min-h-11"
          [disabled]="busy()"
          (click)="confirm()"
        >
          <ng-container i18n>Show this artifact</ng-container>
        </button>
        @if (inFeed()) {
          <button
            type="button"
            class="btn btn-secondary min-h-11"
            [disabled]="busy()"
            (click)="skipped.emit()"
            i18n
          >
            Skip
          </button>
        } @else {
          <a class="btn btn-secondary min-h-11" [routerLink]="instance.listPath" i18n>Go back</a>
        }
      </div>
    </div>
  `,
})
export class ContentNoticeComponent {
  private readonly http = inject(HttpClient);
  private readonly consent = inject(FlashingConsent);
  protected readonly instance = inject(Instance);
  readonly card = input.required<NoticeCard>();
  readonly level = input(1);
  /** On a card of Explore, where the way on is the next card. */
  readonly inFeed = input(false);
  readonly confirmed = output();
  readonly skipped = output();
  protected readonly flashing = computed(() => flashes(this.card().accessibility));
  protected readonly busy = signal(false);
  protected readonly problem = signal('');

  constructor() {
    const { nativeElement: host } = inject<ElementRef<HTMLElement>>(ElementRef);
    takeFreeFocus(() => host.querySelector('[role=heading]'));
  }

  protected async confirm(): Promise<void> {
    const { id, content, requiresAcknowledgement } = this.card();
    this.busy.set(true);
    this.problem.set('');
    try {
      if (requiresAcknowledgement)
        await firstValueFrom(
          this.http.post(
            `/api/works/${encodeURIComponent(id)}/acknowledge`,
            { notes: content?.notes ?? [] },
            inlineErrors()
          )
        );
      if (this.flashing()) this.consent.agree(id);
      this.confirmed.emit();
    } catch (error) {
      this.problem.set(
        error instanceof HttpErrorResponse && error.status === 409
          ? $localize`What its maker says has changed. Reload to see it.`
          : $localize`Your answer could not be saved. Please try again.`
      );
    } finally {
      this.busy.set(false);
    }
  }
}

/** What the maker says to know before opening it, on a title's page; nothing without any. */
@Component({
  selector: 'app-content-notes',
  host: { class: 'block' },
  template: `
    @let content = card().content;
    @if (content?.audience === 'mature' || content?.notes?.length) {
      <p class="mt-5" data-testid="content-notes">
        <strong>
          @if (content?.audience === 'mature') {
            <ng-container i18n>Mature themes</ng-container>
          } @else {
            <ng-container i18n>Content notes</ng-container>
          }
        </strong>
        @for (note of content?.notes; track $index) {
          · <bdi [attr.lang]="card().language">{{ note }}</bdi>
        }
      </p>
    }
    @if (flashing()) {
      <p class="mt-5">
        <strong i18n>It flashes</strong>&ngsp;
        <ng-container i18n
          >· That can cause a seizure in people with photosensitive epilepsy.</ng-container
        >
      </p>
    }
  `,
})
export class ContentNotesComponent {
  readonly card = input.required<WorkView>();
  protected readonly flashing = computed(() => flashes(this.card().file?.accessibility));
}
