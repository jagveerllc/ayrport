import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { TitleName } from './title-name';

describe('TitleName', () => {
  @Component({
    imports: [TitleName],
    styles: 'h1 { font-size: 60px }',
    template: `<h1 [appTitleName]="name()">{{ name() }}</h1>`,
  })
  class Host {
    readonly name = signal('');
  }

  afterEach(() => vi.restoreAllMocks());

  it('makes the letters smaller only where the longest word is wider than the heading', () => {
    // A heading of 300 pixels, with letters that are half as wide as their size.
    vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(function (
      this: HTMLElement
    ) {
      const letters = Math.max(...this.textContent.split(' ').map((word) => word.length));
      const word = (letters * parseFloat(getComputedStyle(this).fontSize)) / 2;
      return { width: this.style.width === 'min-content' ? word : 300 } as DOMRect;
    });
    const fixture = TestBed.createComponent(Host);
    const heading = (fixture.nativeElement as HTMLElement).querySelector('h1')!;
    const show = (name: string) => {
      fixture.componentInstance.name.set(name);
      fixture.detectChanges();
      expect(heading.style.width + heading.style.overflowWrap).toBe('');
      return heading.style.fontSize;
    };

    expect(show('Late at the lake')).toBe('');
    expect(heading.hasAttribute('data-long')).toBe(false);
    expect(parseFloat(show('Counterclockwise'))).toBeCloseTo(37.1, 1);
    expect(show('Applications for the post')).toBe('49.5px');
    expect(heading.hasAttribute('data-long')).toBe(true);
    expect(show('A' + 'h'.repeat(60))).toBe('16px');
    expect(show('Low water')).toBe('');
  });
});
