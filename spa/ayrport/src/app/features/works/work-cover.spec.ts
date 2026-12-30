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

  it('shows the title on its page color when no cover is set', () => {
    const cover = render({ kind: 'game', color: '#4fc7c0' });
    expect(cover.textContent).toContain('Tide');
    expect(color(cover)).toBe('#4fc7c0');
    expect(color(render({ kind: 'game' }))).toBe('');
  });
});
