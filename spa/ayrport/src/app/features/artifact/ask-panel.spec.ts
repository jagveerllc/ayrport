import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideTestInstance } from '@/core/instance.testing';
import { provideTestWorkspaces, testWorkspace } from '@/core/workspaces/workspace.testing';
import { AskPanel } from './ask-panel';
import type { Ask, Asks, Clash, WrittenKind } from './asks';
import { readyAsk, testAsk, testPrices } from './asks.testing';
import type { ArtifactProject } from './project';
import type { ProjectSession } from './project-session';

const page: ArtifactProject = {
  files: [
    { path: 'ayr.json', text: '{}' },
    { path: 'index.html', text: '<p>A shore</p>' },
  ],
};
const plan: ArtifactProject = {
  files: [page.files[0], { path: 'source/plan.md', text: 'Ten moons rise.' }],
};
const played = (errors: string[] = [], repairs = 0, end: 'won' | null = 'won') => ({
  screens: (['wide', 'phone'] as const).map((screen) => ({ screen, started: true, end })),
  errors,
  repairs,
});

function render(all: Ask[] = [], project = page, costUsd = 0.02) {
  TestBed.configureTestingModule({
    providers: [
      provideTestInstance({
        aiModels: [
          { id: 'plain', name: 'Plain', usageMultiplier: 1, default: true },
          { id: 'large', name: 'Large', usageMultiplier: 3 },
        ],
      }),
      provideTestWorkspaces([testWorkspace()]),
    ],
  });
  const prices = { Plan: 0.001, Make: 0.08, Change: 0.02 };
  const asks = {
    brief: signal(''),
    open: signal<unknown>(null),
    all: signal(all.map((ask) => ({ ask, costUsd }))),
    loaded: signal(true),
    enabled: signal(true),
    mode: signal('words'),
    draws: signal(false),
    speaks: signal(false),
    plays: signal(true),
    running: signal(null),
    moving: signal(false),
    busy: signal(false),
    clash: signal<Clash | null>(null),
    problem: signal(''),
    price: (kind: WrittenKind) => testPrices(prices[kind])[0],
    doing: () => 'Writing…',
    load: vi.fn(),
    send: vi.fn(),
    start: vi.fn(),
    stop: vi.fn(),
    undo: vi.fn(),
    bringBack: vi.fn(),
    decide: vi.fn(),
  };
  const fixture = TestBed.createComponent(AskPanel);
  fixture.componentRef.setInput('session', {
    asks: asks as unknown as Asks,
    project: signal(project),
    locked: signal(false),
    build: signal(null),
  } as unknown as ProjectSession);
  fixture.detectChanges();
  const element: HTMLElement = fixture.nativeElement;
  const button = (name: string) =>
    [...element.querySelectorAll('button')].find((one) => one.textContent.trim().startsWith(name));
  return {
    fixture,
    element,
    asks,
    button,
    press: (name: string) => {
      button(name)!.click();
      fixture.detectChanges();
    },
    text: () => element.textContent.replace(/\s+/g, ' '),
  };
}

describe('AskPanel', () => {
  it('says what a request costs before anybody sends it, and sends only with words', () => {
    const { fixture, element, asks, button, text } = render();
    const send = button('Change it, about 2¢')!;
    expect(send.disabled).toBe(true);
    expect(text()).toContain('It never costs more than 8¢. Plain gets your request');
    const box = element.querySelector('textarea')!;
    box.value = 'Give people more time.';
    box.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    send.click();
    expect(asks.send).toHaveBeenCalledExactlyOnceWith('Change');
    asks.busy.set(true);
    fixture.detectChanges();
    element.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
    expect(asks.send).toHaveBeenCalledTimes(1);
  });

  it('asks about the plan while there is only a plan', () => {
    const { button, element } = render([], plan);
    expect(element.querySelector('label')!.textContent).toBe(
      'What should be different in the plan?'
    );
    expect(button('Change the plan, less than 1¢')).toBeDefined();
  });

  it('says how the test went, what is still wrong, and what repairing it costs', () => {
    const wrong = 'moon is not defined (main.js:4)';
    const { asks, press, text } = render([
      readyAsk({ id: 'a0', test: played([], 1), outcome: 'Kept' }),
      readyAsk({ id: 'a1', test: played([wrong], 2), outcome: 'Kept' }),
    ]);
    expect(text()).toContain(
      'Played to the end on a wide screen and on a phone, after one repair.'
    );
    expect(text()).toContain(`after 2 repairs. This is still wrong: ${wrong}`);
    press('Repair it, about 2¢');
    expect(asks.start).toHaveBeenCalledExactlyOnceWith(
      'Change',
      `A test found this. Repair it.\n${wrong}`
    );
  });

  it('claims no more than the test has shown', () => {
    const { text } = render([
      readyAsk({ id: 'a0', test: played([], 0, null) }),
      readyAsk({ id: 'a1', test: { screens: [], errors: [], repairs: 0 } }),
    ]);
    expect(text()).toContain('without a mistake. The test didn’t get to its end.');
    expect(text()).toContain('Checked as a file, and not played yet.');
  });

  it('undoes a change and brings it back', () => {
    const kept = readyAsk({ id: 'a1', outcome: 'Kept' });
    const undone = readyAsk({ id: 'a0', outcome: 'Undone' });
    const { asks, press, text } = render([undone, kept]);
    press('Undo');
    expect(asks.undo).toHaveBeenCalledExactlyOnceWith(kept);
    press('Bring it back');
    expect(asks.bringBack).toHaveBeenCalledExactlyOnceWith(undone);
    expect(text()).toContain('main.js 1 line added, 1 taken out');
  });

  it('says that a failed request cost nothing, and leads to the usage when none is left', () => {
    const { element, text } = render(
      [testAsk({ state: 'Failed', step: null, code: 'usage-limit', note: 'No usage left.' })],
      page,
      0
    );
    expect(text()).toContain('No usage left.');
    expect(text()).toContain('It cost nothing.');
    expect(element.querySelector('a')!.textContent).toBe('See your usage');
  });

  it('can be stopped while it works', () => {
    const { asks, press, text } = render([testAsk()]);
    expect(text()).toContain('Writing…');
    press('Stop');
    expect(asks.stop).toHaveBeenCalledTimes(1);
  });

  it('lets the person decide about lines that both have changed', () => {
    const { fixture, asks, press, text } = render([readyAsk()]);
    asks.clash.set({ ask: readyAsk(), outcome: 'Kept', files: ['main.js'] });
    fixture.detectChanges();
    expect(text()).toContain('You have changed the same lines of main.js.');
    press('Keep what I wrote');
    expect(asks.decide).toHaveBeenLastCalledWith(false);
    asks.clash.set({ ask: readyAsk(), outcome: 'Undone', files: ['main.js'] });
    fixture.detectChanges();
    expect(text()).toContain('without what came later');
    press('Undo it all the same');
    expect(asks.decide).toHaveBeenLastCalledWith(true);
  });

  it('shows the newest first, and the earlier ones on demand', () => {
    const { element, press } = render(
      Array.from({ length: 8 }, (_, at) => readyAsk({ id: `a${at}`, brief: `Request ${at}` }))
    );
    const briefs = () =>
      [...element.querySelectorAll('[data-testid="asks"] > li > p:first-child')].map((one) =>
        one.textContent.trim()
      );
    expect(briefs()).toEqual([7, 6, 5, 4, 3, 2].map((at) => `Request ${at}`));
    press('Show 2 earlier requests');
    expect(briefs()).toHaveLength(8);
  });
});
