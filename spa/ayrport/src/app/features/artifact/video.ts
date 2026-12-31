import { StudioProblem } from './problem';
import { type ArtifactProject, validPath } from './project';

const timing = /^(?:([0-9]{2,6}):)?([0-5][0-9]):([0-5][0-9])\.([0-9]{3})$/;
function milliseconds(value: string) {
  const match = timing.exec(value);
  if (!match) return NaN;
  return (
    ((Number(match[1] ?? 0) * 60 + Number(match[2])) * 60 + Number(match[3])) * 1000 +
    Number(match[4])
  );
}

// Check a usable cue. Rendering and full cue syntax remain the browser's responsibility.
export function hasCue(text: string) {
  const [header, ...blocks] = text.replace(/\r\n?/g, '\n').split(/\n{2,}/);
  if (!/^\uFEFF?WEBVTT(?:[ \t]|$)/.test(header.split('\n')[0])) return false;
  return blocks.some((block) => {
    if (/^(NOTE|STYLE|REGION)(\s|$)/.test(block)) return false;
    const lines = block.split('\n');
    const index = lines[0].includes('-->') ? 0 : 1;
    if (!lines[index + 1]?.trim()) return false;
    const [start, arrow, end] = lines[index].split(/[ \t]+/);
    return arrow === '-->' && milliseconds(start) < milliseconds(end);
  });
}

export function videoSnippet(project: ArtifactProject, clip: string, cues: string, poster: string) {
  const file = (path: string, pattern: RegExp) => {
    if (!validPath(path) || !pattern.test(path) || !project.files.some((f) => f.path === path))
      throw new StudioProblem('Choose files from this project.');
    return path.replaceAll(' ', '%20');
  };
  const src = file(clip, /\.(webm|mp4|mov)$/i);
  const art = poster ? ' poster="' + file(poster, /\.(jpe?g|png|webp|avif)$/i) + '"' : '';
  let track = '';
  if (cues) {
    const source = project.files.find((f) => f.path === cues);
    if (!source || !('text' in source) || !hasCue(source.text))
      throw new StudioProblem('Start your .vtt file with WEBVTT and include a timed cue.');
    track =
      '\n  <track default kind="captions" label="Captions" src="' + file(cues, /\.vtt$/i) + '">\n';
  }
  return (
    '<video controls playsinline preload="metadata" style="max-width:100%" src="' +
    src +
    '"' +
    art +
    '>' +
    track +
    '</video>'
  );
}
