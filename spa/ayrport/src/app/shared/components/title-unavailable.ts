import { HttpErrorResponse } from '@angular/common/http';
import { Component, DOCUMENT, computed, inject, input } from '@angular/core';
import { errorMessage, problemCode } from '@jagveerllc/platform/http';
import { AuthService } from '@jagveerllc/platform/auth';
import { LaunchRefused } from '@/core/work/launch';

/** Whether everyone could open the title once and its publisher has it offline now. */
export function isOffline(failure: unknown): boolean {
  return problemCode(failure) === 'title-offline';
}

/**
 * Says why a title's page, or its play, can't open and what the person can do about it. The page puts its own links
 * inside: `<app-title-unavailable [failure]="error()"><a class="btn" …>Artifact details</a></…>`.
 */
@Component({
  selector: 'app-title-unavailable',
  host: { class: 'block' },
  template: `
    @let view = reason();
    <p class="section-title" role="heading" [attr.aria-level]="level()">{{ view.heading }}</p>
    <p class="mt-3 text-fg-2" role="alert">{{ view.text }}</p>
    <div class="mt-6 flex flex-wrap gap-3">
      @if (view.signIn && !auth.isAuthenticated()) {
        <button type="button" class="btn btn-primary" (click)="auth.login()" i18n>
          Sign in to check access
        </button>
      }
      @if (view.retry) {
        <button type="button" class="btn btn-primary" (click)="reload()" i18n>Try again</button>
      }
      <ng-content />
    </div>
  `,
})
export class TitleUnavailableComponent {
  protected readonly auth = inject(AuthService);
  private readonly document = inject(DOCUMENT);

  /** The failed request, or the page's own words about a title it had to close. */
  readonly failure = input.required<unknown>();
  readonly level = input(1);

  protected readonly reason = computed(() => this.explain(this.failure()));

  protected reload(): void {
    this.document.defaultView?.location.reload();
  }

  private explain(failure: unknown): {
    heading: string;
    text: string;
    signIn?: boolean;
    retry?: boolean;
  } {
    if (typeof failure === 'string')
      return { heading: $localize`This title was closed`, text: failure, retry: true };
    if (failure instanceof LaunchRefused && failure.code === 'browser-storage')
      return {
        heading: $localize`Your browser blocks this title`,
        text: $localize`It lets nothing be stored for a page inside of another one. Allow cookies for this website, or open it in another browser.`,
        retry: true,
      };
    const code = problemCode(failure);
    if (code === 'download-limit')
      return { heading: $localize`Play is paused`, text: errorMessage(failure) };
    // Signed in, a person has a share of their own; signed out, everybody at the same address has one together.
    if (code === 'visitor-download-limit')
      return { heading: $localize`Play is paused`, text: errorMessage(failure), signIn: true };
    if (code === 'title-offline')
      return {
        heading: $localize`This title is offline`,
        text: $localize`Its publisher may bring it back.`,
      };
    const status = failure instanceof HttpErrorResponse ? failure.status : 0;
    // Anything but a clear refusal may work the next time.
    if (status === 0 || status === 429 || status >= 500)
      return {
        heading: $localize`The title couldn’t open`,
        text: errorMessage(failure, { other: $localize`Something went wrong. Try again.` }),
        retry: true,
      };
    return {
      heading: $localize`This title is unavailable`,
      text: $localize`It may be offline or shared with another account.`,
      signIn: true,
    };
  }
}
