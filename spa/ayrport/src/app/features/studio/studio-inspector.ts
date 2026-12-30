import {
  Component,
  Injector,
  afterNextRender,
  inject,
  input,
  signal,
  viewChild,
} from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { AuthService } from '@jagveerllc/platform/auth';
import { Dialog } from '@jagveerllc/platform/ui';
import { Instance } from '@/core/instance';
import { StudioWriting } from './studio-writing';
import type { WritingEditor } from './writing';
import { StudioStart } from './studio-start';

/** Inspect a passage without saving, navigating or changing the editor's selection. */
@Component({
  selector: 'app-studio-inspector',
  imports: [Dialog, RouterLink, StudioWriting],
  template: `
    @if (brief) {
      <details open class="box mb-3 p-3">
        <summary class="cursor-pointer text-sm font-medium">Your idea · only in this tab</summary>
        <p dir="auto" class="mt-2 text-sm whitespace-pre-wrap wrap-anywhere">{{ brief }}</p>
      </details>
    }
    <div class="flex flex-wrap items-center gap-2" role="group" [attr.aria-label]="label()">
      <button type="button" class="btn btn-secondary min-h-11" (click)="field().focus()">
        Edit
      </button>
      @if (!restricted() && (connectors || editor())) {
        <button
          type="button"
          class="btn btn-secondary min-h-11"
          [attr.aria-haspopup]="editor() ? null : 'dialog'"
          (click)="show('Ask')"
        >
          Ask
        </button>
      }
      <button
        type="button"
        class="btn btn-secondary min-h-11"
        aria-haspopup="dialog"
        (click)="show('Preview')"
      >
        Preview
      </button>
    </div>
    @if (!restricted() && opened() && editor(); as writing) {
      @for (base of [writing.releaseId()]; track base) {
        <app-studio-writing
          [hidden]="panel() !== 'Ask'"
          [idea]="brief"
          [field]="field()"
          [editor]="writing"
          (closed)="back()"
        />
      }
      @if (connectors && panel() === 'Ask') {
        <a
          routerLink="/connect"
          target="_blank"
          rel="noopener"
          class="link mt-3 inline-block text-sm"
          >Connect an assistant in another tab</a
        >
      }
    }
    @if ((panel() !== 'Ask' || !editor()) && panel(); as view) {
      <app-dialog [heading]="view + ' · ' + label()" [detail]="summary" (closed)="back()">
        <div class="dialog-body min-h-0 overscroll-contain">
          @if (view === 'Preview') {
            <p
              [dir]="field().dir || 'auto'"
              class="mx-auto max-w-sm font-serif text-lg leading-loose whitespace-pre-wrap wrap-anywhere"
            >
              {{ passage || 'Write something to preview it here.' }}
            </p>
          } @else {
            <p class="text-fg-2">
              Connect an assistant to work in your workspace. This opens setup in another tab. Your
              selection and local idea stay here.
            </p>
            <a routerLink="/connect" target="_blank" rel="noopener" class="link mt-4 inline-block"
              >Connect an assistant</a
            >
          }
        </div>
        <footer class="dialog-footer">
          <button type="button" class="btn btn-primary min-h-11" (click)="back()">
            Back to editing
          </button>
        </footer>
      </app-dialog>
    }
  `,
})
export class StudioInspector {
  readonly editor = input<WritingEditor>();
  readonly restricted = input(false);
  readonly field = input.required<HTMLTextAreaElement>();
  readonly label = input.required<string>();
  protected readonly connectors = inject(Instance).has('connectors');
  private readonly injector = inject(Injector);
  protected readonly opened = signal(false);
  private readonly writing = viewChild(StudioWriting);
  protected readonly panel = signal<'Preview' | 'Ask' | null>(null);
  protected readonly brief: string;
  protected passage = '';
  protected summary = '';
  private selection?: {
    start: number;
    end: number;
    direction: HTMLTextAreaElement['selectionDirection'];
    scroll: number;
  };

  constructor() {
    const info = inject(Router).lastSuccessfulNavigation()?.extras.info;
    this.brief =
      info instanceof StudioStart
        ? info.takeBrief(
            inject(AuthService).userId(),
            inject(ActivatedRoute).snapshot.paramMap.get('gameId')
          )
        : '';
  }

  protected show(view: 'Preview' | 'Ask'): void {
    const {
      selectionStart: start,
      selectionEnd: end,
      selectionDirection: direction,
      scrollTop: scroll,
      value,
    } = this.field();
    this.selection = { start, end, direction, scroll };
    this.passage = start === end ? value : value.slice(start, end);
    this.summary = start === end ? 'All text' : 'Selected text';
    if (view === 'Ask') {
      this.opened.set(true);
      this.writing()?.resume();
    }
    this.panel.set(view);
  }

  protected back(): void {
    const selection = this.selection;
    this.panel.set(null);
    this.passage = '';
    // The shared dialog restores its trigger on destruction. Return to the passage after that.
    afterNextRender(
      () => {
        const field = this.field();
        if (!selection || !field.isConnected) return;
        field.focus();
        field.setSelectionRange(selection.start, selection.end, selection.direction);
        field.scrollTop = selection.scroll;
      },
      { injector: this.injector }
    );
  }
}
