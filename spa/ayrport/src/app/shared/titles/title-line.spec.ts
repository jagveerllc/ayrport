import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { describe, expect, it } from 'vitest';
import { provideTestInstance, testLabels } from '@/core/instance.testing';
import { TitleLine } from './title-line';

describe('TitleLine', () => {
  function render(titles: boolean, inputs: Record<string, unknown>) {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestInstance({ titles, labels: testLabels })],
    });
    const fixture = TestBed.createComponent(TitleLine);
    for (const [name, value] of Object.entries(inputs)) fixture.componentRef.setInput(name, value);
    fixture.detectChanges();
    const element: HTMLElement = fixture.nativeElement;
    return {
      text: element.textContent,
      links: [...element.querySelectorAll('a')].map((a) => a.getAttribute('href')),
    };
  }
  const game = { labels: { genre: 'racing' }, facts: ['5 min'] };

  it('says what a title is, and leads to those like it', () => {
    expect(render(true, game)).toEqual({
      text: 'Artifact, Racing, 5 min',
      links: ['/artifacts', '/artifacts?label=genre:racing'],
    });
  });

  it('has no links to a list that this instance doesn’t have', () => {
    expect(render(false, game)).toEqual({ text: 'Artifact, Racing, 5 min', links: [] });
  });
});
