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

  it('shows a complete version 3 declaration and every tool', () => {
    const tools = render();
    const example = tools.querySelector('code.box')!;
    expect(JSON.parse(example.textContent)).toEqual({
      schemaVersion: 3,
      runtime: 'web',
      entrypoint: 'index.html',
    });
    expect(
      [...tools.querySelectorAll('a[download]')].map((link) => link.getAttribute('href'))
    ).toEqual([
      '/sdk/ayrport.v2.js',
      '/sdk/ayrport.v2.d.ts',
      '/sdk/ayrport-godot.zip',
      '/sdk/ayrport-sample-work.zip',
      '/sdk/ayrport-upload.mjs',
      '/ayrport-desktop-upload.py',
    ]);
  });

  it('leaves out the uploader that cannot sign in', () => {
    const tools = render({ customization: { features: { connectors: false } } });
    expect(tools.textContent).toContain('ayrport-game.json');
    expect(tools.querySelector('a[href="/sdk/ayrport-upload.mjs"]')).not.toBeNull();
    expect(tools.querySelector('a[href="/ayrport-desktop-upload.py"]')).toBeNull();
  });

  it('hides publishing help where releases are disabled', () => {
    expect(render({ catalog: { publishable: false } }).querySelector('details')).toBeNull();
  });
});
