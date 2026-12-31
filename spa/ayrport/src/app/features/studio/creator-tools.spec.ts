import { TestBed } from '@angular/core/testing';
import { describe, expect, it } from 'vitest';
import { provideTestInstance, type TestInstance } from '@/core/instance.testing';
import { CreatorTools } from './creator-tools';

describe('CreatorTools', () => {
  function render(config: TestInstance = {}): HTMLElement {
    TestBed.configureTestingModule({ providers: [provideTestInstance(config)] });
    const fixture = TestBed.createComponent(CreatorTools);
    fixture.detectChanges();
    return fixture.nativeElement;
  }

  it('says how a file is made, where the guides are, and has every download', () => {
    const tools = render();
    expect(tools.textContent).toContain('ayr.json');
    expect(tools.querySelector('a[target]')?.getAttribute('href')).toBe(
      'https://ayrport.org/docs/'
    );
    expect(
      [...tools.querySelectorAll('a[download]')].map((link) => link.getAttribute('href'))
    ).toEqual(['/sdk/rocket-run.ayr', '/sdk/ayrport-upload.mjs', '/ayrport-desktop-upload.py']);
  });

  it('leaves out the uploader that cannot sign in', () => {
    const tools = render({ customization: { features: { connectors: false } } });
    expect(tools.querySelector('a[href="/sdk/ayrport-upload.mjs"]')).not.toBeNull();
    expect(tools.querySelector('a[href="/ayrport-desktop-upload.py"]')).toBeNull();
  });

  it('hides publishing help where releases are disabled', () => {
    expect(render({ catalog: { publishable: false } }).querySelector('details')).toBeNull();
  });
});
