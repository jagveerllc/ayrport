import { HttpClient } from '@angular/common/http';
import { Component, Injectable, effect, inject, input, signal } from '@angular/core';
import { AuthService } from '@jagveerllc/platform/auth';
import { firstValueFrom } from 'rxjs';
import type { WorkView } from './work-view';

/** Whether a work may have the person's name. A yes for one is none for the next. */
@Injectable({ providedIn: 'root' })
export class NameForWorks {
  private readonly http = inject(HttpClient);

  /** The app's own message says why it failed, with a link to choose a handle. */
  async set(workId: string, shown: boolean): Promise<void> {
    const url = `/api/works/${encodeURIComponent(workId)}/name`;
    await firstValueFrom(this.http.put(url, { shown }));
  }
}

const has = ({ file }: Pick<WorkView, 'file'>, service: string): boolean =>
  [file?.requires, file?.uses].some((names) => names?.includes(service));

/** Whether a work asks for the person's name. */
export const usesName = (work: Pick<WorkView, 'file'>): boolean => has(work, 'person');

/** The answer on the work's page, where the person can change it. Only for a work that asks for the name or has a scoreboard. */
@Component({
  selector: 'app-name-for-work',
  host: { class: 'block' },
  template: `
    @if (auth.isAuthenticated() && asks()) {
      <label class="mt-6 flex min-h-11 w-fit cursor-pointer items-center gap-2">
        <input
          class="size-5 accent-accent"
          type="checkbox"
          data-testid="name-for-work"
          [checked]="shown()"
          [disabled]="busy()"
          (change)="change(!shown())"
        />
        <ng-container i18n>It may show my name, also beside my scores</ng-container>
      </label>
    }
  `,
})
export class NameForWork {
  protected readonly auth = inject(AuthService);
  private readonly names = inject(NameForWorks);
  readonly work = input.required<WorkView>();
  protected readonly asks = () => usesName(this.work()) || has(this.work(), 'scores');
  protected readonly shown = signal(false);
  protected readonly busy = signal(false);

  constructor() {
    effect(() => this.shown.set(this.work().showsName === true));
  }

  protected async change(shown: boolean): Promise<void> {
    this.busy.set(true);
    this.shown.set(shown);
    try {
      await this.names.set(this.work().id, shown);
    } catch {
      this.shown.set(!shown);
    } finally {
      this.busy.set(false);
    }
  }
}
