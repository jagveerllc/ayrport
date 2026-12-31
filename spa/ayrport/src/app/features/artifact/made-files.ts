import {
  Component,
  ElementRef,
  Injector,
  afterNextRender,
  computed,
  inject,
  input,
  linkedSignal,
  output,
  signal,
} from '@angular/core';
import { isNotFound } from '@jagveerllc/platform/http';
import { Announcer, Dialog } from '@jagveerllc/platform/ui';
import type { Ask } from './asks';
import { isIdea } from './change';
import { isList, listIn, textIn, withCover } from './contents';
import { KeptMedia } from './kept-media';
import {
  type MadeFile,
  type MadeFor,
  type Was,
  inWork,
  namedIn,
  placeOf,
  replaces,
  withMade,
  withoutMade,
} from './made';
import { Note } from './note';
import { type ArtifactProject, SOURCE } from './project';
import type { ProjectSession } from './project-session';
import { reasonOf } from './reason';

const GONE = 'Nobody used it within a week, so it is gone. Ask for it again.';
const REMEMBERED = 20;

/** Pictures or a recording that somebody asked for: to look at first, then to put into the work, and to take out again. */
@Component({
  selector: 'app-made-files',
  imports: [Dialog, KeptMedia],
  template: `
    <p class="mt-1 text-sm wrap-anywhere text-fg-3">{{ wish() }}</p>
    @if (!shown()) {
      <button type="button" class="btn btn-secondary btn-sm mt-3" (click)="shown.set(true)">
        Show {{ ask().made!.length > 1 ? 'them' : 'it'
        }}<span class="sr-only">: {{ ask().brief }}</span>
      </button>
    } @else {
      <ul
        class="mt-3 grid grid-flow-dense gap-5"
        [class]="files().length > 1 ? 'sm:grid-cols-3 lg:grid-cols-1 xl:grid-cols-3' : ''"
        aria-label="What the AI model made"
      >
        @for (one of files(); track one.file.sha256) {
          <li
            class="min-w-0 rounded-lg"
            [class.col-span-full]="one.path"
            tabindex="-1"
            [attr.data-made]="one.file.sha256"
            [attr.aria-label]="one.file.style"
          >
            @if (one.file.style; as style) {
              <p class="mb-2 text-sm font-medium wrap-anywhere text-fg">{{ style }}</p>
            }
            <app-kept-media
              #media
              [path]="one.file.name"
              [hash]="one.file.sha256"
              [read]="session().read"
              [alt]="one.file.description ?? ''"
              [lost]="gone"
            />
            @if (one.file.description; as text) {
              <p class="mt-1 text-sm wrap-anywhere text-fg-2" aria-hidden="true">{{ text }}</p>
            }
            @if (one.path; as path) {
              <p class="mt-2 text-sm wrap-anywhere text-fg-2" data-testid="made-place">
                In the work as <span class="font-mono text-xs">{{ inWork(path) }}</span>.
                @if (one.named.length) {
                  {{ one.named.join(', ') }} {{ one.named.length === 1 ? 'uses' : 'use' }} it.
                } @else if (idea()) {
                  The first version will use it.
                }
                @if (one.cover) {
                  It is the cover.
                }
              </p>
            }
            <div class="mt-2 flex flex-wrap gap-2">
              @if (one.path; as path) {
                @if (!one.named.length && !idea()) {
                  <button
                    type="button"
                    class="btn btn-primary btn-sm"
                    [disabled]="disabled()"
                    (click)="place(one.file, path)"
                  >
                    Say where it goes
                  </button>
                }
                @if (picture()) {
                  <button
                    type="button"
                    class="btn btn-secondary btn-sm"
                    [disabled]="disabled()"
                    (click)="alter(path)"
                  >
                    Change it
                  </button>
                  @if (!one.cover && !path.startsWith(source)) {
                    <button
                      type="button"
                      class="btn btn-secondary btn-sm"
                      [disabled]="disabled()"
                      (click)="cover(one.file, path)"
                    >
                      Use as the cover
                    </button>
                  }
                }
                <button
                  type="button"
                  class="btn btn-secondary btn-sm"
                  [disabled]="disabled()"
                  (click)="undo(one.file, path)"
                >
                  Undo<span class="sr-only">: {{ inWork(path) }}</span>
                </button>
              } @else if (!media.failed()) {
                <button
                  type="button"
                  class="btn btn-primary btn-sm"
                  [disabled]="disabled()"
                  (click)="use(one.file)"
                >
                  {{
                    !picture()
                      ? 'Use this recording'
                      : one.replaces
                        ? 'Use it instead'
                        : 'Use this picture'
                  }}<span class="sr-only"
                    >{{ one.file.style ? ': ' + one.file.style : ''
                    }}{{ one.replaces ? ' of ' + inWork(one.replaces) : '' }}</span
                  >
                </button>
              }
              @if (picture() && !media.failed()) {
                <button type="button" class="btn btn-ghost btn-sm" (click)="closer.set(one.file)">
                  Look closer<span class="sr-only">{{
                    one.file.style ? ': ' + one.file.style : ''
                  }}</span>
                </button>
              }
            </div>
            @if (said()?.about === one.file.sha256) {
              <p
                class="mt-2 text-sm wrap-anywhere"
                [class]="said()!.wrong ? 'text-danger-fg' : 'text-warning-fg'"
                [attr.role]="said()!.wrong ? 'alert' : 'status'"
              >
                {{ said()!.text }}
              </p>
              @if (said()!.takeOut; as path) {
                <button
                  type="button"
                  class="btn btn-secondary btn-sm mt-2"
                  [disabled]="disabled()"
                  (click)="write('Take ' + path + ' out. The file is gone.')"
                >
                  Ask to take it out
                </button>
              }
            }
          </li>
        }
      </ul>
      <button
        type="button"
        class="link mt-3 text-sm"
        [disabled]="disabled()"
        (click)="session().asks.again(ask()); asking.emit()"
      >
        Ask for another one<span class="sr-only">: {{ ask().brief }}</span>
      </button>
    }
    @if (closer(); as file) {
      <app-dialog
        [heading]="file.style ?? 'The picture'"
        panelClass="max-w-5xl"
        (closed)="closer.set(null)"
      >
        <div class="dialog-body">
          <app-kept-media
            [large]="true"
            [path]="file.name"
            [hash]="file.sha256"
            [read]="session().read"
            [alt]="file.description ?? ''"
          />
        </div>
      </app-dialog>
    }
  `,
})
export class MadeFiles {
  readonly session = input.required<ProjectSession>();
  readonly ask = input.required<Ask>();
  /** The newest is there at once. Older ones are loaded when somebody wants to see them. */
  readonly open = input(false);
  readonly disabled = input(false);
  /** Something is in the box for the next request. */
  readonly asking = output<void>();

  private readonly announcer = inject(Announcer);
  private readonly injector = inject(Injector);
  private readonly element = inject<ElementRef<HTMLElement>>(ElementRef);

  protected readonly gone = GONE;
  protected readonly source = SOURCE;
  protected readonly inWork = inWork;
  protected readonly shown = linkedSignal(() => this.open());
  protected readonly closer = signal<MadeFile | null>(null);
  protected readonly said = signal<{
    about: string;
    text: string;
    wrong?: boolean;
    /** What the pages still name. */
    takeOut?: string;
  } | null>(null);
  protected readonly picture = computed(() => this.ask().kind === 'Picture');
  protected readonly idea = computed(() => isIdea(this.session().project()));
  private readonly for = computed((): MadeFor => {
    const { brief, picture, voice } = this.ask();
    return { change: picture?.change, words: voice ? brief : undefined };
  });

  /** What it is, in a few words. */
  protected readonly wish = computed(() => {
    const { picture, voice } = this.ask();
    if (voice) return `Read by ${voice.name}${voice.style ? `: ${voice.style}` : ''}`;
    const what = picture?.change
      ? `A change to ${inWork(picture.change)}`
      : picture?.styles
        ? 'Pictures in different styles'
        : 'A picture';
    return what + (picture?.like?.length ? `, with ${picture.like.map(inWork).join(', ')}` : '');
  });

  protected readonly files = computed(() => {
    const project = this.session().project();
    const cover = textIn(listIn(this.session().list(), 'cover'), 'file');
    return (this.ask().made ?? []).map((file) => {
      const path = placeOf(project, file.sha256);
      return {
        file,
        path,
        replaces: replaces(project, file),
        named: path ? namedIn(project, path) : [],
        cover: !!path && cover === path,
      };
    });
  });

  protected use(made: MadeFile) {
    void this.edit(made, made.sha256, (project) => {
      const next = withMade(project, made, this.for());
      if (next.was) this.remember(made, next.was);
      this.announcer.announce(`It is in the work as ${inWork(next.path)}.`);
      return next.project;
    });
  }

  protected undo(made: MadeFile, path: string) {
    const back = !!made.before && !placeOf(this.session().project(), made.before);
    void this.edit(made, back ? made.before : null, (project) => {
      const earlier =
        this.session()
          .asks.made()
          .get(made.before ?? '')?.made ?? null;
      const next = withoutMade(project, made, this.for(), this.remembered()[made.sha256], earlier);
      const named = next.files.some((file) => file.path === path) ? [] : namedIn(next, path);
      this.announcer.announce('It is out of the work again.');
      if (named.length)
        this.said.set({
          about: made.sha256,
          text: `${named.join(', ')} still ${named.length === 1 ? 'uses' : 'use'} it, so something is missing there.`,
          takeOut: inWork(path),
        });
      return next;
    });
  }

  protected cover(made: MadeFile, path: string) {
    this.session().write((list) => withCover(list, path, made.description ?? ''));
    this.announcer.announce('It is the cover now.');
    this.stay(made);
  }

  protected alter(path: string) {
    const { asks } = this.session();
    asks.nextPicture.update((next) => ({ ...next, change: path, like: null, clear: false }));
    asks.mode.set('picture');
    this.asking.emit();
  }

  /** Puts a sentence into the box that they can send as it is, or say it better. */
  protected place(made: MadeFile, path: string) {
    const { change } = this.for();
    const beside = change && change !== path && placeOf(this.session().project(), made.before);
    this.write(
      !this.picture()
        ? `Let people listen to ${inWork(path)} where it fits best.`
        : beside
          ? `Show ${inWork(path)} instead of ${inWork(beside)}.`
          : `Show ${inWork(path)} where it fits best.`
    );
  }

  protected write(text: string) {
    const { asks } = this.session();
    asks.brief.update((brief) => (brief.trim() ? `${brief.trimEnd()}\n${text}` : text));
    asks.mode.set('words');
    this.asking.emit();
  }

  /** @param needs A file that has to be there still: what isn't in the draft goes after a while. */
  private async edit(
    made: MadeFile,
    needs: string | null,
    change: (project: ArtifactProject) => ArtifactProject
  ) {
    const session = this.session();
    this.said.set(null);
    try {
      if (needs) await session.read(needs);
      // As the files are by now.
      const project = session.project();
      if (!project || session.locked()) return;
      session.edit({ project: change(project) });
      this.stay(made);
    } catch (error) {
      const text = !isNotFound(error)
        ? reasonOf(error)
        : needs === made.sha256
          ? GONE
          : 'The picture that was there before is gone by now, so it can’t come back.';
      this.said.set({ about: made.sha256, text, wrong: true });
    }
  }

  /** The button that they pressed is gone. Whoever works with a keyboard goes on from the same place. */
  private stay({ sha256 }: MadeFile) {
    afterNextRender(
      () =>
        this.element.nativeElement
          .querySelector<HTMLElement>(`[data-made="${sha256}"]`)
          ?.focus({ preventScroll: true }),
      { injector: this.injector }
    );
  }

  /** What was said about a picture before another one took its place. Only this browser knows it. */
  private remembered(): Record<string, Was | undefined> {
    try {
      const value: unknown = JSON.parse(this.note().read() ?? '{}');
      return isList(value) ? (value as Record<string, Was>) : {};
    } catch {
      return {};
    }
  }
  private readonly note = computed(() => new Note('replaced', this.session().id));

  private remember({ sha256 }: MadeFile, was: Was) {
    const { [sha256]: _, ...others } = this.remembered();
    const all = [...Object.entries(others), [sha256, was]].slice(-REMEMBERED);
    this.note().write(JSON.stringify(Object.fromEntries(all)));
  }
}
