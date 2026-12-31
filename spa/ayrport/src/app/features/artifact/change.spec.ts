import { type FileChange, answerIn, isIdea, reversed, takeIn, withAnswer } from './change';
import type { ArtifactProject } from './project';

const project: ArtifactProject = {
  files: [
    { path: 'ayr.json', text: '{}' },
    { path: 'main.js', text: 'one\ntwo\nthree\nfour\n' },
    { path: 'cover.png', sha256: 'a'.repeat(64) },
  ],
};
const changes: FileChange[] = [
  { path: 'main.js', before: 'one\ntwo\nthree\nfour\n', after: 'one\n2\nthree\nfour\n' },
  { path: 'style.css', before: null, after: 'p {}\n' },
];
const text = ({ files }: ArtifactProject, path: string) => files.find((file) => file.path === path);

describe('A change of the AI model', () => {
  it('goes into the files, and out of them again', () => {
    const { project: next, clashes } = takeIn(project, changes);
    expect(clashes).toEqual([]);
    expect(text(next, 'main.js')).toEqual({ path: 'main.js', text: changes[0].after });
    expect(text(next, 'style.css')).toEqual({ path: 'style.css', text: 'p {}\n' });
    expect(takeIn(next, changes).project).toBe(next);
    expect(takeIn(next, reversed(changes)).project).toEqual(project);
  });

  it('leaves what somebody wrote since', () => {
    const wrote = (own: string) => ({
      files: project.files.map((file) => (file.path === 'main.js' ? { ...file, text: own } : file)),
    });
    const later = wrote('one\ntwo\nthree\nfour\nfive\n') as ArtifactProject;
    const { project: next } = takeIn(later, changes);
    expect(text(next, 'main.js')).toMatchObject({ text: 'one\n2\nthree\nfour\nfive\n' });
    expect(takeIn(next, reversed(changes)).project).toEqual(later);

    const same = wrote('one\nTWO\nthree\nfour\n') as ArtifactProject;
    // All or nothing: the other file waits too.
    expect(takeIn(same, changes)).toEqual({ project: same, clashes: ['main.js'] });
    expect(text(takeIn(same, changes, ['main.js']).project, 'main.js')).toMatchObject({
      text: changes[0].after,
    });
  });

  it('asks before a file goes that somebody has changed', () => {
    const { project: next } = takeIn(project, changes);
    const wrote = {
      files: next.files.map((file) =>
        file.path === 'style.css' ? { path: file.path, text: 'p { color: red }\n' } : file
      ),
    };
    expect(takeIn(wrote, reversed(changes)).clashes).toEqual(['style.css']);
    expect(takeIn(wrote, reversed(changes), ['style.css']).project).toEqual(project);
    // A file that is gone already isn't missed.
    const gone = { files: next.files.filter(({ path }) => path !== 'style.css') };
    expect(takeIn(gone, reversed(changes))).toEqual({ project, clashes: [] });
  });

  it('never writes over a picture', () => {
    const picture = { path: 'cover.png', before: null, after: 'text' };
    expect(takeIn(project, [picture]).clashes).toEqual(['cover.png']);
  });
});

describe('A plan', () => {
  const idea: ArtifactProject = {
    files: [
      { path: 'ayr.json', text: '{}' },
      { path: 'source/plan.md', text: 'A storm.\n\n- It ends.\n' },
    ],
  };
  it('is there before anything plays', () => {
    expect(isIdea(idea)).toBe(true);
    expect(isIdea(project)).toBe(false);
    expect(isIdea(null)).toBe(false);
  });
  it('keeps one answer to a question', () => {
    const asked = 'How does it end?';
    const first = withAnswer(idea, asked, 'At dawn.');
    const plan = () => (text(second, 'source/plan.md') as { text: string }).text;
    const second = withAnswer(first, asked, 'In the dark.');
    expect(plan()).toBe('A storm.\n\n- It ends.\n\n**How does it end?** In the dark.\n');
    expect(answerIn(plan(), asked)).toBe('In the dark.');
    expect(answerIn(plan(), 'Another?')).toBe('');
    expect(answerIn(null, asked)).toBe('');
  });
});
