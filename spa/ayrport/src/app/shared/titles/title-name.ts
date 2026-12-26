import { DOCUMENT } from '@angular/common';
import {
  DestroyRef,
  Directive,
  ElementRef,
  afterNextRender,
  afterRenderEffect,
  inject,
  input,
} from '@angular/core';

/** The smallest letters of a heading, in pixels. A word that is still too long then breaks. */
const SMALLEST = 16;

/**
 * A heading with the name of a title, a collection or a jam. The style sheets give it its size, for a title's page less
 * if the name is long (`data-long`). Where its longest word is wider than the heading, the letters get smaller, so that
 * the word stays whole.
 */
@Directive({
  selector: '[appTitleName]',
  host: { class: 'title-name', '[attr.data-long]': 'appTitleName().length > 18 || null' },
})
export class TitleName {
  /** The name that the heading shows. */
  readonly appTitleName = input.required<string>();
  private readonly heading = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;

  constructor() {
    const fit = () => this.fit();
    afterRenderEffect(() => {
      this.appTitleName();
      fit();
    });
    // The room changes with the window, a scrollbar and what is beside the heading, and the words with their font.
    const { fonts, defaultView } = inject(DOCUMENT);
    if (!fonts || !defaultView?.ResizeObserver) return;
    // In the next frame, because the size of the heading changes that of what is watched.
    let frame: number | undefined;
    const room = new ResizeObserver(() => {
      if (frame !== undefined) return;
      frame = defaultView.requestAnimationFrame(() => {
        frame = undefined;
        fit();
      });
    });
    afterNextRender(() => room.observe(this.heading.parentElement!));
    fonts.addEventListener('loadingdone', fit);
    inject(DestroyRef).onDestroy(() => {
      room.disconnect();
      if (frame !== undefined) defaultView.cancelAnimationFrame(frame);
      fonts.removeEventListener('loadingdone', fit);
    });
  }

  private fit(): void {
    const { style } = this.heading;
    const width = () => this.heading.getBoundingClientRect().width;
    style.fontSize = '';
    style.overflowWrap = 'normal';
    const room = width();
    style.width = 'min-content';
    const word = width();
    style.width = '';
    if (word > room && room) {
      const size = parseFloat(getComputedStyle(this.heading).fontSize);
      style.fontSize = `${Math.max(SMALLEST, (size * room * 0.99) / word)}px`;
    }
    style.overflowWrap = '';
  }
}
