import { DOCUMENT } from '@angular/common';
import {
  DestroyRef,
  Directive,
  EnvironmentInjector,
  computed,
  effect,
  inject,
  input,
} from '@angular/core';
import { onScreen } from '@/core/page-history';

type Color = string | null | undefined;

/** `--accent` in accent.css. */
const ACCENT = '#e5162b';

/** How light a colour (`#rrggbb`) is to the eye, from 0 to 1. */
function light(color: string): number {
  const [r, g, b] = [1, 3, 5]
    .map((at) => parseInt(color.slice(at, at + 2), 16) / 255)
    .map((c) => (c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4));
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
}

const contrast = (a: number, b: number) => (Math.max(a, b) + 0.05) / (Math.min(a, b) + 0.05);

/** What stands on a title's colour: black or white, whichever is easier to read, and what is easy to read on that. */
export function onColor(color: string): { words: string; under: string; accent: boolean } {
  const own = light(color);
  const [words, under] =
    contrast(own, 0) >= contrast(own, 1) ? ['#000000', '#ffffff'] : ['#ffffff', '#000000'];
  // The red of a Play button would be lost on a colour that is as light or as dark as it.
  return { words, under, accent: contrast(own, light(ACCENT)) >= 1.6 };
}

function variables(color: Color): Record<string, string> {
  if (!color) return {};
  const { words, under, accent } = onColor(color);
  return {
    '--title': color,
    '--title-words': words,
    '--title-under': under,
    '--title-logo': words === '#000000' ? 'brightness(0)' : 'brightness(0) invert(1)',
    '--title-play': accent ? 'var(--accent)' : words,
    '--title-on-play': accent ? 'var(--on-accent)' : under,
  };
}

/** Gives what is inside the colour of a title, for the classes of titles.css. Without a colour they are gray. */
@Directive({ selector: '[appTitleColor]', host: { '[style]': 'style()' } })
export class TitleColor {
  readonly appTitleColor = input.required<Color>();
  protected readonly style = computed(() => {
    const own = variables(this.appTitleColor());
    const words = own['--title-words'];
    // The pieces that bring a colour for their words take the title's.
    return words
      ? { ...own, '--color-fg': words, '--color-fg-2': words, '--color-fg-3': words }
      : own;
  });
}

/** While the page shows, the bar on top has the title's colour too, on windows as narrow as a phone's. */
export function colorBar(color: () => Color): void {
  const root = inject(DOCUMENT).documentElement;
  const shown = onScreen();
  const paint = (onCleanup: (clean: () => void) => void) => {
    const own = color();
    if (own === undefined || !shown()) return;
    const names = Object.entries(variables(own));
    root.dataset['title'] = '';
    for (const [name, value] of names) root.style.setProperty(name, value);
    onCleanup(() => {
      delete root.dataset['title'];
      for (const [name] of names) root.style.removeProperty(name);
    });
  };
  // Not one of the page's own effects: they stop while it is kept for the way back.
  const bar = effect(paint, { injector: inject(EnvironmentInjector) });
  inject(DestroyRef).onDestroy(() => bar.destroy());
}
