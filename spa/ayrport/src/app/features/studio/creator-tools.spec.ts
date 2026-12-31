import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { describe, expect, it } from 'vitest';
import { provideTestInstance, type TestInstance } from '@/core/instance.testing';
import { CreatorTools } from './creator-tools';

describe('CreatorTools', () => {
  function render(config: TestInstance = {}): HTMLElement {
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestInstance(config)] });
    const fixture = TestBed.createComponent(CreatorTools);
    fixture.detectChanges();
    return fixture.nativeElement;
  }

  it('says how a file is made, where the guides are, and has the sample', () => {
    const tools = render();
    expect(tools.textContent).toContain('ayr.json');
    expect(tools.querySelector('a[target]')?.getAttribute('href')).toBe(
      'https://ayrport.org/docs/'
    );
    expect(
      [...tools.querySelectorAll('a[download]')].map((link) => link.getAttribute('href'))
    ).toEqual(['/sdk/rocket-run.ayr']);
  });

  it('names the command that publishes only where people can make a key for it', () => {
    const tools = render({ customization: { features: { apiKeys: true } } });
    expect(tools.textContent).toContain('ayrport publish');
    expect(tools.querySelector('a[href="/settings/api-keys"]')).not.toBeNull();
    TestBed.resetTestingModule();
    expect(render({ customization: { features: { apiKeys: false } } }).textContent).not.toContain(
      'ayrport publish'
    );
  });

  it('hides publishing help where releases are disabled', () => {
    expect(render({ catalog: { publishable: false } }).querySelector('details')).toBeNull();
  });
});
