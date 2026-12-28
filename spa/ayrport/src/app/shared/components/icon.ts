import { Component, computed, input } from '@angular/core';

/** Lines on a square of 24, all drawn alike. */
const LINES = {
  search: 'M17 10.5a6.5 6.5 0 1 1-13 0a6.5 6.5 0 0 1 13 0zM15.5 15.5l5 5',
  heart:
    'M12 20.5S3.5 15.6 3.5 9.3A4.6 4.6 0 0 1 12 6.9a4.6 4.6 0 0 1 8.5 2.4c0 6.3-8.5 11.2-8.5 11.2z',
  chat: 'M4 5h16v11.5H10.5L6 20.5v-4H4z',
  share: 'M12 15V3.5m-4 4 4-4 4 4M5 12v8.5h14V12',
  save: 'M6.5 3.5h11v17L12 16.5 6.5 20.5z',
  bell: 'M18 10.2a6 6 0 0 0-12 0c0 4.7-1.9 5.8-2.4 7-.2.5.1 1 .7 1h15.4c.6 0 .9-.5.7-1-.5-1.2-2.4-2.3-2.4-7zM10 21.3a2.5 2.5 0 0 0 4 0',
  plus: 'M12 5v14M5 12h14',
  pencil:
    'M4.5 19.5l1-4.2L16.6 4.2a1.8 1.8 0 0 1 2.6 0l.6.6a1.8 1.8 0 0 1 0 2.6L8.7 18.5zM14.6 6.2l3.2 3.2',
  up: 'm6 15 6-6 6 6',
  down: 'm6 9 6 6 6-6',
  left: 'm15 6-6 6 6 6',
  right: 'm9 6 6 6-6 6',
  sound: 'M4 9.5v5h3.5L12 18.5v-13L7.5 9.5zM15.5 9a4 4 0 0 1 0 6M18 6.5a7.7 7.7 0 0 1 0 11',
  muted: 'M4 9.5v5h3.5L12 18.5v-13L7.5 9.5zM16 9.5l5 5m0-5-5 5',
  pause: 'M8.5 5v14M15.5 5v14',
  next: 'M5.5 5.5 14 12l-8.5 6.5zM18 5.5v13',
  again: 'M4.5 12a7.5 7.5 0 1 1 2.2 5.3M4.5 6.5V12H10',
  close: 'm6 6 12 12M18 6 6 18',
  flag: 'M5.5 21V4.5h13l-3 4.5 3 4.5h-13',
  filter:
    'M4 7h9m4 0h3M4 17h3m4 0h9M17 7a2 2 0 1 1-4 0a2 2 0 0 1 4 0zM11 17a2 2 0 1 1-4 0a2 2 0 0 1 4 0z',
  shuffle:
    'M3 6.5h2c6 0 7.5 11 13.5 11H21m-3-3 3 3-3 3M3 17.5h2c2 0 3.5-1.4 4.8-3.2M13.7 9.7c1.3-1.8 2.8-3.2 4.8-3.2H21m-3-3 3 3-3 3',
} as const;
const PLAY = 'M6 3.6c0-1.3 1.4-2 2.5-1.4l12.2 8.4c.9.7.9 2 0 2.7L8.5 21.8C7.4 22.5 6 21.7 6 20.4z';

export type IconName = keyof typeof LINES | 'play';

/** A picture for something that people do. Decoration: the button around it says what it does. */
@Component({
  selector: 'app-icon',
  host: { class: 'inline-flex flex-none', 'aria-hidden': 'true' },
  template: `
    <svg
      viewBox="0 0 24 24"
      [attr.width]="size()"
      [attr.height]="size()"
      [attr.fill]="solid() || name() === 'play' ? 'currentColor' : 'none'"
      [attr.stroke]="name() === 'play' ? 'none' : 'currentColor'"
      [attr.stroke-width]="weight()"
      stroke-linecap="round"
      stroke-linejoin="round"
    >
      <path [attr.d]="path()" />
    </svg>
  `,
})
export class Icon {
  readonly name = input.required<IconName>();
  readonly size = input(20);
  readonly weight = input(2);
  /** Filled, such as the heart of a title that the person likes. */
  readonly solid = input(false);
  protected readonly path = computed(() => {
    const name = this.name();
    return name === 'play' ? PLAY : LINES[name];
  });
}
