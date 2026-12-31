import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { Ask, Asks } from './asks';
import { readyAsk, testAsk, testPrices } from './asks.testing';
import { PlanCard } from './plan-card';
import { type ArtifactProject, textOf } from './project';
import type { Change, ProjectSession } from './project-session';

const question = { text: 'Is it calm or fast?', answers: ['Calm', 'Fast'] };

function render(last: Ask = readyAsk({ kind: 'Plan', question, outcome: 'Kept' })) {
  const project = signal<ArtifactProject>({
    files: [
      { path: 'ayr.json', text: '{ "title": "Moon tap" }' },
      { path: 'source/plan.md', text: 'Ten moons rise.\n\n- **It ends:** when all are up.\n' },
    ],
  });
  const asks = {
    all: signal([{ ask: last, costUsd: 0 }]),
    plays: signal(true),
    busy: signal(false),
    running: signal<Ask | null>(null),
    price: () => testPrices(0.11)[0],
    start: vi.fn(),
  };
  const fixture = TestBed.createComponent(PlanCard);
  fixture.componentRef.setInput('session', {
    asks: asks as unknown as Asks,
    project,
    list: signal({ title: 'Moon tap' }),
    locked: signal(false),
    edit: (next: Change) => project.set(next.project),
  } as unknown as ProjectSession);
  fixture.detectChanges();
  const element: HTMLElement = fixture.nativeElement;
  return { fixture, element, asks, project };
}

describe('PlanCard', () => {
  it('shows the plan with the price of making it', () => {
    const { element, asks } = render();
    expect(element.querySelector('h2')!.textContent).toBe('Moon tap');
    expect(element.querySelector('li strong')!.textContent).toBe('It ends:');
    const make = element.querySelector<HTMLButtonElement>('.btn-primary')!;
    expect(make.textContent.trim()).toBe('Make it, about 11¢');
    expect(element.textContent).toContain('All of it never costs more than 44¢.');
    make.click();
    expect(asks.start).toHaveBeenCalledExactlyOnceWith('Make');
  });

  it('writes an answer into the plan, once', () => {
    const { fixture, element, project } = render();
    const choices = element.querySelectorAll<HTMLInputElement>('input[type="radio"]');
    for (const choice of [choices[1], choices[0]]) {
      choice.click();
      fixture.detectChanges();
    }
    expect(textOf(project(), 'source/plan.md')).toBe(
      'Ten moons rise.\n\n- **It ends:** when all are up.\n\n**Is it calm or fast?** Calm\n'
    );
    expect(choices[0].checked).toBe(true);
    expect(element.textContent.split(question.text)).toHaveLength(2);
  });

  it('only shows the plan while the work is made of it', () => {
    const { fixture, element, asks } = render();
    asks.running.set(testAsk({ kind: 'Make' }));
    fixture.detectChanges();
    expect(element.querySelector('button, input')).toBeNull();
    expect(element.textContent).toContain('It is being made from this.');
  });

  it('asks nothing of a plan that was undone', () => {
    const { element } = render(readyAsk({ kind: 'Plan', question, outcome: 'Undone' }));
    expect(element.querySelector('fieldset')).toBeNull();
  });
});
