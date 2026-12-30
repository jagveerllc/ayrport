import { describe, it, expect } from 'vitest';
import { hasCue, videoSnippet } from './video';
import type { ArtifactProject } from './project';

const film: ArtifactProject = {
  recipe: 'static-v1',
  kit: 'artifact-v1',
  files: [
    { path: 'film.webm', sha256: 'a'.repeat(64) },
    { path: 'front cover.png', sha256: 'b'.repeat(64) },
    { path: 'words.vtt', text: 'WEBVTT\n\n00:00.000 --> 00:03.000\nWaves crash.' },
    { path: 'draft.vtt', text: 'Waves crash.' },
  ],
};

describe('Video markup', () => {
  it('requires a forward timestamp range and cue text', () => {
    expect(hasCue('WEBVTT Demo\r\n\r\nfirst\r\n00:01.234 --> 00:03.000 line:0\r\nFootsteps')).toBe(
      true
    );
    for (const line of ['hello --> world', '00:05.000 --> 00:02.000', '00:70.000 --> 01:33.000'])
      expect(hasCue('WEBVTT\n\n' + line + '\nOops')).toBe(false);
  });
  it('adds a poster and caption track without autoplay', () => {
    const html = videoSnippet(film, 'film.webm', 'words.vtt', 'front cover.png');
    expect(html).toContain('poster="front%20cover.png"');
    expect(html).toContain('kind="captions"');
    expect(html).not.toContain('autoplay');
  });
  it('only uses project assets and rejects unfinished caption files', () => {
    expect(() => videoSnippet(film, 'film.webm', 'draft.vtt', '')).toThrow();
    expect(() => videoSnippet(film, 'film.webm', '', 'https://example.org/private.jpg')).toThrow();
  });
});
