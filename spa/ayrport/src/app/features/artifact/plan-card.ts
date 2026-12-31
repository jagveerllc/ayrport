import { Component, computed, input, output } from '@angular/core';
import { Markdown } from '@jagveerllc/platform/markdown';
import { about, money } from './asks';
import { PLAN, answerIn, withAnswer, withoutAnswer } from './change';
import { textIn } from './contents';
import { textOf } from './project';
import type { ProjectSession } from './project-session';

/** What a work will be, before it is made: the plan, the one question about it, and what making it costs. */
@Component({
  selector: 'app-plan-card',
  imports: [Markdown],
  template: `
    @let asks = session().asks;
    <section class="card min-w-0" aria-labelledby="plan-title" data-testid="plan">
      <p class="eyebrow">The plan</p>
      <h2 id="plan-title" class="section-title wrap-anywhere">{{ title() }}</h2>
      <app-markdown class="mt-4 block text-fg-2" [text]="shown()" [headingLevel]="3" />
      @if (question(); as asked) {
        <fieldset class="mt-6" [disabled]="locked()">
          <legend class="font-semibold text-fg">{{ asked.text }}</legend>
          <div class="mt-3 grid gap-2">
            @for (choice of asked.answers; track choice) {
              <label class="box flex cursor-pointer items-start gap-3 p-3 text-sm">
                <input
                  type="radio"
                  name="plan-answer"
                  class="mt-1"
                  [value]="choice"
                  [checked]="answer() === choice"
                  (change)="choose(choice)"
                />
                <span class="wrap-anywhere">{{ choice }}</span>
              </label>
            }
          </div>
        </fieldset>
      }
      @if (making()) {
        <p class="mt-6 text-fg-2">
          It is being made from this. That usually takes two to four minutes.
        </p>
      } @else {
        <div class="mt-6 flex flex-wrap items-center gap-3">
          <button
            type="button"
            class="btn btn-primary min-h-11"
            [disabled]="locked()"
            (click)="asks.start('Make')"
          >
            Make it{{ about(asks.price('Make')) }}
          </button>
          <button type="button" class="btn btn-ghost" (click)="write.emit(path)">
            Edit the plan
          </button>
        </div>
        <p class="mt-3 text-xs text-fg-3">
          {{
            asks.plays()
              ? 'It is played on a wide screen and on a phone before you get it, and repaired when something is wrong.'
              : 'It is checked before you get it.'
          }}
          @if (money(asks.price('Make')?.most ?? 0); as most) {
            All of it never costs more than {{ most }}.
          }
        </p>
      }
    </section>
  `,
})
export class PlanCard {
  readonly session = input.required<ProjectSession>();
  readonly disabled = input(false);
  /** Opens the file with the plan. */
  readonly write = output<string>();

  protected readonly path = PLAN;
  protected readonly about = about;
  protected readonly money = money;
  protected readonly plan = computed(() => textOf(this.session().project(), PLAN));
  protected readonly title = computed(() => textIn(this.session().list(), 'title'));
  protected readonly locked = computed(
    () => this.disabled() || this.session().asks.busy() || this.session().locked()
  );
  protected readonly making = computed(() => this.session().asks.running()?.kind === 'Make');
  /** The last plan can have one. */
  protected readonly question = computed(() => {
    if (this.making()) return null;
    const last = this.session()
      .asks.all()
      .filter(({ ask }) => ask.kind === 'Plan' && ask.state === 'Ready')
      .at(-1)?.ask;
    return last?.outcome === 'Kept' ? last.question : null;
  });
  protected readonly answer = computed(() => answerIn(this.plan(), this.question()?.text ?? ''));
  /** The answer isn't there twice. */
  protected readonly shown = computed(() => {
    const question = this.question();
    return question ? withoutAnswer(this.plan(), question.text) : this.plan();
  });

  protected choose(answer: string) {
    const session = this.session();
    session.edit({ project: withAnswer(session.project()!, this.question()!.text, answer) });
  }
}
