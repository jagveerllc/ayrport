import { Component, computed, input } from '@angular/core';
import type { Offer } from './studio-sale';

/** The way to being paid. Accounts shows the same steps, in the same words, on the seller's page. */
const STEPS = [
  {
    key: 'apply',
    name: 'Apply as a seller',
    text: 'A few questions about you and your work. It takes a few minutes.',
    link: 'Open the application',
  },
  {
    key: 'review',
    name: 'Wait for the review',
    text: 'Your application is being checked. You get an email once it is decided.',
    link: 'See your application',
  },
  {
    key: 'payouts',
    name: 'Set up your payouts',
    text: 'Stripe asks who you are and where to send your money. Nobody can pay you before that.',
    link: 'Go to your payouts',
  },
] as const;

/** How far somebody is who wants to be paid, with the one thing to do now. Gone once nothing is missing. */
@Component({
  selector: 'app-studio-seller-steps',
  template: `
    @if (steps(); as steps) {
      <div class="box grid gap-3 p-3 text-sm" data-testid="seller-steps">
        <p class="font-medium text-fg" id="seller-steps">Before anyone can pay you</p>
        <ol class="grid gap-3" aria-labelledby="seller-steps">
          @for (step of steps; track step.key; let number = $index) {
            <li class="flex gap-3" [attr.aria-current]="step.state === 'now' ? 'step' : null">
              <span
                class="grid size-6 flex-none place-items-center rounded-full border text-xs font-semibold"
                [class]="
                  step.state === 'done'
                    ? 'border-success-fg text-success-fg'
                    : step.state === 'now'
                      ? 'border-accent-fg text-accent-fg'
                      : 'border-line text-fg-3'
                "
                aria-hidden="true"
                >{{ step.state === 'done' ? '✓' : number + 1 }}</span
              >
              <span class="min-w-0">
                <span [class]="step.state === 'now' ? 'font-medium text-fg' : 'text-fg-2'">{{
                  step.name
                }}</span>
                @if (step.state === 'done') {
                  <span class="sr-only">, done</span>
                } @else if (step.state === 'now') {
                  <span class="block text-fg-2"
                    >{{ step.text }}
                    @if (page(); as url) {
                      <a class="link" [href]="url" target="_blank" rel="noopener">{{
                        step.link
                      }}</a>
                    }
                  </span>
                }
              </span>
            </li>
          }
        </ol>
      </div>
    }
  `,
})
export class StudioSellerStepsComponent {
  /** What is still to do, or nothing. */
  readonly missing = input.required<Offer['seller']>();
  /** The seller's page in Accounts. */
  readonly page = input<string | null>();
  protected readonly steps = computed(() => {
    const seller = this.missing();
    if (!seller || seller === 'ready') return null;
    const now = Math.max(
      0,
      STEPS.findIndex((step) => step.key === seller)
    );
    return STEPS.map((step, index) => ({
      ...step,
      ...(seller === 'attention' &&
        index === now && {
          text: 'Something about your application needs your attention before you can sell.',
          link: 'Open your application',
        }),
      state: index < now ? 'done' : index === now ? 'now' : 'later',
    }));
  });
}
