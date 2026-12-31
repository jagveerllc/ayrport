import {
  Component,
  ElementRef,
  Injector,
  afterNextRender,
  computed,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { AiModelChoice, ModelSelect } from '@jagveerllc/platform/shell';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { Icon } from '@/shared/components/icon';
import { type Ask, type WrittenKind, about, money } from './asks';
import { PLAN, isIdea } from './change';
import { ChangedLines } from './changed-lines';
import { MadeFiles } from './made-files';
import { PictureForm } from './picture-form';
import { textOf } from './project';
import type { ProjectSession } from './project-session';
import { VoiceForm } from './voice-form';

const SHOWN = 6;

/** Asks the AI model for changes, and says what it did: what changed, how the test went, what it cost. Each can be undone. */
@Component({
  selector: 'app-ask-panel',
  imports: [ChangedLines, Icon, MadeFiles, ModelSelect, PictureForm, VoiceForm],
  templateUrl: './ask-panel.html',
})
export class AskPanel {
  readonly session = input.required<ProjectSession>();
  readonly disabled = input(false);
  /** A narrow screen has the preview elsewhere. */
  readonly play = output<void>();

  private readonly ai = inject(AiModelChoice);
  private readonly workspaces = inject(WorkspaceService);
  private readonly injector = inject(Injector);
  private readonly box = viewChild<ElementRef<HTMLTextAreaElement>>('box');
  private readonly pictures = viewChild(PictureForm);
  private readonly voices = viewChild(VoiceForm);

  protected readonly asks = computed(() => this.session().asks);
  protected readonly about = about;
  protected readonly money = money;
  protected readonly model = computed(
    () => this.ai.models.find(({ id }) => id === this.ai.selected())?.name ?? 'The AI model'
  );
  protected readonly kind = computed((): WrittenKind =>
    isIdea(this.session().project()) ? 'Plan' : 'Change'
  );
  protected readonly words = computed(() => {
    if (this.kind() === 'Change')
      return { label: 'What should change?', send: 'Change it', example: 'Give people more time.' };
    return textOf(this.session().project(), PLAN) === null
      ? {
          label: 'What do you want to make?',
          send: 'Plan it',
          example: 'A short game about a lighthouse that has to keep its light on in a storm.',
        }
      : {
          label: 'What should be different in the plan?',
          send: 'Change the plan',
          example: 'Make it calmer, and end it with a question.',
        };
  });
  /** What can be asked for here. */
  protected readonly modes = computed(() => {
    const asks = this.asks();
    return [
      ['words', this.kind() === 'Change' ? 'Change' : 'Plan'] as const,
      ...(asks.draws() ? [['picture', 'Picture'] as const] : []),
      ...(asks.speaks() ? [['voice', 'Voice'] as const] : []),
    ];
  });
  protected readonly mode = computed(() => {
    const mode = this.asks().mode();
    return this.modes().some(([one]) => one === mode) ? mode : 'words';
  });
  protected readonly price = computed(() => this.asks().price(this.kind()));
  protected readonly locked = computed(
    () => this.disabled() || this.asks().busy() || this.session().locked()
  );

  protected readonly more = signal(false);
  protected readonly newest = computed(() => {
    const all = [...this.asks().all()].reverse();
    return this.more() ? all : all.slice(0, SHOWN);
  });
  protected readonly hidden = computed(() => this.asks().all().length - this.newest().length);
  protected readonly usage = computed(() => this.workspaces.accountUrl('usage'));

  /** Goes to the box that is there after the next change of the page. */
  focus() {
    afterNextRender(
      () => (this.pictures() ?? this.voices() ?? this.box()?.nativeElement)?.focus(),
      { injector: this.injector }
    );
  }

  protected send(event: Event) {
    event.preventDefault();
    if (!this.locked() && this.asks().brief().trim()) void this.asks().send(this.kind());
  }

  protected lines({ from, to }: { from?: number; to?: number }): string {
    if (from === undefined) return '';
    return from === to ? `, line ${from}` : `, lines ${from} to ${to}`;
  }

  protected seconds({ createdAt, endedAt }: Ask): string {
    const seconds = Math.round((Date.parse(endedAt ?? '') - Date.parse(createdAt)) / 1000);
    if (!(seconds > 0)) return '';
    return seconds === 1
      ? '1 second'
      : seconds < 90
        ? `${seconds} seconds`
        : `${Math.round(seconds / 60)} minutes`;
  }

  /** How the test went, in one sentence. */
  protected tested({ test, files }: Ask): string {
    if (!test) return files.length && this.session().build() ? 'Build it to see it play.' : '';
    if (!test.screens.length)
      return test.errors.length
        ? ''
        : 'Checked as a file, and not played yet. Try it in the preview.';
    const where = 'on a wide screen and on a phone';
    const after = !test.repairs
      ? ''
      : `, after ${test.repairs === 1 ? 'one repair' : `${test.repairs} repairs`}`;
    if (test.errors.length) return `Played ${where}${after}.`;
    return test.screens.every(({ end }) => end)
      ? `Played to the end ${where}${after}.`
      : `Played ${where} without a mistake${after}. The test didn’t get to its end.`;
  }

  protected repair({ test }: Ask) {
    void this.asks().start(
      'Change',
      `A test found this. Repair it.\n${test!.errors.join('\n')}`.slice(0, 4000)
    );
  }
}
