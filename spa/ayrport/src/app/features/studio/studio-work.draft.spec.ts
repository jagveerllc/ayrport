import type { HttpRequest } from '@angular/common/http';
import { HttpClient } from '@angular/common/http';
import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { UPLOAD_HTTP } from '@jagveerllc/platform/http';
import { MyProfile } from '@jagveerllc/platform/profiles';
import { StubAuthProvider, provideStubAuth, provideTestApi } from '@jagveerllc/platform/testing';
import { provideTestInstance } from '@/core/instance.testing';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { provideTestWorkspaces, testWorkspace } from '@/core/workspaces/workspace.testing';
import { parseList, printList } from '../artifact/contents';
import { Packer } from '../artifact/packer';
import type { Checked } from '../artifact/packing';
import type { Ask } from '../artifact/asks';
import { readyAsk, testAsk, testPrices } from '../artifact/asks.testing';
import { type ArtifactProject, CONTENTS, putFile, textOf } from '../artifact/project';
import { blankProject } from '../artifact/starter';
import type { WorkRelease } from './studio-work';
import { StudioWorkPage } from './studio-work.page';

const base = '/api/workspaces/ws_1/works/g-1';
const uploads = '/api/workspaces/ws_1/uploads';
const work = {
  id: 'g-1',
  stateToken: 'one',
  workspaceId: 'ws_1',
  slug: 'waves',
  title: 'Waves',
  description: '',
  audience: 'Private',
  isPublished: false,
  hasVersion: false,
  isHidden: false,
  fileId: null as string | null,
  content: { audience: 'unknown', notes: [] as string[] },
  activeReleaseId: null as string | null,
  labels: {},
};
const release = (given: Partial<WorkRelease> = {}): WorkRelease => ({
  id: 'rel-1',
  createdAt: '2026-11-01T00:00:00Z',
  version: '1.0.0',
  title: 'Waves',
  description: '',
  changes: null,
  content: { audience: 'everyone', notes: [] },
  fingerprint: 'f'.repeat(64),
  sha256: 'a'.repeat(64),
  bytes: 4096,
  packageBytes: 2048,
  ...given,
});
const list = (project: ArtifactProject) => parseList(textOf(project, CONTENTS)!)!;

type Answer = object | null | Blob | { refused: number; code: string; detail?: string };

/** The page of a title with a draft, on a server that keeps what it is sent. */
async function open(given: {
  work?: Partial<typeof work>;
  draft?: ArtifactProject | null;
  releases?: WorkRelease[];
  ai?: boolean;
  answers?: Record<string, (request: HttpRequest<unknown>) => Answer>;
}) {
  const server = {
    work: { ...work, ...given.work },
    draft: given.draft === undefined ? blankProject('Waves', 'Ada') : given.draft,
    releases: given.releases ?? [],
    revision: 1,
    saved: [] as ArtifactProject[],
  };
  const routes: Record<string, (request: HttpRequest<unknown>) => Answer> = {
    [`GET ${base}`]: () => server.work,
    [`GET ${base}/releases`]: () => server.releases,
    [`GET ${base}/draft`]: () =>
      server.draft && {
        content: server.draft,
        releaseId: null,
        revision: `r${server.revision}`,
        updatedAt: '2026-11-01T00:00:00Z',
      },
    [`PUT ${base}/draft`]: ({ body }) => {
      server.draft = (body as { content: ArtifactProject }).content;
      server.saved.push(server.draft);
      return { revision: `r${++server.revision}` };
    },
    [`GET ${base}/media`]: () => ({ items: [] }),
    [`GET ${base}/retention`]: () => ({ builds: null, releases: [] }),
    [`POST ${base}/builds`]: () => ({
      refused: 400,
      code: 'draft-not-playable',
      detail: 'No page.',
    }),
    ...given.answers,
  };
  const asked: HttpRequest<unknown>[] = [];
  /** What the packer says about the files. The packer itself has its own tests (packing.spec.ts). */
  const packer = {
    checked: { ok: true, problems: [], fingerprint: 'new', sourceFiles: 0, leftOut: [] } as Checked,
    run: vi.fn(async (job: string, ..._given: unknown[]) => ({
      ...packer.checked,
      ...(job === 'packFiles' && { file: new Blob(['ayr']) }),
    })),
  };
  TestBed.configureTestingModule({
    imports: [StudioWorkPage],
    providers: [
      provideRouter([]),
      provideTestApi({ workspaces: () => TestBed.inject(WorkspaceService) }),
      provideTestInstance({
        artifactStudioEnabled: true,
        aiModels: given.ai
          ? [{ id: 'plain', name: 'Plain', usageMultiplier: 1, default: true }]
          : undefined,
      }),
      provideStubAuth(new StubAuthProvider().signIn()),
      provideTestWorkspaces([testWorkspace({ id: 'ws_1', role: 'Admin' })]),
      { provide: UPLOAD_HTTP, useExisting: HttpClient },
      { provide: MyProfile, useValue: { profile: () => null } },
      { provide: Packer, useValue: packer },
      {
        provide: ActivatedRoute,
        useValue: {
          snapshot: {
            paramMap: convertToParamMap({ workId: 'g-1' }),
            fragment: null,
            queryParamMap: convertToParamMap({}),
          },
        },
      },
    ],
  });
  const fixture = TestBed.createComponent(StudioWorkPage);
  const page = fixture.nativeElement as HTMLElement;
  const http = TestBed.inject(HttpTestingController);
  /** Answers until nothing is asked and this is so. */
  const until = async (what: () => unknown) => {
    await vi.waitFor(
      () => {
        fixture.detectChanges();
        for (const { request, ...call } of http
          .match(() => true)
          .map((c) => ({
            request: c.request,
            flush: c.flush.bind(c),
            cancelled: c.cancelled,
          }))) {
          if (call.cancelled) continue;
          asked.push(request);
          const route = routes[`${request.method} ${request.url}`];
          const answer = route?.(request) ?? null;
          const refused = answer && 'refused' in answer && (answer.refused as number);
          if (refused) call.flush(answer, { status: refused, statusText: 'Refused' });
          else
            call.flush(answer as never, {
              headers: { 'X-Ayrport-Release-Revision': String(server.releases.length) },
            });
        }
        fixture.detectChanges();
        expect(what()).toBeTruthy();
      },
      { timeout: 5000, interval: 10 }
    );
  };
  const find = (query: string) => page.querySelector<HTMLElement>(query);
  const button = (name: string, inside = '') =>
    [...page.querySelectorAll<HTMLButtonElement>(`${inside} button`)].find(
      (one) => one.textContent.replace(/\s+/g, ' ').trim() === name
    );
  const type = (query: string, value: string) => {
    const field = page.querySelector<HTMLInputElement>(query)!;
    field.value = value;
    field.dispatchEvent(new Event('input'));
    fixture.detectChanges();
  };
  const shown = () => find('[role="tabpanel"]:not([hidden])')?.id;
  await until(() => shown());
  return { fixture, page, server, packer, asked, until, find, button, type, shown };
}

const versionCard = '[data-testid="new-version"]';

describe('The workspace of a title', () => {
  afterEach(() => {
    sessionStorage.clear();
    localStorage.clear();
  });

  it('goes from an empty page to published without leaving it', async () => {
    const draft = blankProject('Waves', 'Ada');
    const { server, asked, until, find, button, type, shown } = await open({
      draft,
      work: { audience: 'Public' },
      answers: {
        [`POST ${uploads}`]: () => ({ id: 'up-1', status: 'Pending' }),
        [`GET ${uploads}/up-1`]: () => {
          server.releases = [release({ fingerprint: 'new' })];
          server.work = { ...server.work, hasVersion: true };
          return { id: 'up-1', status: 'Ready', workId: 'g-1', releaseId: 'rel-1' };
        },
        [`PUT ${base}/active-release`]: () =>
          (server.work = { ...server.work, activeReleaseId: 'rel-1', stateToken: 'two' }),
        [`PUT ${base}/publication`]: () =>
          (server.work = { ...server.work, isPublished: true, stateToken: 'three' }),
      },
    });
    expect(shown()).toBe('make');
    expect(find('textarea[aria-label="Edit index.html"]')).not.toBeNull();
    await until(() => find('[data-testid="draft-preview"]')?.textContent.includes('No page.'));

    find('#check-tab')!.click();
    await until(() =>
      find('[data-testid="draft-check"]')?.textContent.includes('Ready to publish')
    );
    button('Go to Publish')!.click();
    await until(() => shown() === 'publish' && find('#listing'));
    // Before its first version there is one way to publish it.
    expect(find('#publication')!.hidden).toBe(true);
    type('#listing textarea', 'The sea at night.');
    expect(button('Publish', versionCard)!.disabled).toBe(true);
    const audience = () => find('[data-testid="ask-audience"]');
    expect(audience()!.textContent).toContain('once you have said this');
    const [everyone, mature] = audience()!.querySelectorAll('input');
    mature.focus();
    mature.click();
    await until(() => audience()?.textContent.includes('Before it starts'));
    // The question stays with the focus in it, so that the answer can be changed.
    expect(document.activeElement).toBe(mature);
    everyone.click();
    await until(() => button('Publish', versionCard)?.disabled === false);
    expect(everyone.checked).toBe(true);
    button('Publish', versionCard)!.focus();
    button('Publish', versionCard)!.click();
    await until(() => find('[data-testid="live-for"]'));

    const said = list(server.saved.at(-1)!);
    expect(said).toMatchObject({
      description: 'The sea at night.',
      content: { audience: 'everyone', notes: [] },
      version: '1.0.0',
    });
    const sent = asked.find(({ url }) => url === uploads)!;
    // The version is made of exactly the draft that was saved.
    expect(sent.params.get('work')).toBe('g-1');
    expect(sent.params.get('draft')).toBe(`r${server.revision}`);
    await until(() => find(versionCard)?.textContent.includes('Your draft is version 1.0.0'));
    await until(() => document.activeElement === find(versionCard));
    // It waits for the draft to be saved and for the server's check.
  }, 20_000);

  it('says what keeps it from being a version, and leads to where it is put right', async () => {
    const { packer, until, find, button, shown } = await open({});
    packer.checked = {
      ...packer.checked,
      ok: false,
      problems: [
        { level: 'error', rule: 'LIST-2', message: '"description" is missing.', entry: CONTENTS },
        {
          level: 'error',
          rule: 'X',
          message: 'It names a file that isn’t there.',
          entry: 'main.js',
        },
      ],
    };
    find('#publish-tab')!.click();
    await until(() => find('[data-testid="version-state"]')?.textContent.includes('2 things'));
    expect(button('Save as a version')!.disabled).toBe(true);
    button('See what')!.click();
    await until(() => find('[data-testid="draft-check"]')?.textContent.includes('2 things to fix'));
    button('Open the file main.js: It names a file that isn’t there.')!.click();
    await until(() => shown() === 'make');
    await until(() => find('textarea[aria-label="Edit main.js"]'));
  });

  it('gives the next version the next number, and refuses one that is taken', async () => {
    const { until, find, type, button } = await open({
      work: { hasVersion: true },
      releases: [release()],
    });
    find('#publish-tab')!.click();
    await until(() => button('Save as a version')?.disabled === false);
    const number = `${versionCard} input`;
    expect(find(number)).toHaveProperty('value', '1.0.1');
    type(number, '1.0.0');
    expect(find(versionCard)!.textContent).toContain(
      'There is a version with this number already.'
    );
    expect(button('Save as a version')!.disabled).toBe(true);
    type(number, '2');
    expect(find(versionCard)!.textContent).toContain('Write it like 1.2.0.');
  });

  it('opens the files of a version when there is no draft', async () => {
    const opened = blankProject('Tides', 'Ada');
    const { packer, server, until, find, button } = await open({
      draft: null,
      work: { hasVersion: true, fileId: 'a0e5f4c2-0000-4000-8000-000000000001' },
      releases: [release()],
      answers: {
        [`POST ${base}/releases/rel-1/downloads`]: () => ({ address: '/file/rel-1' }),
        ['GET /file/rel-1']: () => new Blob(['ayr']),
      },
    });
    find('#make-tab')!.click();
    await until(() => button('Open version 1.0.0'));
    packer.run.mockResolvedValueOnce({
      project: opened,
      attachments: new Map(),
      leftOut: [],
    } as never);
    button('Open version 1.0.0')!.click();
    await until(() => server.saved.length);
    // It stays the same title: the ID is that of its versions.
    expect(list(server.saved[0])['id']).toBe('a0e5f4c2-0000-4000-8000-000000000001');
    await until(() => find('h1')?.textContent === 'Tides');
  });

  it('goes from a plan to a first version that plays, and out of it again', async () => {
    const contents = blankProject('Waves', 'Ada').files.filter(({ path }) => path === CONTENTS);
    const plan = { path: 'source/plan.md', text: 'Waves that one can count.\n' };
    const change = { path: 'index.html', before: null, after: '<p>Waves</p>\n' };
    let asks: Ask[] = [];
    const one = () => ({ ask: asks[0], costUsd: 0.09, changes: [change] });
    const { server, asked, until, find, button } = await open({
      ai: true,
      draft: { files: [...contents, plan] },
      answers: {
        [`GET ${base}/draft/asks`]: () => ({
          enabled: true,
          plays: true,
          plan: testPrices(0.001),
          make: testPrices(0.08),
          change: testPrices(0.02),
          asks: asks.map((ask) => ({ ask, costUsd: 0.09 })),
        }),
        [`POST ${base}/draft/asks`]: () => {
          const made = { id: 'a1', kind: 'Make' as const, brief: '' };
          asks = [readyAsk({ ...made, files: [{ path: 'index.html', added: 1, removed: 0 }] })];
          return testAsk(made);
        },
        [`GET ${base}/draft/asks/a1`]: one,
        [`PUT ${base}/draft/asks/a1/outcome`]: ({ body }) => {
          asks = [{ ...asks[0], outcome: (body as { outcome: 'Kept' }).outcome }];
          return null;
        },
      },
    });
    // There is nothing to play yet, so its place has the plan.
    await until(() => button('Make it, about 8¢'));
    expect(find('[data-testid="draft-preview"]')).toBeNull();
    button('Make it, about 8¢')!.click();
    await until(() => find('[data-testid="ask-step"]'));
    await until(() => button('Undo: the first version'));
    expect(textOf(server.draft!, 'index.html')).toBe(change.after);
    expect(find('[data-testid="draft-preview"]')).not.toBeNull();
    // The server heard that it is in the draft only once it was saved there.
    const order = asked.map(({ method, url }) => `${method} ${url}`);
    expect(order.indexOf(`PUT ${base}/draft`)).toBeLessThan(
      order.indexOf(`PUT ${base}/draft/asks/a1/outcome`)
    );
    button('Undo: the first version')!.click();
    await until(() => button('Bring it back: the first version'));
    expect(server.draft!.files.map(({ path }) => path)).toEqual([CONTENTS, plan.path]);
    await until(() => find('[data-testid="plan"]'));
  });

  it('keeps both when somebody else saved a newer draft', async () => {
    const theirs = putFile(blankProject('Waves', 'Ada'), { path: 'theirs.js', text: '1' });
    let conflict = true;
    const { server, until, find, button, type, page } = await open({
      answers: {
        [`PUT ${base}/draft`]: ({ body }) => {
          if (conflict) return { refused: 409, code: 'draft-conflict' };
          server.saved.push((body as { content: ArtifactProject }).content);
          return { revision: 'mine' };
        },
      },
    });
    type('textarea[aria-label="Edit index.html"]', '<h1>Mine</h1>');
    server.draft = theirs;
    server.revision = 7;
    await until(() => find('[data-testid="draft-conflict"]'));
    button('Compare')!.click();
    await until(() => find('[data-testid="draft-conflict"]')?.textContent.includes('Not alike'));
    expect(find('[data-testid="draft-conflict"]')!.textContent).toContain('theirs.js');
    expect(page.querySelector<HTMLTextAreaElement>('textarea.code')!.value).toBe('<h1>Mine</h1>');
    conflict = false;
    button('Keep mine for everybody')!.click();
    await until(() => server.saved.length);
    expect(textOf(server.saved[0], 'index.html')).toBe('<h1>Mine</h1>');
  });

  it('gives a file an ID of its own when another title has it', async () => {
    const id = 'a0e5f4c2-0000-4000-8000-000000000002';
    const draft = blankProject('Waves', 'Ada');
    const own = putFile(draft, { path: CONTENTS, text: printList({ ...list(draft), id }) });
    const { until, find, button, server } = await open({
      draft: own,
      answers: {
        [`POST ${uploads}`]: () => ({ id: 'up-1', status: 'Pending' }),
        [`GET ${uploads}/up-1`]: () => ({
          id: 'up-1',
          status: 'Failed',
          workId: null,
          releaseId: null,
          errorCode: 'package-other-work',
          detail: 'Another title has this file’s ID.',
        }),
        ['GET /api/workspaces/ws_1/works']: ({ params }) => ({
          items: params.get('q') === id ? [{ id: 'g-2', title: 'Waves, the first' }] : [],
        }),
      },
    });
    find('#publish-tab')!.click();
    await until(() => button('Save as a version')?.disabled === false);
    button('Save as a version')!.click();
    await until(() => button('It is a work of its own'));
    expect(find('[data-testid="draft-problem"]')).toBeNull();
    expect(find('[data-testid="new-version"] [role="alert"]')!.textContent).toContain(
      '“Waves, the first” has this file’s ID'
    );
    expect(find('[data-testid="new-version"] a')!.getAttribute('href')).toBe('/w/arcade/works/g-2');
    button('It is a work of its own')!.click();
    await until(() => server.saved.some((saved) => list(saved)['id'] !== id));
  });

  it('waits for its maker when the work stopped the page the last time', async () => {
    localStorage.setItem('ayrport.preview.g-1', 'plays');
    let starts = 0;
    const { until, find, button } = await open({
      answers: {
        [`POST ${base}/builds`]: () => {
          starts++;
          return { refused: 400, code: 'draft-not-playable', detail: 'No page.' };
        },
      },
    });
    const preview = () => find('[data-testid="draft-preview"]')?.textContent;
    await until(() => preview()?.includes('never ends'));
    expect(starts).toBe(0);
    button('Start it')!.click();
    await until(() => preview()?.includes('No page.'));
    expect(starts).toBe(1);
  });

  it('asks only once whether something is a secret', async () => {
    const problem = { level: 'error', rule: 'SEC-23', message: 'It has a password.' } as const;
    const { until, find, button, packer } = await open({});
    packer.checked = {
      ...packer.checked,
      ok: false,
      problems: [{ ...problem, allow: 'password:1a2b' }],
    };
    find('#check-tab')!.click();
    await until(() => button('It’s no secret'));
    button('It’s no secret')!.click();
    const asked = { allow: ['password:1a2b'] };
    await until(() => packer.run.mock.lastCall?.[2]);
    await vi.waitFor(() => expect(packer.run.mock.lastCall![2]).toMatchObject(asked));
    expect(localStorage.getItem('ayrport.no-secrets.g-1')).toBe('password:1a2b');
  });

  it('takes hidden details out of files when their maker asks for it', async () => {
    const drawing = (name: string) => ({ path: name, text: `<svg>${name} by Jane</svg>` });
    const blank = blankProject('Waves', 'Ada');
    const { until, find, button, packer, server } = await open({
      draft: { files: [...blank.files, drawing('a.svg'), drawing('b.svg')] },
    });
    const told = (entry: string): Checked['problems'][number] => ({
      level: 'warning',
      rule: 'SEC-23',
      message: 'Hidden in it: a name.',
      entry,
      hidden: ['name'],
      removable: true,
    });
    packer.checked = { ...packer.checked, problems: [told('a.svg'), told('b.svg')] };
    packer.run.mockImplementation(async (job, files) => {
      if (job !== 'cleanFiles') return packer.checked;
      const names = (files as { name: string }[]).map(({ name }) => name);
      const { problems } = packer.checked;
      packer.checked = {
        ...packer.checked,
        problems: problems.filter(({ entry }) => !names.includes(entry!)),
      };
      const project = { files: names.map((path) => ({ path, text: '<svg></svg>' })) };
      return { project, attachments: new Map() } as never;
    });
    find('#check-tab')!.click();
    await until(() => button('Take hidden details out of all 2 files'));
    // It is worth a look, and stops nobody.
    expect(find('[data-testid="draft-check"]')!.textContent).toContain('Ready to publish');
    const one = button('Take it out of a.svg')!;
    one.focus();
    one.click();
    await until(() => find('[role="status"]') && button('Take it out of b.svg'));
    await until(() => !button('Take it out of a.svg'));
    await until(() => document.activeElement === find('[data-testid="draft-check"]'));
    expect(button('Take hidden details out of all 2 files')).toBeUndefined();
    await until(() => server.saved.length);
    const texts = server.saved.at(-1)!.files.slice(-2);
    expect(texts).toEqual([{ path: 'a.svg', text: '<svg></svg>' }, drawing('b.svg')]);
  });
});
