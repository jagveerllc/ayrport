import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { describe, expect, it } from 'vitest';
import { TitleColor, colorBar, onColor } from './title-color';

describe('onColor', () => {
  it('puts black or white words on a color, whichever is easier to read', () => {
    expect(onColor('#ffb224')).toEqual({ words: '#000000', under: '#ffffff', accent: true });
    expect(onColor('#02102f')).toEqual({ words: '#ffffff', under: '#000000', accent: true });
  });

  it('leaves out the red button on a color that is as light or as dark as it', () => {
    expect(onColor('#e5162b').accent).toBe(false);
    expect(onColor('#f36721').accent).toBe(false);
  });
});

describe('TitleColor', () => {
  @Component({ imports: [TitleColor], template: `<p [appTitleColor]="color()"></p>` })
  class Host {
    readonly color = signal<string | null | undefined>('#ffb224');
    constructor() {
      colorBar(this.color);
    }
  }

  it('gives a title its color, and the bar above it as long as the page is open', () => {
    const fixture = TestBed.createComponent(Host);
    fixture.detectChanges();
    const style = (fixture.nativeElement as HTMLElement).querySelector('p')!.style;
    const root = document.documentElement;
    expect(style.getPropertyValue('--title')).toBe('#ffb224');
    expect(style.getPropertyValue('--title-words')).toBe('#000000');
    expect(root.style.getPropertyValue('--title-logo')).toBe('brightness(0)');
    expect(root.dataset['title']).toBe('');
    expect(root.style.getPropertyValue('--title')).toBe('#ffb224');

    fixture.componentInstance.color.set(null);
    fixture.detectChanges();
    expect(style.getPropertyValue('--title')).toBe('');
    expect(root.style.getPropertyValue('--title')).toBe('');
    // A title without a color has a gray bar, so the page still says that it is one.
    expect(root.dataset['title']).toBe('');

    fixture.destroy();
    expect(root.dataset['title']).toBeUndefined();
  });
});
