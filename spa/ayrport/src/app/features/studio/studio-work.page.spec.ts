import { Location } from '@angular/common';
import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { AuthService } from '@jagveerllc/platform/auth';
import { provideStubAuth, StubAuthProvider, provideTestApi } from '@jagveerllc/platform/testing';
import { provideTestInstance, testLabels } from '@/core/instance.testing';
import type { TitleLabels } from '@/core/labels';
import { provideTestWorkspaces, testWorkspace } from '@/core/workspaces/workspace.testing';
import { ToastService, UnsavedChanges } from '@jagveerllc/platform/ui';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import type { WorkRetention } from './studio-work';
import { StudioWorkPage } from './studio-work.page';
import { StudioMediaEditorComponent } from './studio-media-editor';
import type { WorkPlayStats } from './play-stats';

const unsaved = () => TestBed.inject(UnsavedChanges).any();
/** The button at the bottom of the page. It is only there while something isn't saved. */
const saveButton = (page: HTMLElement) =>
  page.querySelector<HTMLButtonElement>('[data-testid="save-bar"] button[type="submit"]')!;

const base = '/api/workspaces/ws_1/works/g-1';
const work = {
  id: 'g-1',
  stateToken: 'original',
  workspaceId: 'ws_1',
  slug: 'space-rocks',
  title: 'Space Rocks',
  description: 'Mind the rocks.',
  audience: 'Public',
  isPublished: true,
  hasValidatedRelease: true,
  isHidden: false,
  metadataRevision: 2,
  liveMetadataRevision: 2,
  activeReleaseId: 'rel-1' as string | null,
  labels: { genre: 'arcade' } as TitleLabels | undefined,
};

describe('StudioWorkPage', () => {
  afterEach(() => {
    vi.useRealTimers();
    sessionStorage.clear();
    const http = TestBed.inject(HttpTestingController);
    // Every release reload also rereads the retention notice; tests about other things leave it empty.
    for (const request of http.match(`${base}/retention`)) request.flush(noRetention);
    // The plays card has its own tests (studio-plays.spec.ts).
    for (const request of http.match((r) => r.url === `${base}/stats`)) request.flush(noPlays);
    // So does the boards card (studio-boards.spec.ts).
    for (const request of http.match((r) => r.url === `${base}/boards`)) request.flush([]);
    // And the achievements card (studio-achievements.spec.ts).
    for (const request of http.match((r) => r.url === `${base}/achievements`))
      request.flush({ achievements: [] });
    http.verify();
  });

  const noRetention: WorkRetention = { builds: null, releases: [] };
  const noPlays: WorkPlayStats = {
    days: 30,
    daily: [],
    plays: 0,
    signedInPlays: 0,
    players: 0,
    allTimePlays: 0,
    returningPlayers: 0,
    loadTime: null,
    playTime: null,
    sources: [],
    devices: [],
    releases: [],
    errors: [],
  };

  /** The releases are read once the title was read again, a few steps after that answer. */
  const releasesRead = (http: HttpTestingController) =>
    vi.waitFor(() => http.expectOne(`${base}/releases`));
  /** Publishing comes after everything that has to be saved first. */
  const publication = (http: HttpTestingController) =>
    vi.waitFor(() => http.expectOne({ method: 'PUT', url: `${base}/publication` }));

  async function render(
    publishing = true,
    loaded: typeof work = work,
    releases: unknown[] = [],
    retention?: WorkRetention,
    role: 'Owner' | 'Admin' | 'Member' = 'Owner',
    canPublish = true,
    deepLink?: { fragment: string; release?: string },
    artifactStudioEnabled = false
  ) {
    TestBed.configureTestingModule({
      imports: [StudioWorkPage],
      providers: [
        provideRouter([]),
        provideTestApi({ workspaces: () => TestBed.inject(WorkspaceService) }),
        provideTestInstance({
          artifactStudioEnabled,
          labels: testLabels,
          catalog: publishing ? {} : { publishable: false },
        }),
        provideStubAuth(new StubAuthProvider().signIn()),
        provideTestWorkspaces([testWorkspace({ id: 'ws_1', role, canPublish })]),
        {
          provide: ActivatedRoute,
          useValue: {
            snapshot: {
              paramMap: convertToParamMap({ workId: 'g-1' }),
              fragment: deepLink?.fragment,
              queryParamMap: convertToParamMap({ release: deepLink?.release }),
            },
          },
        },
      ],
    });
    const fixture = TestBed.createComponent(StudioWorkPage);
    fixture.detectChanges();
    // What it is isn't known yet.
    expect((fixture.nativeElement as HTMLElement).textContent).not.toMatch(/game|story|poem/i);
    const http = TestBed.inject(HttpTestingController);
    http.expectOne(base).flush(loaded);
    await fixture.whenStable();
    fixture.detectChanges();
    http.expectOne(`${base}/releases`).flush(releases);
    http.expectOne(`${base}/media`).flush({ items: [], limits: undefined });
    await fixture.whenStable();
    fixture.detectChanges();
    if (retention) {
      http.expectOne(`${base}/retention`).flush(retention);
      await fixture.whenStable();
      fixture.detectChanges();
    }
    return { fixture, http };
  }

  it('keeps remix restrictions visible even when new copies and game projects are paused', async () => {
    const copy = { ...work, remixCredit: 'Harbor Press' };
    const { fixture } = await render(true, copy, [
      { id: work.activeReleaseId, createdAt: '2026-01-02T00:00:00Z' },
    ]);
    const page = fixture.nativeElement as HTMLElement;
    expect(page.textContent).toContain('Harbor Press');
    expect(
      page.querySelector('app-studio-build-upload, [data-testid="download-release"]')
    ).toBeNull();
    expect(page.querySelector('#support-url, app-studio-price, app-studio-remix')).toBeNull();
  });

  it('keeps sales controls private to the owner even when an editor can publish', async () => {
    const enabled = { ...work, creatorSales: true };
    const { fixture, http } = await render(true, enabled, [], undefined, 'Admin');
    http.expectNone('/api/works/g-1/listing');
    expect(fixture.nativeElement.querySelector('app-studio-sale, [name="price-kind"]')).toBeNull();
  });

  it('asks for the previews only once somebody opens them, and again for another version', async () => {
    const { fixture, http } = await render();
    const page = fixture.nativeElement as HTMLElement;
    http.expectNone(`${base}/previews`);
    page.querySelector<HTMLButtonElement>('#previews-tab')!.click();
    fixture.detectChanges();
    http.expectOne(`${base}/previews`).flush({
      items: [
        {
          preview: 'orbit',
          mode: 'challenge',
          title: 'Orbit',
          objective: 'Fly around it',
          seconds: 20,
          shown: true,
        },
      ],
    });
    fixture.detectChanges();
    expect(page.querySelector('app-studio-previews li')!.textContent).toContain('Fly around it');
    expect(page.querySelector('app-studio-previews a')!.getAttribute('href')).toBe(
      '/explore?work=g-1&preview=orbit'
    );
  });

  it('lets people download it without losing what is typed beside it', async () => {
    const { fixture, http } = await render();
    const page = fixture.nativeElement as HTMLElement;
    const title = page.querySelector<HTMLInputElement>('#title')!;
    title.value = 'Not saved yet';
    title.dispatchEvent(new Event('input'));
    page.querySelector<HTMLInputElement>('[data-testid="studio-download"] input')!.click();
    http
      .expectOne({ method: 'PUT', url: base })
      .flush({ ...work, stateToken: 'after-download', download: true });
    await fixture.whenStable();
    fixture.detectChanges();
    expect(title.value).toBe('Not saved yet');
    expect(page.textContent).not.toContain('Your edits are still here');
    saveButton(page).click();
    const save = http.expectOne({ method: 'PUT', url: base });
    expect(save.request.body).toMatchObject({
      stateToken: 'after-download',
      title: 'Not saved yet',
    });
    save.flush({ ...work, stateToken: 'after-save', title: 'Not saved yet', download: true });
    await fixture.whenStable();
  });

  it('clears a draft on sign-out even when another account might edit the same game', async () => {
    const { fixture } = await render();
    const page = fixture.nativeElement as HTMLElement;
    const title = page.querySelector<HTMLInputElement>('#title')!;
    title.value = 'My private draft';
    title.dispatchEvent(new Event('input'));
    expect(unsaved()).toBe(true);
    vi.spyOn(TestBed.inject(UnsavedChanges), 'confirmLeave').mockResolvedValue(true);
    await TestBed.inject(AuthService).logout();
    fixture.detectChanges();
    expect(page.querySelector('#title')).toBeNull();
    expect(page.textContent).toContain('Your access changed');
    expect(unsaved()).toBe(false);
  });

  it('does not let a status refresh advance the version under an edited form', async () => {
    const { fixture, http } = await render();
    const page = fixture.nativeElement as HTMLElement;
    const title = page.querySelector<HTMLInputElement>('#title')!;
    title.value = 'My title';
    title.dispatchEvent(new Event('input'));
    const button = (name: string) =>
      [...page.querySelectorAll('button')].find((b) => b.textContent.trim() === name)!;
    button('Refresh').click();
    http
      .expectOne(base)
      .flush({ ...work, audience: 'Team', stateToken: 'latest', title: 'Their title' });
    await fixture.whenStable();
    (await releasesRead(http)).flush([]);
    await fixture.whenStable();
    fixture.detectChanges();
    expect(saveButton(page).disabled).toBe(true);
    expect(title.value).toBe('My title');
    button('Discard my edits').click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(title.value).toBe('Their title');
    expect(page.querySelector<HTMLSelectElement>('#who')?.value).toBe('Team');
    expect(unsaved()).toBe(false);
    http.expectNone((request) => request.method === 'PUT');
  });

  it('ignores a delayed status read after saving newer details', async () => {
    const { fixture, http } = await render();
    const editor = fixture.debugElement.query(By.directive(StudioMediaEditorComponent))
      .componentInstance as StudioMediaEditorComponent;
    editor.changed.emit();
    const stale = http.expectOne(base);
    const page = fixture.nativeElement as HTMLElement;
    const title = page.querySelector<HTMLInputElement>('#title')!;
    title.value = 'Just saved';
    title.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    saveButton(page).click();
    http
      .expectOne({ method: 'PUT', url: base })
      .flush({ ...work, title: title.value, stateToken: 'saved' });
    await fixture.whenStable();
    stale.flush(work);
    await fixture.whenStable();
    fixture.detectChanges();
    expect(title.value).toBe('Just saved');
    expect(page.querySelector('h1')?.textContent).toBe('Just saved');
    expect(unsaved()).toBe(false);
  });

  it('loads access on Team to People refresh and rejects older status and share replies', async () => {
    const team = { ...work, audience: 'Team' };
    const { fixture, http } = await render(true, team);
    const page = fixture.nativeElement as HTMLElement;
    const editor = fixture.debugElement.query(By.directive(StudioMediaEditorComponent))
      .componentInstance as StudioMediaEditorComponent;
    const refresh = () => {
      editor.changed.emit();
      return http.expectOne(base);
    };
    const older = refresh();
    refresh().flush({ ...work, audience: 'People', stateToken: 'invited' });
    await fixture.whenStable();
    const obsoletePlayers = http.expectOne(base + '/people');
    const obsoleteLinks = http.expectOne(base + '/people/invitations');
    const obsoleteReleases = http.expectOne(base + '/releases');
    fixture.detectChanges();
    expect(page.textContent).toContain('Checking access');
    expect(page.textContent).not.toContain('Nobody added yet.');
    refresh().flush({ ...work, audience: 'People', stateToken: 'updated', title: 'Latest' });
    await fixture.whenStable();
    http
      .expectOne(base + '/people')
      .flush([{ id: 'new', email: 'new@example.com', expiresAt: null }]);
    http
      .expectOne(base + '/people/invitations')
      .flush([{ id: 'link', email: 'current@example.com' }]);
    (await releasesRead(http)).flush([]);
    older.flush(team);
    obsoletePlayers.flush([{ id: 'old', email: 'former@example.com', expiresAt: null }]);
    obsoleteLinks.flush([{ id: 'expired', email: 'expired@example.com' }]);
    obsoleteReleases.flush([
      { id: 'removed', version: 'Outdated release', sha256: 'a'.repeat(64) },
    ]);
    await fixture.whenStable();
    fixture.detectChanges();
    expect(page.querySelector('h1')?.textContent).toBe('Latest');
    expect(page.textContent).toContain('new@example.com');
    expect(page.textContent).toContain('current@example.com');
    expect(page.textContent).not.toContain('former@example.com');
    expect(page.textContent).not.toContain('expired@example.com');
    expect(page.textContent).not.toContain('Outdated release');
    refresh().flush(team);
    await fixture.whenStable();
    (await releasesRead(http)).flush([]);
    await fixture.whenStable();
    fixture.detectChanges();
    expect(page.querySelector('[data-testid="people"]')).toBeNull();
  });

  it.each([
    ['Copy link', true, '/artifacts/g-1'],
    ['Copy preview link', false, '/artifacts/g-1/open?preview=true'],
  ])('offers a selectable URL if "%s" can’t copy it', async (label, isPublished, suffix) => {
    const { fixture } = await render(
      true,
      { ...work, isPublished },
      [release('rel-1')],
      noRetention
    );
    const page = fixture.nativeElement as HTMLElement;
    const clipboard = Object.getOwnPropertyDescriptor(navigator, 'clipboard');
    Object.defineProperty(navigator, 'clipboard', { value: undefined, configurable: true });
    try {
      [...page.querySelectorAll('button')].find((b) => b.textContent.trim() === label)!.click();
      await fixture.whenStable();
      fixture.detectChanges();
      expect(page.querySelector<HTMLInputElement>('label input[readonly]')?.value).toBe(
        document.location.origin + suffix
      );
    } finally {
      if (clipboard) Object.defineProperty(navigator, 'clipboard', clipboard);
      else Reflect.deleteProperty(navigator, 'clipboard');
    }
  });

  it('copies code that shows a card of a public game on another site', async () => {
    const { fixture } = await render(true, { ...work, title: 'Rocks "&" roll' });
    const page = fixture.nativeElement as HTMLElement;
    const button = () =>
      [...page.querySelectorAll('button')].find((b) => b.textContent.trim() === 'Copy embed code');
    const writeText = vi.fn().mockResolvedValue(undefined);
    const clipboard = Object.getOwnPropertyDescriptor(navigator, 'clipboard');
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
    try {
      button()!.click();
      await fixture.whenStable();
      expect(writeText).toHaveBeenCalledWith(
        `<iframe src="${document.location.origin}/api/pages/titles/g-1/card" title="Rocks &quot;&amp;&quot; roll" ` +
          'width="560" height="200" loading="lazy" style="max-width:100%;border:0"></iframe>'
      );
    } finally {
      if (clipboard) Object.defineProperty(navigator, 'clipboard', clipboard);
      else Reflect.deleteProperty(navigator, 'clipboard');
    }
  });

  it('offers no embed code for what only some people can open', async () => {
    const { fixture } = await render(true, { ...work, audience: 'Team' });
    expect((fixture.nativeElement as HTMLElement).textContent).not.toContain('Copy embed code');
  });

  it('lets an editor unpublish even after losing publishing access', async () => {
    const { fixture, http } = await render(true, work, [], undefined, 'Owner', false);
    const element = fixture.nativeElement as HTMLElement;
    const button = [...element.querySelectorAll('button')].find((b) =>
      b.textContent.includes('Take artifact offline')
    )!;
    expect(button.disabled).toBe(false);
    const title = element.querySelector<HTMLInputElement>('#title')!;
    title.value = 'Unsaved';
    title.dispatchEvent(new Event('input'));
    button.click();
    const request = http.expectOne(`${base}/publication`);
    expect(request.request.body).toEqual({
      published: false,
      expected: {
        stateToken: 'original',
        revision: 2,
        liveRevision: 2,
        audience: 'Public',
        activeReleaseId: 'rel-1',
      },
    });
    request.flush({ ...work, isPublished: false });
    await fixture.whenStable();
    expect(title.value).toBe('Unsaved');
    expect(unsaved()).toBe(true);
  });

  const release = (id: string) => ({
    id,
    createdAt: '2026-11-01T00:00:00Z',
    sha256: 'a'.repeat(64),
  });

  it('publishes a validated public release directly and only on an explicit click', async () => {
    const { fixture, http } = await render(
      true,
      { ...work, isPublished: false },
      [release('rel-1')],
      noRetention
    );
    const page = fixture.nativeElement as HTMLElement;
    const publish = [...page.querySelectorAll('button')].find(
      (button) => button.textContent.trim() === 'Publish artifact'
    )!;
    expect(publish.disabled).toBe(false);
    expect(page.textContent).not.toContain('Copy link');
    expect(page.textContent).toContain('Copy preview link');
    http.expectNone((r) => r.method !== 'GET');
    publish.click();
    await fixture.whenStable();
    const request = await publication(http);
    expect(request.request.body).toEqual({
      published: true,
      expected: {
        stateToken: 'original',
        revision: 2,
        liveRevision: 2,
        audience: 'Public',
        activeReleaseId: 'rel-1',
      },
    });
    request.flush(work);
    await fixture.whenStable();
    fixture.detectChanges();
    expect(page.textContent).toContain('Take artifact offline');
  });

  it('lists what is left before publishing, and opens the tab where each step is done', async () => {
    const { fixture } = await render(
      true,
      {
        ...work,
        description: '',
        audience: 'Private',
        isPublished: false,
        hasValidatedRelease: false,
        activeReleaseId: null,
      },
      [],
      noRetention
    );
    const page = fixture.nativeElement as HTMLElement;
    const steps = [...page.querySelectorAll('[data-testid="publish-steps"] button')];
    const shown = () => page.querySelector('[role="tabpanel"]:not([hidden])')?.id;
    expect(steps.map((step) => step.textContent?.trim())).toEqual([
      'Upload your artifact',
      'Describe it',
      'Add artwork',
      'Set the price and who can open it , done',
    ]);
    expect(shown()).toBe('work');
    for (const [step, part] of [
      [3, 'audience'],
      [2, 'media'],
      [1, 'description'],
      [0, 'upload'],
    ] as const) {
      (steps[step] as HTMLButtonElement).click();
      await fixture.whenStable();
      expect(document.activeElement?.id).toBe(part);
      expect(shown()).toBe(part === 'upload' ? 'work' : 'details');
    }
    expect(page.querySelector('#statistics-tab')).toBeNull();
    expect(page.querySelector('#comments-tab')).toBeNull();
  });

  it('keeps the open tab in the address, and offers what to do next once live', async () => {
    const { fixture, http } = await render(true, work, [release('rel-1')], noRetention);
    const page = fixture.nativeElement as HTMLElement;
    const location = TestBed.inject(Location);
    http.expectNone(`${base}/stats`);
    expect(page.querySelector('[data-testid="publish-steps"]')).toBeNull();
    page.querySelector<HTMLButtonElement>('#statistics-tab')!.click();
    fixture.detectChanges();
    expect(http.match((request) => request.url === `${base}/stats`)).toHaveLength(1);
    expect(location.path(true)).toMatch(/#statistics$/);

    const next = [...page.querySelectorAll<HTMLButtonElement>('[data-testid="next-steps"] button')];
    next.find((step) => step.textContent.includes('scoreboards'))!.click();
    await fixture.whenStable();
    expect(document.activeElement?.id).toBe('scores');
    expect(page.querySelector('#scores-tab')?.getAttribute('aria-selected')).toBe('true');
  });

  it.each(['work-conflict', 'publication-conflict'])(
    'reviews the latest title before retrying publication after a %s',
    async (code) => {
      const draft = { ...work, isPublished: false };
      const { fixture, http } = await render(true, draft, [release('rel-1')], noRetention);
      const page = fixture.nativeElement as HTMLElement;
      const publish = [...page.querySelectorAll('button')].find(
        (b) => b.textContent.trim() === 'Publish artifact'
      )!;
      publish.click();
      await fixture.whenStable();
      (await publication(http)).flush({ code }, { status: 409, statusText: 'Conflict' });
      await fixture.whenStable();
      http.expectOne(base).flush({ ...draft, activeReleaseId: 'rel-2', stateToken: 'latest' });
      (await releasesRead(http)).flush([release('rel-2'), release('rel-1')]);
      await fixture.whenStable();
      fixture.detectChanges();
      expect(page.textContent).toContain('It changed meanwhile.');
      http.expectNone((r) => r.method === 'PUT');
      await vi.waitFor(() => expect(publish.disabled).toBe(false));
      publish.click();
      await fixture.whenStable();
      const choice = http.expectOne({ method: 'PUT', url: base + '/active-release' });
      expect(choice.request.body).toEqual({ releaseId: 'rel-1', stateToken: 'latest' });
      choice.flush(null);
      await fixture.whenStable();
      http.expectOne(base).flush({ ...draft, activeReleaseId: 'rel-1' });
      (await releasesRead(http)).flush([release('rel-2'), release('rel-1')]);
      await fixture.whenStable();
      (await publication(http)).flush(work);
    }
  );

  it('keeps the other editor’s live version when the reviewed version changed before activation', async () => {
    const versions = [release('rel-3'), release('rel-2'), release('rel-1')];
    const { fixture, http } = await render(true, work, versions);
    const page = fixture.nativeElement as HTMLElement;
    const success = vi.spyOn(TestBed.inject(ToastService), 'success');
    page.querySelector<HTMLButtonElement>('[data-testid="newer-version"] button')!.click();
    const request = http.expectOne({ method: 'PUT', url: base + '/active-release' });
    expect(request.request.body).toEqual({ releaseId: 'rel-3', stateToken: 'original' });
    request.flush({ code: 'work-conflict' }, { status: 409, statusText: 'Conflict' });
    await fixture.whenStable();
    http.expectOne(base).flush({ ...work, activeReleaseId: 'rel-2', stateToken: 'latest' });
    (await releasesRead(http)).flush(versions);
    await fixture.whenStable();
    fixture.detectChanges();
    expect(page.querySelector('app-studio-publication [role="alert"]')?.textContent).toContain(
      'It changed meanwhile.'
    );
    expect(
      page.querySelector('#releases input[value="rel-2"]')?.closest('label')?.textContent
    ).toContain('Live');
    expect(success).not.toHaveBeenCalled();
    http.expectNone((r) => r.method === 'PUT');
  });

  it('stops when another editor published the offline game before the selected version was activated', async () => {
    const versions = [release('rel-2'), release('rel-1')];
    const { fixture, http } = await render(true, { ...work, isPublished: false }, versions);
    const page = fixture.nativeElement as HTMLElement;
    page.querySelector<HTMLInputElement>('#releases input[value="rel-2"]')!.click();
    fixture.detectChanges();
    const publish = [...page.querySelectorAll('button')].find(
      (button) => button.textContent.trim() === 'Publish artifact'
    )!;
    publish.click();
    await fixture.whenStable();
    const request = http.expectOne({ method: 'PUT', url: base + '/active-release' });
    expect(request.request.body).toEqual({ releaseId: 'rel-2', stateToken: 'original' });
    request.flush({ code: 'work-conflict' }, { status: 409, statusText: 'Conflict' });
    await fixture.whenStable();
    http.expectOne(base).flush({ ...work, stateToken: 'live' });
    (await releasesRead(http)).flush(versions);
    await fixture.whenStable();
    fixture.detectChanges();
    expect(page.querySelector('app-studio-publication [role="alert"]')?.textContent).toContain(
      'It changed meanwhile.'
    );
    expect(page.textContent).toContain('This artifact is live');
    http.expectNone((r) => r.method === 'PUT');
  });

  it.each([
    ['active version', { activeReleaseId: 'rel-1' }],
    ['publication', { isPublished: true }],
    ['audience', { audience: 'Team' }],
    ['listing', { metadataRevision: 3, liveMetadataRevision: 3 }],
  ] as const)('stops if the %s changed between activation and publication', async (_, change) => {
    const draft = { ...work, isPublished: false };
    const versions = [release('rel-2'), release('rel-1')];
    const { fixture, http } = await render(true, draft, versions);
    const page = fixture.nativeElement as HTMLElement;
    page.querySelector<HTMLInputElement>('#releases input[value="rel-2"]')!.click();
    fixture.detectChanges();
    [...page.querySelectorAll('button')]
      .find((button) => button.textContent.trim() === 'Publish artifact')!
      .click();
    await fixture.whenStable();
    http.expectOne({ method: 'PUT', url: base + '/active-release' }).flush(null);
    await fixture.whenStable();
    http
      .expectOne(base)
      .flush({ ...draft, activeReleaseId: 'rel-2', stateToken: 'latest', ...change });
    (await releasesRead(http)).flush(versions);
    await fixture.whenStable();
    fixture.detectChanges();
    await vi.waitFor(() =>
      expect(page.querySelector('app-studio-publication [role="alert"]')?.textContent).toContain(
        'It changed meanwhile.'
      )
    );
    http.expectNone(base + '/publication');
  });

  it('requires a resolved release, and saves the details before it publishes', async () => {
    const { fixture, http } = await render(
      true,
      { ...work, isPublished: false },
      [release('rel-1'), release('rel-2')],
      noRetention,
      'Owner',
      true,
      { fragment: 'releases', release: 'missing' }
    );
    const page = fixture.nativeElement as HTMLElement;
    const publish = [...page.querySelectorAll('button')].find(
      (b) => b.textContent.trim() === 'Publish artifact'
    )!;
    expect(publish.disabled).toBe(true);
    expect(page.textContent).toContain('Choose the version you want to publish.');
    const radios = page.querySelectorAll<HTMLInputElement>('#releases input[type="radio"]');
    radios[0].click();
    fixture.detectChanges();
    expect(publish.disabled).toBe(false);
    const title = page.querySelector<HTMLInputElement>('#title')!;
    title.value = '';
    title.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(publish.disabled).toBe(true);
    expect(page.textContent).toContain('Enter a title.');
    title.value = 'Unsaved';
    title.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(publish.disabled).toBe(false);
    http.expectNone((r) => r.method === 'PUT');
    publish.click();
    await fixture.whenStable();
    const details = http.expectOne({ method: 'PUT', url: base });
    expect(details.request.body).toMatchObject({ title: 'Unsaved', audience: 'Public' });
    http.expectNone(base + '/publication');
    const saved = { ...work, isPublished: false, title: 'Unsaved', metadataRevision: 3 };
    details.flush(saved);
    await fixture.whenStable();
    const publishing = await publication(http);
    expect(publishing.request.body).toEqual({
      published: true,
      expected: {
        stateToken: 'original',
        revision: 3,
        liveRevision: 2,
        audience: 'Public',
        activeReleaseId: 'rel-1',
      },
    });
    publishing.flush({ ...saved, isPublished: true });
    await fixture.whenStable();
    fixture.detectChanges();
    expect(page.textContent).toContain('This artifact is live');
  });

  it('asks an owner for the price of a draft, and sends it for its review when it is published', async () => {
    const draft = { ...work, isPublished: false, audience: 'Private', creatorSales: true };
    const { fixture, http } = await render(true, draft, [release('rel-1')], noRetention);
    const page = fixture.nativeElement as HTMLElement;
    const listing = http.expectOne({ method: 'GET', url: '/api/works/g-1/listing' });
    const policy = {
      basisPoints: 1000,
      minimumCents: 100,
      maximumCents: 5000,
      payoutCents: 2500,
      holdDays: 14,
    };
    listing.flush({ policy, state: 'new', version: 'rel-1', seller: 'ready' });
    await fixture.whenStable();
    fixture.detectChanges();
    const publish = [...page.querySelectorAll('button')].find(
      (b) => b.textContent.trim() === 'Publish artifact'
    )!;
    expect(page.querySelector<HTMLSelectElement>('#who')!.value).toBe('Public');
    expect(publish.disabled).toBe(false);
    page.querySelectorAll<HTMLInputElement>('[name="price-kind"]')[1].click();
    fixture.detectChanges();
    expect(page.querySelector('#who')).toBeNull();
    expect(publish.disabled).toBe(true);
    const price = page.querySelector<HTMLInputElement>('[data-testid="price"]')!;
    price.value = '4.50';
    price.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(page.textContent).toContain('$4.50. Only people who buy it can open the full artifact.');
    expect(publish.disabled).toBe(false);
    publish.click();
    await fixture.whenStable();
    const details = http.expectOne({ method: 'PUT', url: base });
    expect(details.request.body).toMatchObject({ audience: 'Public', paid: true, price: 450 });
    const saved = { ...draft, audience: 'Public', paid: true, price: 450 };
    details.flush(saved);
    await fixture.whenStable();
    (await publication(http)).flush({ ...saved, isPublished: true });
    await fixture.whenStable();
    fixture.detectChanges();
    for (const request of http.match('/api/works/g-1/listing').filter((r) => !r.cancelled))
      request.flush({ policy, state: 'pending', version: 'rel-1', seller: 'ready' });
    await fixture.whenStable();
    fixture.detectChanges();
    expect(page.querySelector('app-studio-sale')?.textContent).toContain('In review');
  });

  it('says that a newer version waits, and publishes it in one step', async () => {
    const { fixture, http } = await render(
      true,
      work,
      [release('rel-2'), release('rel-1')],
      noRetention
    );
    const page = fixture.nativeElement as HTMLElement;
    const notice = () => page.querySelector('[data-testid="newer-version"]');
    expect(notice()!.textContent).toMatch(/is saved but not live\. Visitors still get/);
    notice()!.querySelector('button')!.click();
    const request = http.expectOne({ method: 'PUT', url: base + '/active-release' });
    expect(request.request.body).toEqual({ releaseId: 'rel-2', stateToken: 'original' });
    request.flush(null);
    await fixture.whenStable();
    http.expectOne(base).flush({ ...work, activeReleaseId: 'rel-2' });
    await fixture.whenStable();
    (await releasesRead(http)).flush([release('rel-2'), release('rel-1')]);
    await fixture.whenStable();
    fixture.detectChanges();
    expect(notice()).toBeNull();
    expect(page.querySelector('#releases')!.textContent).toMatch(/·\s+Live/);
  });

  it('activates a replacement without taking the published game offline', async () => {
    const { fixture, http } = await render(
      true,
      work,
      [release('rel-1'), release('rel-2')],
      noRetention,
      'Owner',
      true,
      { fragment: 'releases', release: 'rel-2' }
    );
    const page = fixture.nativeElement as HTMLElement;
    const activate = [...page.querySelectorAll('button')].find(
      (button) => button.textContent.trim() === 'Publish this version'
    )!;
    expect(activate.disabled).toBe(false);
    expect(page.textContent).toContain('Visitors still get the live version.');
    activate.click();
    const request = http.expectOne({ method: 'PUT', url: base + '/active-release' });
    expect(request.request.body).toEqual({ releaseId: 'rel-2', stateToken: 'original' });
    request.flush(null);
    await fixture.whenStable();
    http.expectOne(base).flush({ ...work, activeReleaseId: 'rel-2' });
    await fixture.whenStable();
    (await releasesRead(http)).flush([release('rel-2'), release('rel-1')]);
    await fixture.whenStable();
    fixture.detectChanges();
    expect(page.textContent).toContain('Take artifact offline');
  });

  it('stays as it is while a moderator hides it', async () => {
    const { fixture } = await render(
      true,
      { ...work, isPublished: true, isHidden: true },
      [release('rel-1'), release('rel-2')],
      noRetention,
      'Owner',
      true,
      { fragment: 'releases', release: 'rel-2' }
    );
    const page = fixture.nativeElement as HTMLElement;
    expect(page.querySelector('app-hidden-notice')?.textContent).toContain(
      'Nobody can open this artifact'
    );
    expect(page.querySelector('app-studio-publication')).toBeNull();
    expect(
      [...page.querySelectorAll('button')].find(
        (b) => b.textContent.trim() === 'Publish this version'
      )?.disabled
    ).toBe(true);
    expect(page.querySelector('app-studio-build-upload')).toBeNull();
    expect(page.querySelector('a[href*="preview"]')).toBeNull();
  });

  it('selects an existing linked release without activating it', async () => {
    const { fixture } = await render(
      true,
      work,
      [release('rel-1'), release('rel-2')],
      noRetention,
      'Owner',
      true,
      { fragment: 'releases', release: 'rel-2' }
    );
    const page = fixture.nativeElement as HTMLElement;
    expect(
      page.querySelector<HTMLInputElement>('#releases input[type="radio"]:checked')?.value
    ).toBe('rel-2');
    expect(document.activeElement?.id).toBe('releases');
  });

  it('does not preselect another release when the linked one is gone', async () => {
    const { fixture } = await render(true, work, [release('rel-1')], noRetention, 'Owner', true, {
      fragment: 'releases',
      release: 'unknown',
    });
    const page = fixture.nativeElement as HTMLElement;
    expect(page.querySelector('#releases input[type="radio"]:checked')).toBeNull();
    expect(page.textContent).toContain('The version that this link names isn’t there');
    page.querySelector<HTMLInputElement>('#releases input[type="radio"]')!.click();
    fixture.detectChanges();
    expect(page.textContent).not.toContain('The version that this link names isn’t there');
  });

  it('focuses the upload panel once the game loads', async () => {
    await render(true, work, [], noRetention, 'Owner', true, { fragment: 'upload' });
    expect(document.activeElement?.id).toBe('upload');
  });

  it('announces when the builds go, and when an inactive release does', async () => {
    const { fixture } = await render(true, work, [release('rel-1'), release('rel-0')], {
      builds: {
        reason: 'publishing-ended',
        since: '2026-11-01T00:00:00Z',
        removeAt: '2027-01-30T12:00:00Z',
      },
      releases: [
        {
          releaseId: 'rel-0',
          inactiveSince: '2026-11-01T00:00:00Z',
          removeAt: '2027-05-01T12:00:00Z',
        },
      ],
    });
    const element = fixture.nativeElement as HTMLElement;

    const notice = element.querySelector('[data-testid="retention-notice"]')!;
    expect(notice.textContent).toContain('publishing access has ended');
    expect(notice.querySelector('[data-testid="retention-date"]')!.textContent).toContain('2027');
    const removals = element.querySelectorAll('[data-testid="release-removal"]');
    expect(removals.length).toBe(1);
    expect(removals[0].textContent).toContain('2027');
  });

  it('announces nothing when nothing is scheduled', async () => {
    const { fixture } = await render(true, work, [release('rel-1')], noRetention);
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('[data-testid="retention-notice"]')).toBeNull();
    expect(element.querySelector('[data-testid="release-removal"]')).toBeNull();
  });

  it('says when the reason is that a moderator hid it', async () => {
    const { fixture } = await render(true, work, [release('rel-1')], {
      builds: {
        reason: 'hidden',
        since: '2026-11-01T00:00:00Z',
        removeAt: '2026-12-01T00:00:00Z',
      },
      releases: [],
    });
    expect(
      (fixture.nativeElement as HTMLElement).querySelector('[data-testid="retention-notice"]')!
        .textContent
    ).toContain('moderator');
  });

  it('names a release by its version and updates it in place once its details are saved', async () => {
    const { fixture, http } = await render(
      true,
      work,
      [{ ...release('rel-1'), version: '1.0' }],
      noRetention
    );
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('[data-testid="release-version"]')!.textContent?.trim()).toBe(
      '1.0'
    );

    element.querySelector<HTMLButtonElement>('[data-testid="edit-release-details"]')!.click();
    fixture.detectChanges();
    const version = element.querySelector<HTMLInputElement>('#release-version-rel-1')!;
    expect(unsaved()).toBe(false);
    version.value = '1.0.1';
    version.dispatchEvent(new Event('input'));
    expect(unsaved()).toBe(true);
    [...element.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Save')!.click();
    http.expectOne({ method: 'PATCH', url: `${base}/releases/rel-1` }).flush({
      ...release('rel-1'),
      version: '1.0.1',
      notes: 'Fixes.',
    });
    await fixture.whenStable();
    http.expectOne(base).flush({ ...work, stateToken: 'notes-updated' });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(element.querySelector('[data-testid="release-version"]')!.textContent?.trim()).toBe(
      '1.0.1'
    );
    expect(unsaved()).toBe(false);
    expect(element.querySelector('[data-testid="release-notes"]')!.textContent).toBe('Fixes.');
  });

  it('offers a private preview of each version', async () => {
    const { fixture } = await render(true, work, [release('rel-2'), release('rel-1')], noRetention);
    const links = [
      ...(fixture.nativeElement as HTMLElement).querySelectorAll<HTMLAnchorElement>(
        '[data-testid="release-preview"]'
      ),
    ];

    // The link to the live one names no release, so the player shows no note about another version.
    expect(links.map((link) => link.getAttribute('href'))).toEqual([
      '/artifacts/g-1/open?preview=true&release=rel-2',
      '/artifacts/g-1/open?preview=true',
    ]);
    expect(links[0].textContent?.trim()).toBe('Private preview');
  });

  it('keeps optional retention failures silent and reports a failed download once', async () => {
    const { fixture, http } = await render(true, work, [release('rel-1')]);
    const error = vi.spyOn(TestBed.inject(ToastService), 'error');
    http.expectOne(`${base}/retention`).error(new ProgressEvent('error'));
    await fixture.whenStable();
    expect(error).not.toHaveBeenCalled();

    const element = fixture.nativeElement as HTMLElement;
    element.querySelector<HTMLButtonElement>('[data-testid="download-release"]')!.click();
    http.expectOne(`${base}/releases/rel-1/package`).error(new ProgressEvent('error'));
    await fixture.whenStable();
    expect(error).toHaveBeenCalledExactlyOnceWith(
      'This version couldn’t be downloaded. Try again.'
    );
  });

  it("downloads a release's package as a ZIP", async () => {
    const { fixture, http } = await render(true, work, [release('rel-1')], noRetention);
    const created: Blob[] = [];
    vi.spyOn(URL, 'createObjectURL').mockImplementation((blob: Blob | MediaSource) => {
      created.push(blob as Blob);
      return 'blob:package';
    });
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);
    const click = vi
      .spyOn(HTMLAnchorElement.prototype, 'click')
      .mockImplementation(() => undefined);
    const element = fixture.nativeElement as HTMLElement;

    element.querySelector<HTMLButtonElement>('[data-testid="download-release"]')!.click();
    const request = http.expectOne(`${base}/releases/rel-1/package`);
    expect(request.request.responseType).toBe('blob');
    request.flush(new Blob(['zip'], { type: 'application/zip' }));
    await fixture.whenStable();

    expect(created).toHaveLength(1);
    expect(click).toHaveBeenCalled();
    vi.restoreAllMocks();
  });

  it("embeds the media editor for this game, warning that it's public", async () => {
    const { fixture } = await render();
    const editor = fixture.debugElement.query(By.directive(StudioMediaEditorComponent));
    const element = editor.nativeElement as HTMLElement;
    expect(element.textContent).toContain('Logo and gallery');
    expect(element.querySelector('[data-testid="public-warning"]')).not.toBeNull();
    expect(element.querySelector('#media-file')).not.toBeNull();
  });

  it('rereads the game and its releases when the visible media changes', async () => {
    const { fixture, http } = await render();
    const editor = fixture.debugElement.query(By.directive(StudioMediaEditorComponent))
      .componentInstance as StudioMediaEditorComponent;

    editor.changed.emit();
    http.expectOne(base).flush({ ...work, isPublished: false, metadataRevision: 3 });
    await fixture.whenStable();
    (await releasesRead(http)).flush([]);
    await fixture.whenStable();
    fixture.detectChanges();

    const page = fixture.nativeElement as HTMLElement;
    expect(page.querySelector('[data-testid="title-status"]')!.textContent?.trim()).toBe('Draft');
    expect(page.textContent).not.toContain('space-rocks');
  });

  it('offers no uploads when this Ayrport cannot process them', async () => {
    const { fixture } = await render(false);
    const element = fixture.debugElement.query(By.directive(StudioMediaEditorComponent))
      .nativeElement as HTMLElement;
    expect(element.querySelector('#media-file')).toBeNull();
    expect(element.textContent).toContain('Image uploads are unavailable');
  });

  it('shows the release the worker activated after the first upload, without a refresh', async () => {
    const uploadId = '0f0e0d0c-0b0a-4909-8807-060504030201';
    sessionStorage.setItem('ayrport.pendingUpload.ws_1.g-1', uploadId);
    vi.useFakeTimers({ toFake: ['setTimeout'] });
    const draft = { ...work, audience: 'Private', isPublished: false, activeReleaseId: null };
    const { fixture, http } = await render(true, draft);
    const element = fixture.nativeElement as HTMLElement;
    expect(element.textContent).not.toContain('Open private preview');

    await vi.advanceTimersByTimeAsync(2000);
    http.expectOne(`${base}/uploads/${uploadId}`).flush({
      id: uploadId,
      workId: 'g-1',
      status: 'Ready',
      archiveBytes: 1024,
      releaseId: 'rel-2',
      errorCode: null,
    });
    await vi.advanceTimersByTimeAsync(0);
    http.expectOne(base).flush({ ...draft, activeReleaseId: 'rel-2' });
    await fixture.whenStable();
    (await releasesRead(http)).flush([
      {
        id: 'rel-2',
        createdAt: '2026-11-19T10:00:00Z',
        sha256: 'a'.repeat(64),
      },
    ]);
    await fixture.whenStable();
    fixture.detectChanges();

    expect(element.textContent).toMatch(/·\s+Goes live when you publish/);
    const preview = Array.from(element.querySelectorAll('a')).find((a) =>
      a.textContent?.includes('Open private preview')
    );
    expect(preview?.getAttribute('href')).toBe('/artifacts/g-1/open?preview=true');
    expect(sessionStorage.getItem('ayrport.pendingUpload.ws_1.g-1')).toBeNull();
  });

  it('lets an Owner delete the game and returns to the studio, but not a Member', async () => {
    const { fixture, http } = await render();
    const element = fixture.nativeElement as HTMLElement;
    const router = TestBed.inject(Router);
    const navigate = vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);
    const success = vi.spyOn(TestBed.inject(ToastService), 'success');
    const card = element.querySelector('[data-testid="delete-work"]')!;
    expect(card.textContent).toContain(work.title);
    const input = card.querySelector<HTMLInputElement>('#delete-confirm')!;
    input.value = 'space rocks';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    card.querySelector<HTMLButtonElement>('button')!.click();
    http
      .expectOne({ method: 'POST', url: `${base}/delete` })
      .flush(null, { status: 204, statusText: 'No Content' });
    await fixture.whenStable();

    expect(success).toHaveBeenCalledWith('Space Rocks was deleted.');
    expect(navigate).toHaveBeenCalledWith('/w/arcade');
  });

  it('shows a Member no way to delete the game', async () => {
    const { fixture } = await render(true, work, [], undefined, 'Member');
    expect(
      (fixture.nativeElement as HTMLElement).querySelector('[data-testid="delete-work"]')
    ).toBeNull();
  });

  it('picks one value of each of the operator’s types, and a yes or no', async () => {
    const { fixture, http } = await render();
    const element = fixture.nativeElement as HTMLElement;
    const labels = element.querySelector<HTMLElement>('[data-testid="studio-labels"]')!;
    const genre = labels.querySelector('select')!;
    expect(genre.value).toBe('genre:arcade');
    expect([...genre.options].map((option) => option.text.trim()).slice(0, 2)).toEqual([
      'None',
      'Action',
    ]);
    genre.value = 'genre:word';
    genre.dispatchEvent(new Event('change'));
    labels.querySelector('input')!.click();
    fixture.detectChanges();

    saveButton(element).click();
    fixture.detectChanges();
    const put = http.expectOne({ method: 'PUT', url: base });
    expect(put.request.body).toEqual({
      stateToken: 'original',
      title: 'Space Rocks',
      description: 'Mind the rocks.',
      audience: 'Public',
      labels: { genre: 'word', multiplayer: true },
      controls: '',
      inputDevices: [],
      tags: [],
      mobileFriendly: false,
      displayMode: 'wide',
      suitability: 'general',
      contentNotes: '',
      color: '',
      supportUrl: '',
    });
    put.flush({
      ...work,
      labels: { genre: 'word', multiplayer: true },
      metadataRevision: 3,
    });
    await fixture.whenStable();
    fixture.detectChanges();
    expect(labels.querySelector('select')!.value).toBe('genre:word');
    expect(labels.querySelector('input')!.checked).toBe(true);
  });

  it('saves how to play, the devices, tags, the phone flag and the player shape', async () => {
    const { fixture, http } = await render(true, {
      ...work,
      controls: 'Arrows move.',
      inputDevices: ['touch'],
      tags: ['rocks', 'space shooter'],
      displayMode: 'portrait',
    } as typeof work);
    const element = fixture.nativeElement as HTMLElement;
    const device = (label: string) =>
      [...element.querySelectorAll<HTMLLabelElement>('[data-testid="input-devices"] label')]
        .find((l) => l.textContent?.trim() === label)!
        .querySelector('input')!;
    expect(device('Touch').checked).toBe(true);
    expect(element.querySelector<HTMLSelectElement>('#display-mode')!.value).toBe('portrait');
    expect(element.querySelector('[data-testid="pending-details"]')).toBeNull();

    device('Keyboard').click();
    const tags = element.querySelector<HTMLInputElement>('#tags')!;
    expect(tags.value).toBe('rocks, space shooter');
    tags.value = 'rocks,  asteroids ,';
    tags.dispatchEvent(new Event('input'));
    const controls = element.querySelector<HTMLTextAreaElement>('#controls')!;
    controls.value = '  Arrows move.\nSpace jumps. ';
    controls.dispatchEvent(new Event('input'));
    const phones = element.querySelector<HTMLInputElement>('input[name="mobileFriendly"]')!;
    phones.click();
    const shape = element.querySelector<HTMLSelectElement>('#display-mode')!;
    shape.value = 'standard';
    shape.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    await fixture.whenStable();

    saveButton(element).click();
    fixture.detectChanges();
    const put = http.expectOne({ method: 'PUT', url: base });
    expect(put.request.body).toMatchObject({
      controls: 'Arrows move.\nSpace jumps.',
      inputDevices: ['keyboard', 'touch'],
      tags: ['rocks', 'asteroids'],
      mobileFriendly: true,
      displayMode: 'standard',
    });
    put.flush({ ...work, metadataRevision: 3 });
    await fixture.whenStable();
    fixture.detectChanges();
  });

  it('keeps the details being edited when the upload finishes', async () => {
    const uploadId = '0f0e0d0c-0b0a-4909-8807-060504030202';
    sessionStorage.setItem('ayrport.pendingUpload.ws_1.g-1', uploadId);
    vi.useFakeTimers({ toFake: ['setTimeout'] });
    const { fixture, http } = await render();
    const title = (fixture.nativeElement as HTMLElement).querySelector<HTMLInputElement>('#title')!;
    title.value = 'Space Rocks II';
    title.dispatchEvent(new Event('input'));

    await vi.advanceTimersByTimeAsync(2000);
    http.expectOne(`${base}/uploads/${uploadId}`).flush({
      id: uploadId,
      workId: 'g-1',
      status: 'Ready',
      archiveBytes: 1024,
      releaseId: 'rel-2',
      errorCode: null,
    });
    await vi.advanceTimersByTimeAsync(0);
    http.expectOne(base).flush(work);
    await fixture.whenStable();
    (await releasesRead(http)).flush([]);
    await fixture.whenStable();
    fixture.detectChanges();

    expect(title.value).toBe('Space Rocks II');
  });

  it('shares by email as an invitation link shown once, and withdraws and removes by id', async () => {
    const people = { ...work, audience: 'People', isPublished: true };
    const { fixture, http } = await render(true, people);
    const element = fixture.nativeElement as HTMLElement;
    const toast = TestBed.inject(ToastService);
    const success = vi.spyOn(toast, 'success');
    http
      .expectOne(`${base}/people`)
      .flush([{ id: 'share-1', email: 'grace@example.com', expiresAt: null }]);
    http.expectOne(`${base}/people/invitations`).flush([
      {
        id: 'inv-1',
        email: 'old@example.com',
        status: 'Pending',
        invitedBy: 'Ada',
        createdAt: '2026-11-18T10:00:00Z',
        expiresAt: '2026-11-25T10:00:00Z',
        accessExpiresAt: null,
      },
    ]);
    await fixture.whenStable();
    fixture.detectChanges();
    const card = element.querySelector('[data-testid="people"]')!;
    expect(card.textContent).toContain('grace@example.com');
    expect(card.textContent).toContain('old@example.com');

    const input = card.querySelector<HTMLInputElement>('#person')!;
    input.value = 'Ada@Example.com';
    input.dispatchEvent(new Event('input'));
    await fixture.whenStable();
    fixture.detectChanges();
    Array.from(card.querySelectorAll<HTMLButtonElement>('button'))
      .find((b) => b.textContent?.trim() === 'Invite')!
      .click();
    await fixture.whenStable();
    const create = http.expectOne({ method: 'POST', url: `${base}/people/invitations` });
    expect(create.request.body).toEqual({ email: 'Ada@Example.com', expiresAt: null });
    create.flush({
      id: 'inv-2',
      email: 'ada@example.com',
      status: 'Pending',
      invitedBy: 'Ada',
      createdAt: '2026-11-19T10:00:00Z',
      expiresAt: '2026-11-26T10:00:00Z',
      accessExpiresAt: null,
      token: 'secret',
      link: 'http://app.example.test/shares/inv-2#token=secret',
      emailed: false,
    });
    await fixture.whenStable();
    http.expectOne(`${base}/people`).flush([]);
    http.expectOne(`${base}/people/invitations`).flush([]);
    await fixture.whenStable();
    fixture.detectChanges();
    expect(element.querySelector<HTMLInputElement>('[data-testid="share-link-value"]')!.value).toBe(
      'http://app.example.test/shares/inv-2#token=secret'
    );
    expect(element.querySelector('[data-testid="share-link"]')!.textContent).toContain(
      'No email went to ada@example.com. Send them this link yourself.'
    );
    const writeText = vi.fn().mockResolvedValue(undefined);
    const clipboard = Object.getOwnPropertyDescriptor(navigator, 'clipboard');
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
    try {
      expect(element.querySelector('a[href="/artifacts/g-1"]')?.textContent).toContain(
        'View live artifact'
      );
      for (const label of ['Copy Invitation link', 'Copy link']) {
        [...element.querySelectorAll('button')]
          .find((b) => (b.getAttribute('aria-label') ?? b.textContent.trim()) === label)!
          .click();
        await fixture.whenStable();
      }
      expect(writeText.mock.calls).toEqual([
        ['http://app.example.test/shares/inv-2#token=secret'],
        [document.location.origin + '/artifacts/g-1'],
      ]);
    } finally {
      if (clipboard) Object.defineProperty(navigator, 'clipboard', clipboard);
      else Reflect.deleteProperty(navigator, 'clipboard');
    }
    expect(success).toHaveBeenCalledWith(
      'ada@example.com is invited. Copy the link and send it to them.'
    );
  });

  it('removes a person and withdraws an invitation by their ids', async () => {
    const people = { ...work, audience: 'People', isPublished: true };
    const { fixture, http } = await render(true, people);
    const element = fixture.nativeElement as HTMLElement;
    http
      .expectOne(`${base}/people`)
      .flush([{ id: 'share-1', email: 'player-9@example.com', expiresAt: null }]);
    http.expectOne(`${base}/people/invitations`).flush([
      {
        id: 'inv-1',
        email: 'old@example.com',
        status: 'Pending',
        invitedBy: null,
        createdAt: '2026-11-18T10:00:00Z',
        expiresAt: '2026-11-25T10:00:00Z',
        accessExpiresAt: null,
        askedAt: null,
      },
    ]);
    await fixture.whenStable();
    fixture.detectChanges();

    element
      .querySelector<HTMLButtonElement>(
        'button[aria-label="Remove access for player-9@example.com"]'
      )!
      .click();
    await fixture.whenStable();
    http.expectOne({ method: 'DELETE', url: `${base}/people/share-1` }).flush(null, {
      status: 204,
      statusText: 'No Content',
    });
    await fixture.whenStable();
    fixture.detectChanges();
    element
      .querySelector<HTMLButtonElement>(
        'button[aria-label="Withdraw the invitation to old@example.com"]'
      )!
      .click();
    await fixture.whenStable();
    http.expectOne({ method: 'DELETE', url: `${base}/people/invitations/inv-1` }).flush(null, {
      status: 204,
      statusText: 'No Content',
    });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(element.querySelector('[data-testid="people"]')!.textContent).toContain(
      'Nobody added yet.'
    );
  });

  it('renews an expired invitation that somebody asks about', async () => {
    const { fixture, http } = await render(true, {
      ...work,
      audience: 'People',
      isPublished: true,
    });
    const element = fixture.nativeElement as HTMLElement;
    const success = vi.spyOn(TestBed.inject(ToastService), 'success');
    const expired = {
      id: 'inv-1',
      email: 'ada@example.com',
      status: 'Expired',
      invitedBy: null,
      createdAt: '2026-11-18T10:00:00Z',
      expiresAt: '2026-11-25T10:00:00Z',
      accessExpiresAt: null,
      askedAt: '2026-11-26T10:00:00Z',
    };
    http.expectOne(`${base}/people`).flush([]);
    http.expectOne(`${base}/people/invitations`).flush([expired]);
    await fixture.whenStable();
    fixture.detectChanges();
    const list = element.querySelector('[data-testid="share-invitations"]')!;
    expect(list.textContent).toContain('asks for a new invitation');

    list
      .querySelector<HTMLButtonElement>(
        'button[aria-label="Renew the invitation to ada@example.com"]'
      )!
      .click();
    await fixture.whenStable();
    http
      .expectOne({ method: 'POST', url: `${base}/people/invitations/inv-1/renew` })
      .flush({ ...expired, status: 'Pending', expiresAt: '2026-12-29T10:00:00Z', askedAt: null });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(list.textContent).toContain('link expires');
    expect(list.querySelector('button[aria-label^="Renew"]')).toBeNull();
    expect(success).toHaveBeenCalledWith(
      'The link that ada@example.com was sent works for seven more days. Let them know.'
    );
  });

  it('asks what the mature themes of a game are before it saves its details', async () => {
    const { fixture, http } = await render();
    const page = fixture.nativeElement as HTMLElement;
    const change = async (id: string, value: string) => {
      const field = page.querySelector<HTMLInputElement>('#' + id)!;
      field.value = value;
      field.dispatchEvent(new Event(field.tagName === 'SELECT' ? 'change' : 'input'));
      await fixture.whenStable();
      fixture.detectChanges();
    };
    await change('suitability', 'mature');
    const save = saveButton(page);
    expect(page.textContent).toContain('Visitors confirm the notes before this artifact opens.');
    expect(save.disabled).toBe(true);
    await change('content-notes', ' Scenes of grief ');
    expect(save.disabled).toBe(false);
    await change('support-url', ' https://ko-fi.com/ada ');
    save.click();
    const request = http.expectOne({ method: 'PUT', url: base });
    expect(request.request.body).toMatchObject({
      suitability: 'mature',
      contentNotes: 'Scenes of grief',
      supportUrl: 'https://ko-fi.com/ada',
    });
    request.flush({ ...work, ...request.request.body });
    await fixture.whenStable();
  });

  it('tells an editor that access to this artifact was revoked', async () => {
    const { fixture, http } = await render(true, { ...work, labels: {} });
    const page = fixture.nativeElement as HTMLElement;
    const title = page.querySelector<HTMLInputElement>('#title')!;
    title.value = 'Another ending';
    title.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    page
      .querySelector('app-studio-details form')!
      .dispatchEvent(new Event('submit', { cancelable: true }));
    http
      .expectOne({ method: 'PUT', url: base })
      .flush({ code: 'forbidden' }, { status: 403, statusText: 'Forbidden' });
    await fixture.whenStable();
    fixture.detectChanges();
    expect(page.querySelector('app-studio-details [role="alert"]')!.textContent).toContain(
      'You no longer have access to edit this artifact.'
    );
    expect(title.value).toBe('Another ending');
  });

  it('offers no embed code for an artifact for a mature audience', async () => {
    const mature = { ...work, suitability: 'mature', labels: {} };
    const { fixture } = await render(true, mature);
    const page = (fixture.nativeElement as HTMLElement).textContent;
    expect(page).toContain('Copy link');
    expect(page).not.toContain('Copy embed code');
  });

  it.each([
    ['Team', 'Unlisted', 'as soon as you save. Free. Anyone with the link can open it.'],
    ['Unlisted', 'Public', 'as soon as you save. Free. Anyone can open it.'],
    ['Public', 'Unlisted', 'as soon as you save. Free. Anyone with the link can open it.'],
  ])('says what going from %s to %s does to a live game', async (from, to, text) => {
    const { fixture } = await render(true, { ...work, audience: from, isPublished: true });
    const root = fixture.nativeElement as HTMLElement;
    const audience = root.querySelector<HTMLSelectElement>('#who')!;
    audience.value = to;
    audience.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(root.textContent).toContain(text);
  });

  it('gives an unlisted game a player link, comments and pictures anyone can see, but no embed code', async () => {
    const { fixture } = await render(true, { ...work, audience: 'Unlisted', isPublished: true });
    const root = fixture.nativeElement as HTMLElement;
    const editor = fixture.debugElement.query(By.directive(StudioMediaEditorComponent))
      .componentInstance as StudioMediaEditorComponent;
    expect(root.textContent).toContain('Copy link');
    expect(root.textContent).toContain('Comments');
    expect(root.textContent).not.toContain('Copy embed code');
    expect(editor.isPublic()).toBe(true);
  });

  it('links to the shared editor only when the instance enables private creation', async () => {
    const { fixture } = await render(true, work, [], noRetention, 'Owner', true, undefined, true);
    const page = fixture.nativeElement as HTMLElement;
    expect(page.querySelector('a[href$="/works/g-1/edit"]')?.textContent).toContain(
      'Open in Studio'
    );
    expect(page.querySelector('a[href$="/design"],a[href$="/write"]')).toBeNull();
  });
});
