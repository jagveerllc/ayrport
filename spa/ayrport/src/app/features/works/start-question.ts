import {
  Component,
  ElementRef,
  Injector,
  effect,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { AuthService } from '@jagveerllc/platform/auth';
import { wordFor } from '@/core/work/words';
import { takeFreeFocus } from '@/shared/utils/free-focus';
import { NameForWorks } from './name-for-works';
import type { WorkView } from './work-view';

/**
 * What stands between a person and the start of a work: it needs something that isn't here (`missing`), an account
 * (`members`), or the person came to a friend's room without one (`room`). `name` asks whether the work may have the
 * person's name.
 */
export type StartQuestionKind = 'missing' | 'members' | 'room' | 'name';

@Component({
  selector: 'app-start-question',
  host: { class: 'card block', '[attr.data-testid]': "'start-' + kind()" },
  template: `
    @switch (kind()) {
      @case ('missing') {
        <h2 class="section-title" tabindex="-1" i18n>This can't start here</h2>
        <p class="mt-2 text-fg-2" i18n>It needs what this browser or this page doesn't have:</p>
        <ul class="mt-2 list-disc pl-5">
          @for (name of missing(); track name) {
            <li>{{ word(name) }}</li>
          }
        </ul>
      }
      @case ('members') {
        <h2 class="section-title" tabindex="-1" i18n>Sign in to play this together</h2>
        <p class="mt-2 text-fg-2" i18n>
          It needs rooms for several players, and those need accounts.
        </p>
        <div class="mt-5">
          <button type="button" class="btn btn-primary" (click)="auth.login()" i18n>Sign in</button>
        </div>
      }
      @case ('room') {
        <h2 class="section-title" tabindex="-1" i18n>You're invited to play together</h2>
        <p class="mt-2 text-fg-2" i18n>Sign in to join your friend's room.</p>
        <div class="mt-5 flex flex-wrap gap-3">
          <button type="button" class="btn btn-primary" (click)="auth.login()" i18n>Sign in</button>
          <button type="button" class="btn btn-secondary" (click)="answered.emit()" i18n>
            Play without joining
          </button>
        </div>
      }
      @case ('name') {
        <h2 class="section-title" tabindex="-1" i18n>May it have your name?</h2>
        <p class="mt-2 text-fg-2" i18n>
          <bdi [attr.lang]="work().language">{{ work().title }}</bdi> can call you by the name on
          your profile, which then also stands beside your scores. It gets nothing else about you,
          and you can change this on its page.
        </p>
        <div class="mt-5 flex flex-wrap gap-3">
          <button
            type="button"
            class="btn btn-primary"
            [disabled]="busy()"
            (click)="show(true)"
            i18n
          >
            Show my name
          </button>
          <button
            type="button"
            class="btn btn-secondary"
            [disabled]="busy()"
            (click)="show(false)"
            i18n
          >
            Play without it
          </button>
        </div>
      }
    }
  `,
})
export class StartQuestion {
  protected readonly auth = inject(AuthService);
  private readonly names = inject(NameForWorks);
  readonly kind = input.required<StartQuestionKind>();
  readonly work = input.required<Pick<WorkView, 'id' | 'title' | 'language'>>();
  readonly missing = input<readonly string[]>([]);
  /** The work can start now. */
  readonly answered = output();
  protected readonly word = wordFor;
  protected readonly busy = signal(false);

  constructor() {
    const { nativeElement: host } = inject<ElementRef<HTMLElement>>(ElementRef);
    const injector = inject(Injector);
    effect(() => {
      this.kind();
      takeFreeFocus(() => host.querySelector('h2'), injector);
    });
  }

  protected async show(shown: boolean): Promise<void> {
    this.busy.set(true);
    const saved = await this.names.set(this.work().id, shown).then(
      () => true,
      () => false
    );
    this.busy.set(false);
    // After a yes that didn't get through, the person can choose a handle or play without the name.
    if (saved || !shown) this.answered.emit();
  }
}
