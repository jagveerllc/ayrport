import {
  type FileChange,
  answerIn,
  isIdea,
  madeBy,
  madeIn,
  reversed,
  takeIn,
  withAnswer,
} from './change';
import { withMarks } from './contents';
import { type ArtifactProject, putFile, textOf } from './project';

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

  describe('says who made a file by its name, not by lines', () => {
    const [ALL, PART] = ['trainedAlgorithmicMedia', 'compositeWithTrainedAlgorithmicMedia'];
    const song = { path: 'song.mp3', description: 'Rain' };
    const print = (title: string, ...files: object[]) =>
      JSON.stringify({ title, files }, null, 2) + '\n';
    const mark = (path: string, digitalSourceType: string) => ({ path, digitalSourceType });
    const own =
      '{ "title": "Rain",\n  "files": [{ "path": "song.mp3", "description": "Rain" }] }\n';
    const draft = (contents: string, main: string, style?: string): ArtifactProject => ({
      files: [
        { path: 'ayr.json', text: contents },
        { path: 'main.js', text: main },
        ...(style === undefined ? [] : [{ path: 'style.css', text: style }]),
      ],
    });
    const first: FileChange[] = [
      { path: 'ayr.json', before: own, after: print('Rain', song, mark('main.js', PART)) },
      { path: 'main.js', before: 'one\ntwo\nthree\n', after: '1\ntwo\nthree\n' },
    ];
    const second: FileChange[] = [
      {
        path: 'ayr.json',
        before: first[0].after,
        after: print('Rain', song, mark('main.js', PART), mark('style.css', ALL)),
      },
      { path: 'main.js', before: '1\ntwo\nthree\n', after: '1\ntwo\n3\n' },
      { path: 'style.css', before: null, after: 'p {}\n' },
    ];
    const start = draft(own, 'one\ntwo\nthree\n');
    const once = takeIn(start, first).project;
    const twice = takeIn(once, second).project;

    it('and goes back to exactly what was there, the newest first', () => {
      expect(textOf(twice, 'ayr.json')).toBe(second[0].after);
      const back = takeIn(twice, reversed(second), [], new Map([['main.js', PART]])).project;
      expect(back).toEqual(once);
      expect(takeIn(back, reversed(first), [], new Map([['main.js', '']])).project).toEqual(start);
    });

    it('and asks nothing when the older one goes first', () => {
      const titled = putFile(twice, {
        path: 'ayr.json',
        text: second[0].after!.replace('"Rain",\n  "files"', '"Storm",\n  "files"'),
      });
      // The second change is still in main.js.
      const { project: rest, clashes } = takeIn(
        titled,
        reversed(first),
        [],
        new Map([['main.js', PART]])
      );
      expect(clashes).toEqual([]);
      expect(rest).toEqual(
        draft(
          print('Storm', song, mark('main.js', PART), mark('style.css', ALL)),
          'one\ntwo\n3\n',
          'p {}\n'
        )
      );
      const none = new Map([
        ['main.js', ''],
        ['style.css', ''],
      ]);
      expect(takeIn(rest, reversed(second), [], none)).toEqual({
        project: draft(print('Storm', song), 'one\ntwo\nthree\n'),
        clashes: [],
      });
      expect(madeIn(second, 'style.css')).toEqual({ before: '', after: ALL });
      expect(madeIn(second, 'main.js')).toBeNull();
      expect(madeBy(rest, 'main.js')).toBe(PART);
    });

    it('and still asks when both changed the same words', () => {
      const renamed = [{ ...first[0], after: print('Shower', song, mark('main.js', PART)) }];
      const wrote = putFile(takeIn(start, renamed).project, {
        path: 'ayr.json',
        text: print('Storm', song, mark('main.js', PART), mark('style.css', ALL)),
      });
      const back = [{ ...renamed[0], before: print('Rain', song) }];
      expect(takeIn(wrote, reversed(back)).clashes).toEqual(['ayr.json']);
      const { project: whole } = takeIn(wrote, reversed(back), ['ayr.json']);
      expect(textOf(whole, 'ayr.json')).toBe(
        print('Rain', song, mark('main.js', PART), mark('style.css', ALL))
      );
    });

    it('and leaves the list of files where it is', () => {
      const list = { files: [mark('a.js', ALL)], title: 'Rain' };
      const next = withMarks(
        list,
        new Map([
          ['a.js', ''],
          ['b.js', PART],
        ])
      );
      expect(JSON.stringify(next)).toBe(
        JSON.stringify({ files: [mark('b.js', PART)], title: 'Rain' })
      );
    });

    it('and says it about the source in the list of the source', () => {
      const project = putFile(putFile(start, { path: 'source/main.gd', text: 'pass' }), {
        path: 'source/source.json',
        text: '{"kind":"godot"}',
      });
      const made = new Map([['source/main.gd', ALL]]);
      const { project: said } = takeIn(project, [], [], made);
      expect(textOf(said, 'source/source.json')).toBe(
        JSON.stringify({ kind: 'godot', files: [mark('main.gd', ALL)] })
      );
      expect(textOf(said, 'ayr.json')).toBe(own);
      expect(takeIn(said, [], [], new Map([['source/main.gd', '']])).project).toEqual(project);
    });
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
    // Pictures for it, and the words of a recording, are nothing to play yet.
    const picture = { path: 'pictures/fox.jpg', sha256: 'b'.repeat(64) };
    const words = { path: 'voices/fox.txt', text: 'Sleep.' };
    expect(isIdea({ files: [...idea.files, picture, words] })).toBe(true);
    const shown = { path: 'ayr.json', text: '{"entry":"pictures/fox.jpg"}' };
    expect(isIdea({ files: [shown, picture] })).toBe(false);
    expect(isIdea(null)).toBe(false);
    // A game that was opened and not built yet.
    expect(isIdea(putFile(idea, { path: 'source/main.gd', text: 'pass' }))).toBe(false);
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
