import { HttpClient } from '@angular/common/http';
import { Component, Injectable, effect, inject, input, signal } from '@angular/core';
import { AuthService } from '@jagveerllc/platform/auth';
import { inlineErrors } from '@jagveerllc/platform/http';
import { ToastService } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import type { WorkView } from './work-view';

/** Whether a work may have the person's name. A yes for one is none for the next. */
@Injectable({ providedIn: 'root' })
export class NameForWorks {
  private readonly http = inject(HttpClient);

  async set(workId: string, shown: boolean): Promise<void> {
    await firstValueFrom(
      this.http.put(`/api/works/${encodeURIComponent(workId)}/name`, { shown }, inlineErrors())
    );
  }
}

/** Whether a work asks for the person's name. */
export const usesName = ({ file }: Pick<WorkView, 'file'>): boolean =>
  [file?.requires, file?.uses].some((names) => names?.includes('person'));

/** The answer on the work's page, where the person can change it. Nothing for a work that never asks. */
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
        <ng-container i18n>It may show my name</ng-container>
      </label>
    }
  `,
})
export class NameForWork {
  protected readonly auth = inject(AuthService);
  private readonly names = inject(NameForWorks);
  private readonly toast = inject(ToastService);
  readonly work = input.required<WorkView>();
  protected readonly asks = () => usesName(this.work());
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
      this.toast.error($localize`Your answer could not be saved. Please try again.`);
    } finally {
      this.busy.set(false);
    }
  }
}
