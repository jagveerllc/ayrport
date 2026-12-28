import { TestBed } from '@angular/core/testing';
import { provideTestApp } from '@jagveerllc/platform/testing';
import { describe, expect, it } from 'vitest';
import { provideTestInstance } from '@/core/instance.testing';
import { CollectionCardComponent } from './collection-card';
import { cardOf } from './collections';
import { testCard, testCollection, testWork } from './collections.testing';

function render(card = testCard('1'), inputs: Record<string, unknown> = {}): HTMLElement {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({ providers: [provideTestApp(), provideTestInstance()] });
  const fixture = TestBed.createComponent(CollectionCardComponent);
  for (const [name, value] of Object.entries({ card, ...inputs }))
    fixture.componentRef.setInput(name, value);
  fixture.detectChanges();
  return fixture.nativeElement as HTMLElement;
}
const facts = (element: HTMLElement) =>
  element.querySelector('.collection-facts')!.textContent.trim();
const color = (element: HTMLElement) =>
  element.querySelector<HTMLElement>('.collection-card')!.style.getPropertyValue('--title');

describe('CollectionCard', () => {
  it('stands on its own color, or on the one of the title whose picture it shows', () => {
    const { cover } = testCard('1');
    expect(color(render())).toBe('#d7263d');
    expect(color(render(testCard('1', { color: null })))).toBe('');
    const ofTitle = { ...cover!, uploaded: false, color: '#2ec4b6' };
    expect(color(render(testCard('1', { color: null, cover: ofTitle })))).toBe('#2ec4b6');
  });

  it('says how much is inside and whose it is, and to its owner who can see it', () => {
    const maker = { handle: 'moonlit', name: null } as never;
    expect(facts(render(testCard('1', { works: 1, maker })))).toBe('1 title · @moonlit');
    const mine = { mine: true, visibility: 'unlisted' as const, maker };
    expect(facts(render(testCard('1', mine)))).toBe('3 titles · Anyone with the link');
    expect(facts(render(testCard('1', { hidden: true, maker })))).toBe(
      '3 titles · Hidden by a moderator'
    );
  });

  it('has a plain picture where everyone may see it, and nothing to press in a preview', () => {
    const element = render();
    expect(element.querySelector('img')!.getAttribute('src')).toBe('/covers/1/preview');
    expect(element.querySelector('app-save-round button')).not.toBeNull();
    const own = render(testCard('1', { visibility: 'private' }), { still: true });
    expect(own.querySelector('img[src="/covers/1/preview"]')).toBeNull();
    expect(own.querySelector('button')).toBeNull();
  });

  it('shows a few other titles from inside beside the cover', () => {
    const works = ['a', 'b', 'c', 'd', 'e'].map((id) => testWork(id, { coverUrl: `/p/${id}` }));
    const items = [testWork('text'), ...works].map((work) => ({ work, note: null }));
    const cover = { url: '/p/b', fullUrl: '/p/b', alt: '', uploaded: false };
    const card = cardOf(testCollection({ items, cover, coverId: 'b' }));
    expect(card.works).toBe(6);
    expect(card.peek.map(({ id }) => id)).toEqual(['a', 'c', 'd']);
  });
});
