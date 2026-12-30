import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { describe, expect, it } from 'vitest';
import type { PublicationKind } from '@/api/types';
import { provideTestInstance, testLabels } from '@/core/instance.testing';
import { KindLine } from './kind-line';

describe('KindLine', () => {
  function render(kinds: PublicationKind[], inputs: Record<string, unknown>) {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestInstance({ kinds, labels: testLabels })],
    });
    const fixture = TestBed.createComponent(KindLine);
    for (const [name, value] of Object.entries(inputs)) fixture.componentRef.setInput(name, value);
    fixture.detectChanges();
    const element: HTMLElement = fixture.nativeElement;
    return {
      text: element.textContent,
      links: [...element.querySelectorAll('a')].map((a) => a.getAttribute('href')),
    };
  }
  const game = { of: 'game', labels: { genre: 'racing' }, facts: ['5 min'] };

  it('says what a title is, and leads to those like it', () => {
    expect(render(['game'], game)).toEqual({
      text: 'Artifact, Racing, 5 min',
      links: ['/artifacts', '/artifacts?label=genre:racing'],
    });
  });

  it('has no links to a list that this instance doesn’t have', () => {
    expect(render(['story'], game)).toEqual({ text: 'Artifact, Racing, 5 min', links: [] });
  });
});
