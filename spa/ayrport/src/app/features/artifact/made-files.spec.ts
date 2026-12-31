import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideTestInstance } from '@/core/instance.testing';
import { provideTestWorkspaces, testWorkspace } from '@/core/workspaces/workspace.testing';
import { AskPanel } from './ask-panel';
import { type Ask, Asks } from './asks';
import { drawnAsk, testMade, testPrices as prices } from './asks.testing';
import { type List, parseList } from './contents';
import { putFile, textOf, type ArtifactFile, type ArtifactProject } from './project';
import type { Change, ProjectSession } from './project-session';

const url = '/api/workspaces/ws/works/w/draft/asks';
/** The SHA-256 of the files “1”, “2” and “3”. */
const [first, second, own] = [
  '6b86b273ff34fce19d6b804eff5a3f5747ada4eaa22f1d49c01e52ddb7875b4b',
  'd4735e3a265e16eee03f59718b9b5d03019c07d8b6c51f90da3a666eec13ab35',
  '4e07408562bedb8b60ce05c1decfe3ad16b72230967de01f640b7e4729b49fce',
];
const files = (...more: ArtifactFile[]): ArtifactProject => ({
  files: [
    { path: 'ayr.json', text: '{ "entry": "index.html" }' },
    { path: 'index.html', text: '<p>Snow</p>' },
    ...more,
  ],
});
const photo = { path: 'photo.jpg', sha256: own };
const voices = [
  { name: 'Kore', sounds: 'Firm', higher: true },
  { name: 'Puck', sounds: 'Upbeat', higher: false },
];

/** The panel with the real list of requests behind it, and a session that has the files. */
async function render(asks: Ask[] = [], start = files(), offered = true) {
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideTestInstance({ aiModels: [{ id: 'plain', name: 'Plain', usageMultiplier: 1 }] }),
      provideTestWorkspaces([testWorkspace()]),
    ],
  });
  const http = TestBed.inject(HttpTestingController);
  const project = signal<ArtifactProject | null>(start);
  const list = signal<List | null>(null);
  const read = vi.fn((hash: string) =>
    Promise.resolve(new Blob([String([first, second, own].indexOf(hash) + 1)]))
  );
  const session = {
    id: 'w',
    base: '/api/workspaces/ws/works/w',
    project,
    list: () => list() ?? parseList(textOf(project(), 'ayr.json')!),
    draft: {
      state: signal('saved'),
      flushAndSnapshot: () => Promise.resolve({ revision: 'r1', releaseRevision: '3' }),
    },
    locked: signal(false),
    expired: signal(false),
    build: signal(null),
    read,
    edit: ({ project: next }: Change) => project.set(next),
    write: (change: (list: List) => List) =>
      project.update(
        (now) =>
          now &&
          putFile(now, {
            path: 'ayr.json',
            text: JSON.stringify(change(parseList(textOf(now, 'ayr.json')!)!)),
          })
      ),
  } as unknown as ProjectSession & { asks: Asks };
  Object.assign(session, { asks: TestBed.runInInjectionContext(() => new Asks(session)) });
  const fixture = TestBed.createComponent(AskPanel);
  fixture.componentRef.setInput('session', session);
  document.body.append(fixture.nativeElement);
  void session.asks.load();
  const [price] = prices(0.03);
  http.expectOne(url).flush({
    enabled: true,
    plays: true,
    plan: prices(0.01),
    make: prices(0.08),
    change: prices(0.02),
    asks: asks.map((ask) => ({ ask, costUsd: 0.03 })),
    ...(offered && {
      picture: price,
      styles: { ...price, about: 0.09, most: 0.4 },
      voice: { ...price, about: 0.001, most: 0.01, aboutEach: 0.02, mostEach: 0.05 },
      voices,
    }),
  });
  const element: HTMLElement = fixture.nativeElement;
  const settle = async () => {
    await new Promise((done) => setTimeout(done, 5));
    await fixture.whenStable();
  };
  await settle();
  const button = (name: string) =>
    [...element.querySelectorAll('button')].find((one) =>
      one.textContent.replace(/\s+/g, ' ').trim().startsWith(name)
    );
  return {
    session,
    asks: session.asks,
    http,
    read,
    element,
    settle,
    button,
    press: async (name: string) => {
      button(name)!.click();
      await settle();
    },
    write: async (id: string, text: string) => {
      const field = element.querySelector<HTMLInputElement>(`#${id}`)!;
      field.value = text;
      field.dispatchEvent(new Event(field.tagName === 'SELECT' ? 'change' : 'input'));
      await settle();
    },
    posted: () => http.expectOne({ method: 'POST', url }).request.body,
    said: (name: string) =>
      ((session.list()?.['files'] ?? []) as List[]).find(({ path }) => path === name),
    text: () => element.textContent.replace(/\s+/g, ' '),
  };
}

describe('Pictures and voices', () => {
  beforeEach(() => {
    localStorage.clear();
    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:it');
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);
  });
  afterEach(() => document.body.replaceChildren());

  it('aren’t offered where nothing draws or speaks', async () => {
    const { element } = await render([], files(), false);
    expect(element.querySelector('[aria-label="Ask for"]')).toBeNull();
  });

  it('starts with three styles while the work has no picture, and says what that costs', async () => {
    const { press, write, text, button, posted } = await render();
    await press('Picture');
    expect(button('Draw three, about 9¢')!.disabled).toBe(true);
    expect(text()).toContain('It never costs more than 40¢. The AI model gets your request and');
    await write('picture-brief', ' A fox asleep. ');
    await write('picture-shape', 'tall');
    await press('Draw three');
    expect(posted()).toEqual({
      kind: 'Picture',
      brief: 'A fox asleep.',
      revision: 'r1',
      releaseRevision: '3',
      picture: { shape: 'tall', clear: false, like: [], change: null, styles: true },
    });
  });

  it('goes with the last picture that the model drew, unless somebody says otherwise', async () => {
    const drawn = { path: 'pictures/fox.jpg', sha256: first };
    const { press, write, element, posted } = await render(
      [drawnAsk({ made: [testMade({ sha256: first })] })],
      files(photo, drawn)
    );
    await press('Picture');
    const goes = () =>
      [...element.querySelectorAll('[aria-label="It goes with"] li')].map((one) =>
        one.textContent.trim()
      );
    expect(goes()).toEqual(['pictures/fox.jpg']);
    await write('picture-like', 'photo.jpg');
    element.querySelector<HTMLElement>('[aria-label="Leave out pictures/fox.jpg"]')!.click();
    await write('picture-brief', 'The dog.');
    expect(goes()).toEqual(['photo.jpg']);
    await press('Draw it, about 3¢');
    expect(posted().picture).toEqual({
      shape: 'wide',
      clear: false,
      like: ['photo.jpg'],
      change: null,
      styles: false,
    });
  });

  it('changes a picture of the person', async () => {
    const { press, write, element, posted } = await render([], files(photo));
    await press('Picture');
    await write('picture-of', 'photo.jpg');
    expect(element.querySelector('#picture-shape')).toBeNull();
    await write('picture-brief', 'Make it night.');
    await press('Change it, about 3¢');
    expect(posted().picture).toMatchObject({ shape: null, change: 'photo.jpg', styles: false });
  });

  it('reads a text aloud, for a price that goes with its length', async () => {
    const { press, write, posted, asks } = await render();
    await press('Voice');
    await write('voice-brief', 'é'.repeat(1000));
    await write('voice-name', 'Puck');
    await write('voice-style', ' softly ');
    // 2,000 bytes.
    expect(asks.voicePrice()).toEqual({ model: 'plain', about: 0.041, most: 0.11 });
    await press('Read it aloud, about 4¢');
    expect(posted()).toMatchObject({ kind: 'Voice', voice: { name: 'Puck', style: 'softly' } });
  });

  it('shows a picture first, puts it in when somebody says so, and takes it out again', async () => {
    const { press, text, said, session, element, button, asks } = await render([
      drawnAsk({ made: [testMade({ sha256: first })] }),
    ]);
    expect(session.project()!.files).toHaveLength(2);
    await press('Use this picture');
    expect(said('pictures/sleeping-fox.jpg')).toMatchObject({
      digitalSourceType: 'trainedAlgorithmicMedia',
    });
    expect(text()).toContain('In the work as pictures/sleeping-fox.jpg.');
    expect(document.activeElement?.getAttribute('data-made')).toBe(first);
    await press('Use as the cover');
    expect(session.list()!['cover']).toEqual({
      file: 'pictures/sleeping-fox.jpg',
      alt: 'A fox asleep under a lamp.',
    });
    expect(button('Use as the cover')).toBeUndefined();
    await press('Say where it goes');
    const box = element.querySelector<HTMLTextAreaElement>('#ask-brief')!;
    expect(box.value).toBe('Show pictures/sleeping-fox.jpg where it fits best.');
    expect(document.activeElement).toBe(box);

    asks.brief.set('');
    session.edit({
      project: putFile(session.project()!, {
        path: 'index.html',
        text: '<img src="pictures/sleeping-fox.jpg" />',
      }),
    });
    await press('Undo');
    expect(session.project()!.files).toHaveLength(2);
    expect(text()).toContain('index.html still uses it, so something is missing there.');
    await press('Ask to take it out');
    expect(asks.brief()).toBe('Take pictures/sleeping-fox.jpg out. The file is gone.');
  });

  it('puts a changed picture in the place of the one before, and remembers what was said about that', async () => {
    const mine = { path: 'photo.jpg', description: 'Our dog', digitalSourceType: 'digitalCapture' };
    const start = files(photo);
    start.files[0] = {
      path: 'ayr.json',
      text: JSON.stringify({ entry: 'index.html', files: [mine] }),
    };
    const picture = { shape: null, clear: false, like: [], change: 'photo.jpg', styles: false };
    const { press, said, read } = await render(
      [drawnAsk({ picture, made: [testMade({ sha256: second, before: own })] })],
      start
    );
    await press('Use it instead');
    expect(said('photo.jpg')).toMatchObject({
      digitalSourceType: 'compositeWithTrainedAlgorithmicMedia',
    });
    read.mockRejectedValueOnce(new HttpErrorResponse({ status: 404 }));
    await press('Undo');
    expect(said('photo.jpg')).not.toEqual(mine);
    expect(document.querySelector('[role="alert"]')!.textContent).toContain('gone by now');
    await press('Undo');
    expect(read).toHaveBeenLastCalledWith(own);
    expect(said('photo.jpg')).toEqual(mine);
  });

  it('gives back what was said about a picture in another browser too', async () => {
    const mine = { path: 'photo.jpg', description: 'Our dog' };
    const list = {
      entry: 'index.html',
      cover: { file: 'photo.jpg', alt: 'The dog' },
      files: [mine],
    };
    const start = files(photo);
    start.files[0] = { path: 'ayr.json', text: JSON.stringify(list) };
    const picture = { shape: null, clear: false, like: [], change: 'photo.jpg', styles: false };
    const made = testMade({ sha256: second, before: own, was: { file: mine, alt: 'The dog' } });
    const { press, session } = await render([drawnAsk({ picture, made: [made] })], start);
    await press('Use it instead');
    localStorage.clear();
    expect(session.list()).not.toEqual(list);
    await press('Undo');
    expect(session.list()).toEqual(list);
  });

  it('says when nobody used it for too long, and asks for another one like it', async () => {
    const ask = drawnAsk({ brief: 'A fox.', made: [testMade({ sha256: first })] });
    const last = drawnAsk({ id: 'a2', made: [testMade({ sha256: second })] });
    const { press, read, button, asks, text } = await render([ask, last]);
    expect(read).toHaveBeenCalledTimes(1);
    read.mockRejectedValue(new HttpErrorResponse({ status: 404 }));
    await press('Show it');
    expect(text()).toContain('Nobody used it within a week, so it is gone.');
    const all = [...document.querySelectorAll('button')].filter((one) =>
      one.textContent.includes('Use this picture')
    );
    expect(all).toHaveLength(1);
    expect(button('Show it')).toBeUndefined();
    [...document.querySelectorAll('button')]
      .filter((one) => one.textContent.includes('Ask for another one'))[1]
      .click();
    expect([asks.mode(), asks.picture().brief]).toEqual(['picture', 'A fox.']);
  });
});
