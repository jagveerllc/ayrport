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
  linkedSignal,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import {
  type StudioTitle,
  type StudioWork,
  type WorkRelease,
  studioPath,
} from '../studio/studio-work';
import { listIn, nextVersion, textIn, withMembers } from './contents';
import { fieldId } from './fields';
import type { ProjectSession } from './project-session';

/** Makes a version of the draft: with one press, a version that people get, or one that waits. */
@Component({
  selector: 'app-new-version',
  imports: [RouterLink],
  template: `
    @let state = session();
    @if (state.project()) {
      <section
        #card
        id="new-version"
        tabindex="-1"
        class="card scroll-mt-24"
        aria-labelledby="new-version-title"
        data-testid="new-version"
      >
        @if (same(); as version) {
          <h2 id="new-version-title" class="section-title">
            Your draft is version {{ version.version }}
          </h2>
          <p class="mt-2 text-sm text-fg-2">Change something and you can publish it again.</p>
        } @else {
          <h2 id="new-version-title" class="section-title">
            {{ versions().length ? 'Publish your changes' : 'Publish your draft' }}
          </h2>
          <div class="mt-4 grid gap-4 sm:grid-cols-[10rem_minmax(0,1fr)]">
            <div>
              <label class="block text-sm font-medium text-fg" [for]="id + 'version'"
                >Version</label
              >
              <input
                #number
                class="input mt-2"
                maxlength="64"
                [id]="id + 'version'"
                [disabled]="state.locked()"
                [value]="version()"
                (input)="version.set(number.value)"
                [attr.aria-invalid]="!!versionIssue()"
                [attr.aria-describedby]="versionIssue() ? id + 'version-issue' : null"
              />
              @if (versionIssue(); as issue) {
                <p class="mt-1 text-xs text-danger-fg" [id]="id + 'version-issue'">{{ issue }}</p>
              }
            </div>
            <div>
              <label class="block text-sm font-medium text-fg" [for]="id + 'changes'"
                >What is new</label
              >
              <textarea
                #news
                class="textarea mt-2"
                rows="2"
                maxlength="5000"
                [id]="id + 'changes'"
                [disabled]="state.locked()"
                [value]="changes()"
                (input)="changes.set(news.value)"
                [placeholder]="versions().length ? '' : 'The first version'"
              ></textarea>
            </div>
          </div>
          @if (needsAudience() || answered()) {
            <fieldset class="mt-4" [disabled]="state.locked()" data-testid="ask-audience">
              <legend class="text-sm font-medium text-fg">Whom is it for?</legend>
              <p class="mt-1 text-xs text-fg-3">
                @if (audience() === 'mature') {
                  Its mature themes go under
                  <button type="button" class="link" (click)="show.emit('before')">
                    Before it starts</button
                  >.
                } @else {
                  It can be public once you have said this.
                }
              </p>
              <div class="mt-2 flex flex-wrap gap-x-6 gap-y-2 text-sm text-fg-2">
                <label class="flex items-center gap-2">
                  <input
                    type="radio"
                    [name]="id + 'audience'"
                    [checked]="audience() === 'everyone'"
                    (change)="say('everyone')"
                  />
                  Everyone
                </label>
                <label class="flex items-center gap-2">
                  <input
                    type="radio"
                    [name]="id + 'audience'"
                    [checked]="audience() === 'mature'"
                    (change)="say('mature')"
                  />
                  Adults: it has mature themes
                </label>
              </div>
            </fieldset>
          }
          <p class="mt-4 text-sm text-fg-2" data-testid="version-state">
            @if (step(); as doing) {
              <span role="status">{{ doing }}…</span>
            } @else if (errors(); as count) {
              {{ count === 1 ? 'There is one thing' : 'There are ' + count + ' things' }} to fix
              first.
              <button type="button" class="link" (click)="show.emit('check')">See what</button>
            } @else if (state.outdated()) {
              Its source changed since it was built. Build it again under Make, or publish what was
              built.
            } @else if (state.checked()) {
              {{ blocked() || access() }}
            } @else {
              Checking…
            }
          </p>
          <div class="mt-4 flex flex-wrap gap-2">
            <button
              type="button"
              class="btn btn-primary min-h-11"
              [disabled]="!ready() || needsAudience() || !!blocked()"
              (click)="save(true)"
            >
              Publish
            </button>
            <button
              type="button"
              class="btn btn-secondary min-h-11"
              [disabled]="!ready()"
              (click)="save(false)"
            >
              Save as a version
            </button>
          </div>
          @if (state.elsewhere(); as other) {
            <div class="notice notice-info mt-4 flex-col" role="alert">
              <p class="wrap-anywhere">
                “{{ other.title }}” has this file’s ID, so this is another version of it. Open that
                title and choose this file there, under Make. If this is a work of its own, give it
                an ID of its own.
              </p>
              <div class="flex flex-wrap gap-2">
                <a class="btn btn-primary btn-sm" [routerLink]="pathOf(other)">Open that title</a>
                <button type="button" class="btn btn-secondary btn-sm" (click)="separate()">
                  It is a work of its own
                </button>
              </div>
            </div>
          }
        }
      </section>
    }
  `,
})
export class NewVersion {
  readonly session = input.required<ProjectSession>();
  readonly work = input.required<StudioWork>();
  readonly versions = input.required<readonly WorkRelease[]>();
  /** The workspace may publish, and this Ayrport takes versions. */
  readonly allowed = input.required<boolean>();
  /** Why the page keeps it from being published. */
  readonly blocked = input.required<string>();
  /** Everybody will be able to open it. */
  readonly open = input.required<boolean>();
  /** What it costs and who can open it. */
  readonly access = input.required<string>();
  readonly show = output<string>();
  /** There is a version now, and whether people should get it. */
  readonly saved = output<{ release: string; publish: boolean }>();

  protected readonly id = fieldId();
  private readonly said = computed(() => textIn(this.session().list(), 'version'));
  /** The version that has exactly these files and words. */
  protected readonly same = computed(() => {
    const fingerprint = this.session().checked()?.fingerprint;
    return this.versions().find((version) => version.fingerprint === fingerprint);
  });
  private readonly taken = computed(() => this.versions().map(({ version }) => version));
  protected readonly version = linkedSignal(() => {
    let version = this.said() || '1.0.0';
    while (this.taken().includes(version)) version = nextVersion(version);
    return version;
  });
  // What was new in the version before isn't new in this one.
  protected readonly changes = linkedSignal(() =>
    this.taken().includes(this.said()) ? '' : textIn(this.session().list(), 'changes')
  );
  protected readonly versionIssue = computed(() =>
    this.taken().includes(this.version())
      ? 'There is a version with this number already.'
      : /^(?:0|[1-9]\d*)(?:\.(?:0|[1-9]\d*)){2}(?:-[0-9A-Za-z.-]+)?$/.test(this.version())
        ? ''
        : 'Write it like 1.2.0.'
  );
  protected readonly errors = computed(
    () =>
      this.session()
        .checked()
        ?.problems.filter(({ level }) => level === 'error').length ?? 0
  );
  protected readonly audience = computed(() =>
    textIn(listIn(this.session().list(), 'content'), 'audience')
  );
  protected readonly needsAudience = computed(
    () => this.open() && !['everyone', 'mature'].includes(this.audience())
  );
  /** The question stays until there is a version, so that the answer can be changed. */
  protected readonly answered = signal(false);
  protected readonly ready = computed(
    () =>
      this.allowed() &&
      !this.session().locked() &&
      !!this.session().checked()?.ok &&
      !this.versionIssue()
  );
  protected readonly step = signal('');
  protected pathOf(title: StudioTitle) {
    return studioPath(this.session().workspace?.slug ?? '', title);
  }

  private readonly card = viewChild<ElementRef<HTMLElement>>('card');
  /** A version was made here, and its number isn't shown yet. */
  private made = false;

  constructor() {
    const [page, injector] = [inject(DOCUMENT), inject(Injector)];
    effect(() => {
      if (!this.same() || !this.made) return;
      this.made = false;
      this.answered.set(false);
      // The pressed button is gone, and the focus with it.
      afterNextRender(
        () => page.activeElement === page.body && this.card()?.nativeElement.focus(),
        { injector }
      );
    });
  }

  protected say(audience: string) {
    this.answered.set(true);
    this.session().write((list) =>
      withMembers(list, { content: { notes: [], ...listIn(list, 'content'), audience } })
    );
  }

  protected separate() {
    this.session().elsewhere.set(null);
    this.session().write((list) => ({ ...list, id: crypto.randomUUID() }));
  }

  protected save(publish: boolean) {
    const session = this.session();
    const [version, changes] = [this.version(), this.changes().trim()];
    let release: string | null = null;
    void session
      .run('Saving a version', async () => {
        session.write((list) => withMembers(list, { version, changes }));
        release = await session.saveVersion(this.versions(), (step) => this.step.set(step));
      })
      .then((done) => {
        this.step.set('');
        if (!done || !release) return;
        this.made = true;
        this.saved.emit({ release, publish });
      });
  }
}
