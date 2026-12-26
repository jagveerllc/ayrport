import { TestBed } from '@angular/core/testing';
import { describe, expect, it } from 'vitest';
import { provideTestInstance } from '@/core/instance.testing';
import { CreatorTools } from './creator-tools';

describe('CreatorTools', () => {
  function files(config: Parameters<typeof provideTestInstance>[0]): (string | null)[] {
    TestBed.configureTestingModule({ providers: [provideTestInstance(config)] });
    const fixture = TestBed.createComponent(CreatorTools);
    fixture.detectChanges();
    const links = (fixture.nativeElement as HTMLElement).querySelectorAll('a[download]');
    return [...links].map((link) => link.getAttribute('href'));
  }

  it('offers the game tools, and the desktop uploader only where it can sign in', () => {
    expect(files({ customization: { features: { connectors: false } } })).toEqual([
      '/sdk/ayrport.v2.js',
      '/sdk/ayrport.v2.d.ts',
      '/sdk/ayrport-godot.zip',
      '/sdk/ayrport-sample-game.zip',
      '/sdk/ayrport-upload.mjs',
    ]);
  });

  it('adds the Story tools where stories can be uploaded', () => {
    expect(files({ kinds: ['game', 'story'] })).toContain('/sdk/ayrport-stories.zip');
  });
});
