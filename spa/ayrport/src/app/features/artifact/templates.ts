import { StudioProblem } from './problem';

/** What a new work can start from. `public/templates` has each but the first (`npm run downloads`). */
export interface Template {
  /** The name of its file, or nothing for a page that Studio writes itself. */
  file: string;
  name: string;
  about: string;
  /** It is a project that this Ayrport has to be able to build. */
  built?: boolean;
}

export const TEMPLATES: readonly Template[] = [
  { file: '', name: 'Blank page', about: 'One page with your title.' },
  { file: 'poem', name: 'Poem', about: 'Keeps its line breaks, also on a phone.' },
  { file: 'gallery', name: 'Pictures', about: 'One or more, which can move.' },
  { file: 'track', name: 'Music or speech', about: 'A recording with its words.' },
  { file: 'story', name: 'Story', about: 'Scenes with pictures, sound and choices.' },
  { file: 'web-game', name: 'Game', about: 'Keys, touch and gamepad, with levels and scores.' },
  { file: 'web-app', name: 'App', about: 'A list that keeps what people write into it.' },
  {
    file: 'godot-2d',
    name: 'Godot game, 2D',
    about: 'Run and jump through three levels.',
    built: true,
  },
  {
    file: 'godot-3d',
    name: 'Godot game, 3D',
    about: 'Roll a marble through three islands.',
    built: true,
  },
];

export async function loadTemplate({ file }: Template): Promise<Blob> {
  const answer = await fetch(`/templates/${file}.zip`).catch(() => null);
  // An address that isn't there answers with the app's own page.
  if (!answer?.ok || answer.headers.get('content-type')?.startsWith('text/html'))
    throw new StudioProblem('This template couldn’t be loaded. Try again.');
  return answer.blob();
}
