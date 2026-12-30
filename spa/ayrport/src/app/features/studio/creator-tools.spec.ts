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

  it('shows a complete version 3 declaration and only the supported uploader', () => {
    const tools = render();
    const example = tools.querySelector('code.box')!;
    expect(JSON.parse(example.textContent)).toEqual({
      schemaVersion: 3,
      runtime: 'web',
      entrypoint: 'index.html',
    });
    expect(
      [...tools.querySelectorAll('a[download]')].map((link) => link.getAttribute('href'))
    ).toEqual(['/ayrport-desktop-upload.py']);
  });

  it('keeps the guide when the uploader cannot sign in', () => {
    const tools = render({ customization: { features: { connectors: false } } });
    expect(tools.textContent).toContain('ayrport-game.json');
    expect(tools.querySelector('a[download]')).toBeNull();
  });

  it('hides publishing help where releases are disabled', () => {
    expect(render({ catalog: { publishable: [] } }).querySelector('details')).toBeNull();
  });
});
