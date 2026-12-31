import {
  Component,
  DOCUMENT,
  type ElementRef,
  Injector,
  afterNextRender,
  computed,
  effect,
  inject,
  input,
  output,
  viewChild,
} from '@angular/core';
import { type Finding, findingOf } from './findings';
import { CONTENTS } from './project';
import type { ProjectSession } from './project-session';

/** What keeps a draft from being a version, and what is worth a look. The packer says it, as it would when it packs. */
@Component({
  selector: 'app-studio-check',
  template: `
    @if (!session().project()) {
      <p class="text-fg-2">Open the files under Make first.</p>
    } @else if (session().checked(); as result) {
      <section
        #card
        tabindex="-1"
        class="card max-w-3xl"
        aria-labelledby="check-title"
        data-testid="draft-check"
      >
        <div role="status">
          <h2 id="check-title" class="section-title">
            @if (errors().length) {
              {{ errors().length === 1 ? 'One thing' : errors().length + ' things' }} to fix
            } @else {
              Ready to publish
            }
          </h2>
        </div>
        @if (!errors().length) {
          <p class="mt-2 text-fg-2">
            Nothing keeps it from being a version. Play it once more before others do.
          </p>
        }
        @for (group of groups(); track group.title) {
          @if (group.title) {
            <h3 class="mt-6 card-title">{{ group.title }}</h3>
            @if (removable().length > 1) {
              <button
                type="button"
                class="btn btn-secondary btn-sm mt-3"
                [disabled]="session().locked()"
                (click)="clean(removable())"
              >
                Take hidden details out of all {{ removable().length }} files
              </button>
            }
          }
          <ul class="mt-4 grid gap-3">
            @for (one of group.findings; track $index) {
              <li class="box flex flex-wrap items-start justify-between gap-3 p-4 text-sm">
                <div class="min-w-0 flex-1 basis-60 wrap-anywhere">
                  <p class="text-fg">{{ one.text }}</p>
                  @if (one.file; as file) {
                    <p class="mt-1 font-mono text-xs text-fg-3">{{ file }}</p>
                  }
                </div>
                <div class="flex flex-wrap gap-2">
                  @if (one.problem.allow && one.problem.level === 'error') {
                    <button
                      type="button"
                      class="btn btn-ghost btn-sm"
                      [disabled]="session().locked()"
                      (click)="allow(one.problem.allow)"
                    >
                      It’s no secret
                    </button>
                  }
                  @if (one.problem.removable && one.file; as file) {
                    <button
                      type="button"
                      class="btn btn-secondary btn-sm"
                      [disabled]="session().locked()"
                      (click)="clean([file])"
                    >
                      Take it out<span class="sr-only"> of {{ file }}</span>
                    </button>
                  }
                  <button type="button" class="btn btn-secondary btn-sm" (click)="go(one)">
                    {{ one.section === 'make' ? 'Open the file' : 'Fill it in' }}
                    <span class="sr-only">{{ one.file }}: {{ one.text }}</span>
                  </button>
                </div>
              </li>
            }
          </ul>
        }
        @if (result.leftOut.length) {
          <p class="mt-6 text-sm text-fg-2 wrap-anywhere">
            These files stay in the draft and won’t be in the version:
            {{ result.leftOut.join(', ') }}.
          </p>
        }
        @if (result.sourceFiles) {
          <p class="mt-6 text-sm text-fg-2">
            The version keeps its source, {{ result.sourceFiles }}
            {{ result.sourceFiles === 1 ? 'file' : 'files' }}, for you and your team. People who
            download the work don’t get it.
          </p>
        }
        @if (!errors().length) {
          <button type="button" class="btn btn-primary mt-6" (click)="show.emit('publish')">
            Go to Publish
          </button>
        }
      </section>
    } @else {
      <p role="status" class="text-fg-2">Checking…</p>
    }
  `,
})
export class StudioCheck {
  readonly session = input.required<ProjectSession>();
  /** Opens another part of the page by its id. */
  readonly show = output<string>();

  private readonly findings = computed(() =>
    (this.session().checked()?.problems ?? []).map(findingOf)
  );
  protected readonly errors = computed(() =>
    this.findings().filter(({ problem }) => problem.level === 'error')
  );
  protected readonly groups = computed(() => {
    const errors = this.errors();
    const others = this.findings().filter((one) => !errors.includes(one));
    return [
      ...(errors.length ? [{ title: '', findings: errors }] : []),
      ...(others.length ? [{ title: 'Worth a look', findings: others }] : []),
    ];
  });

  /** Files that tell something about somebody beside what they show. */
  protected readonly removable = computed(() =>
    this.findings().flatMap(({ problem, file }) => (problem.removable && file ? [file] : []))
  );

  private readonly card = viewChild<ElementRef<HTMLElement>>('card');
  /** Something was put right here, and the files aren't checked again yet. */
  private acted = false;

  constructor() {
    const [page, injector] = [inject(DOCUMENT), inject(Injector)];
    effect(() => {
      if (!this.session().checked() || this.session().locked() || !this.acted) return;
      this.acted = false;
      // The pressed button is gone, and the focus with it.
      afterNextRender(
        () => page.activeElement === page.body && this.card()?.nativeElement.focus(),
        { injector }
      );
    });
  }

  protected allow(finding: string) {
    this.acted = true;
    this.session().allow(finding);
  }

  protected async clean(files: readonly string[]) {
    this.acted = await this.session().clean(files);
  }

  protected go({ file, section }: Finding) {
    // A file that ayr.json names and that isn't there is put right in ayr.json, or by adding it.
    const files = this.session().project()?.files ?? [];
    if (file && section === 'make')
      this.session().file.set(files.some(({ path }) => path === file) ? file : CONTENTS);
    this.show.emit(section);
  }
}
