import { TestBed } from '@angular/core/testing';
import { WorkCover } from './work-cover';
import type { Card } from './works';

describe('WorkCover', () => {
  const render = (card: Partial<Card>) => {
    const fixture = TestBed.createComponent(WorkCover);
    fixture.componentRef.setInput('card', { id: 'a', title: 'Tide', description: '', ...card });
    fixture.detectChanges();
    return fixture.nativeElement as HTMLElement;
  };
  const color = (cover: HTMLElement) =>
    cover.querySelector<HTMLElement>('.own')!.style.getPropertyValue('--title');

  it('shows the first lines of a poem on the colour of its page', () => {
    const cover = render({ kind: 'poem', excerpt: 'I am only going out.', color: '#4fc7c0' });
    expect(cover.textContent).toContain('I am only going out.');
    expect(color(cover)).toBe('#4fc7c0');
  });

  it('shows the title of a poem without an excerpt, and no colour of its own', () => {
    const cover = render({ kind: 'poem' });
    expect(cover.textContent).toContain('Tide');
    expect(color(cover)).toBe('');
  });

  it('shows a wave on the colour of a track without a picture', () => {
    const cover = render({ kind: 'track', color: '#4fc7c0' });
    expect(cover.querySelector('svg rect')).not.toBeNull();
    expect(color(cover)).toBe('#4fc7c0');
  });
});
