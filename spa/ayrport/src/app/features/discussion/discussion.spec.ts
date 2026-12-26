import { HttpTestingController } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute } from '@angular/router';
import { provideTestApp } from '@jagveerllc/platform/testing';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { AuthService } from '@jagveerllc/platform/auth';
import { ConfirmService } from '@jagveerllc/platform/ui';
import { DiscussionComponent } from './discussion';

const url = '/api/games/orbit/comments';
const person = (handle: string, name: string | null = null) => ({
  id: 'ws_' + handle,
  kind: 'person',
  handle,
  name,
  picture: null,
});
const root = {
  id: 'root',
  author: person('kit'),
  text: 'Collect two rings',
  mine: false,
  canDelete: false,
  hidden: false,
  createdAt: '2026-01-01T12:00:00Z',
  rootId: null,
  replyToId: null,
  replyTo: null,
  state: 'visible',
  likes: 3,
  liked: false,
  replyCount: 1,
};
const reply = {
  ...root,
  id: 'child',
  rootId: 'root',
  replyToId: 'root',
  replyTo: person('kit'),
  author: person('sam', 'Sam Reed'),
  text: 'Which ones?',
  replyCount: 0,
};
const page = { items: [root], nextCursor: null, comments: 2, enabled: true, canManage: false };

function setup(signedIn = true, management = false) {
  const login = vi.fn();
  const userId = signal(signedIn ? 'member' : null);
  TestBed.configureTestingModule({
    imports: [DiscussionComponent],
    providers: [
      provideTestApp(),
      { provide: AuthService, useValue: { login, userId, isAuthenticated: () => !!userId() } },
    ],
  });
  const fixture = TestBed.createComponent(DiscussionComponent);
  const { componentRef, componentInstance } = fixture;
  componentRef.setInput('gameId', 'orbit');
  componentRef.setInput('gameTitle', 'Long Orbit');
  componentRef.setInput('management', management);
  const counts: number[] = [];
  componentInstance.countChange.subscribe((n) => counts.push(n));
  const http = TestBed.inject(HttpTestingController);
  const element = fixture.nativeElement as HTMLElement;
  const update = async () => {
    // Let both the HTTP action and its pending-state cleanup complete before rendering.
    await Promise.resolve();
    await Promise.resolve();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
  };
  const click = async (label: string, scope = 'app-discussion') => {
    const area = scope === 'app-discussion' ? element : element.querySelector(scope)!;
    const button = Array.from(area.querySelectorAll('button')).find(
      (button) => button.textContent.trim() === label || button.getAttribute('aria-label') === label
    );
    expect(button, label).toBeDefined();
    button!.click();
    await update();
  };
  const type = async (body: string) => {
    const textarea = element.querySelector<HTMLTextAreaElement>('textarea')!;
    textarea.value = body;
    textarea.dispatchEvent(new Event('input'));
    await update();
  };
  fixture.detectChanges();
  return { http, componentRef, counts, element, update, click, type, login, userId };
}

afterEach(() => TestBed.inject(HttpTestingController).verify());

describe('Shared discussion', () => {
  it('comes into view once it is loaded, for a visitor who followed a link to the comments', async () => {
    TestBed.overrideProvider(ActivatedRoute, { useValue: { snapshot: { fragment: 'comments' } } });
    const { http, element, update } = setup();
    const scroll = (element.scrollIntoView = vi.fn());
    await update();
    expect(scroll).not.toHaveBeenCalled();
    http.expectOne(url).flush(page);
    await update();
    expect(scroll).toHaveBeenCalledOnce();
  });

  it('names the related gamelets or excerpts without opening a different discussion', async () => {
    const { http, componentRef, element, update } = setup();
    http.expectOne(url).flush(page);
    await update();
    expect(element.textContent).toContain('Shared by Long Orbit and all its gamelets.');
    componentRef.setInput('story', true);
    await update();
    expect(element.textContent).toContain('Shared by Long Orbit and all its excerpts.');
    expect(element.textContent).toContain(root.text);
  });

  it('keeps marked text and mentions out of the DOM until each spoiler is opened', async () => {
    const { http, click, element, update, type } = setup();
    http.expectOne(url).flush({ ...page, items: [{ ...root, spoiler: true }] });
    await update();
    expect(element.textContent).not.toContain(root.text);
    await click('Show spoiler');
    expect(element.textContent).toContain(root.text);
    await click('Hide spoiler');
    expect(element.textContent).not.toContain(root.text);
    await click('Show 1 reply');
    http.expectOne(url + '/root/replies').flush({ ...page, items: [{ ...reply, spoiler: true }] });
    await update();
    const child = () => element.querySelector('[data-comment-id="child"]')!.textContent;
    expect(child()).not.toContain('@kit');
    expect(child()).not.toContain(reply.text);
    await click('Show spoiler', '[data-comment-id="child"]');
    expect(child()).toContain(reply.text);
    expect(child()).toContain('@kit');
    await click('Reply', '[data-comment-id="child"]');
    const box = element.querySelector<HTMLInputElement>('input[name=spoiler]')!;
    expect(box.checked).toBe(true);
    await type('Another clue');
    await click('Post reply');
    const post = http.expectOne({ method: 'POST', url });
    expect(post.request.body.spoiler).toBe(true);
    post.flush({ ...reply, id: 'new', text: 'Another clue', spoiler: true });
    await update();
    expect(box.checked).toBe(false);
    expect(element.textContent).not.toContain('Another clue');
  });

  it('lets guests read threads safely and sign in to take part', async () => {
    const { http, click, element, update, login } = setup(false);
    http.expectOne(url).flush({ ...page, items: [{ ...root, text: '<img src=x>', liked: null }] });
    await update();
    expect(element.querySelector('textarea, img')).toBeNull();
    expect(element.textContent).toContain('<img src=x>');
    expect(element.querySelector('app-profile-name a')!.getAttribute('href')).toBe('/u/kit');
    await click('Show 1 reply');
    http.expectOne(url + '/root/replies').flush({ ...page, items: [reply] });
    await update();
    expect(element.textContent).toContain('@kit');
    await click('Like comment, 3 likes');
    await click('Reply');
    await click('Sign in to comment');
    expect(login).toHaveBeenCalledTimes(3);
  });

  it('says what is missing when someone has no handle to comment under', async () => {
    const { http, click, element, update, type } = setup();
    http.expectOne(url).flush(page);
    await update();
    await type('Hello');
    await click('Post comment');
    http
      .expectOne({ method: 'POST', url })
      .flush(
        { type: 'handle-needed', detail: 'Choose a handle first.' },
        { status: 409, statusText: 'Conflict' }
      );
    await update();
    expect(element.querySelector('[role=alert]')?.textContent).toContain('Choose a handle first.');
    expect(element.querySelector('textarea')?.value).toBe('Hello');
  });

  it('uses the same request ID to retry a throttled reply to a reply, then updates the count', async () => {
    const { http, click, element, update, type, counts } = setup();
    http.expectOne(url).flush(page);
    await update();
    await click('Show 1 reply');
    http.expectOne(url + '/root/replies').flush({ ...page, items: [reply] });
    await update();
    await click('Reply', '[data-comment-id="child"]');
    expect(element.textContent).toContain('@sam');
    await type('  Blue ones  ');
    await click('Post reply');
    const post = http.expectOne({ method: 'POST', url });
    expect(post.request.body).toEqual({
      replyToId: 'child',
      text: 'Blue ones',
      clientRequestId: expect.any(String),
    });
    post.flush(null, { status: 429, statusText: 'Too many requests' });
    await update();
    expect(element.querySelector('[role=alert]')?.textContent).toContain('Please wait');
    expect(element.querySelector('textarea')?.value).toContain('Blue ones');
    await click('Post reply');
    const retry = http.expectOne({ method: 'POST', url });
    expect(retry.request.body).toEqual(post.request.body);
    retry.flush({
      ...reply,
      id: 'new',
      replyToId: 'child',
      replyTo: person('sam', 'Sam Reed'),
      text: 'Blue ones',
      mine: true,
    });
    await update();
    expect(element.querySelector('textarea')?.value).toBe('');
    expect(element.querySelector('[data-comment-id="new"]')?.textContent).toContain('@sam');
    expect(counts).toEqual([2, 3]);
  });

  it('retains a nested reply and its draft across refresh, including a changed handle', async () => {
    const { http, click, element, update, type } = setup();
    http.expectOne(url).flush(page);
    await update();
    await click('Show 1 reply');
    http.expectOne(url + '/root/replies').flush({ ...page, items: [reply] });
    await update();
    await click('Reply', '[data-comment-id="child"]');
    await type('Try the blue one');
    await click('Refresh comments');
    http.expectOne(url).flush(page);
    await update();
    http.expectOne(url + '/root/replies').flush({
      ...page,
      items: [{ ...reply, author: person('sage') }],
    });
    await update();
    expect(element.querySelector('form')?.textContent).toContain('@sage');
    expect(element.querySelector('textarea')?.value).toBe('Try the blue one');
    await click('Post reply');
    const post = http.expectOne({ method: 'POST', url });
    expect(post.request.body.replyToId).toBe('child');
    post.flush({ ...reply, id: 'answer', replyToId: 'child', text: 'Try the blue one' });
    await update();
    expect(element.querySelector('textarea')?.value).toBe('');
  });

  it('does not convert a draft to a root post if its recipient disappears', async () => {
    const { http, click, element, update, type } = setup();
    http.expectOne(url).flush(page);
    await update();
    await click('Reply');
    await type('Still a reply');
    await click('Refresh comments');
    http.expectOne(url).flush({ ...page, items: [] });
    await update();
    expect(element.querySelector('[role=alert]')?.textContent).toContain('comment is unavailable');
    expect(element.querySelector<HTMLButtonElement>('button[type=submit]')?.disabled).toBe(true);
    expect(element.querySelector('textarea')?.value).toBe('Still a reply');
    await click('Cancel');
    expect(element.querySelector('form')?.textContent).toContain('Post comment');
    expect(element.querySelector('textarea')?.value).toBe('Still a reply');
    http.expectNone({ method: 'POST', url });
  });

  it('preserves the recipient beyond the refreshed first page and handles a rejected reply', async () => {
    const { http, click, element, update, type } = setup();
    http.expectOne(url).flush(page);
    await update();
    await click('Reply');
    await type('Older reply');
    await click('Refresh comments');
    http.expectOne(url).flush({ ...page, items: [{ ...root, id: 'new' }], nextCursor: 'older' });
    await update();
    await click('Post reply');
    const post = http.expectOne({ method: 'POST', url });
    expect(post.request.body.replyToId).toBe('root');
    post.flush(null, { status: 404, statusText: 'Not found' });
    await update();
    expect(element.querySelector('[role=alert]')?.textContent).toContain('comment is unavailable');
    expect(element.querySelector('textarea')?.value).toBe('Older reply');
    expect(element.querySelector<HTMLButtonElement>('button[type=submit]')?.disabled).toBe(true);
  });

  it('paginates roots and replies separately, and uses the server like state', async () => {
    const { http, click, element, update } = setup();
    http.expectOne(url).flush({ ...page, nextCursor: 'older' });
    await update();
    await click('More comments');
    http
      .expectOne(url + '?cursor=older')
      .flush({ ...page, items: [root, { ...root, id: 'second' }] });
    await update();
    expect(element.querySelectorAll('article')).toHaveLength(2);
    await click('Show 1 reply');
    http.expectOne(url + '/root/replies').flush({ ...page, items: [reply], nextCursor: 'more' });
    await update();
    await click('More replies');
    http
      .expectOne(url + '/root/replies?cursor=more')
      .flush({ ...page, items: [{ ...reply, id: 'last' }] });
    await update();
    const scope = '[data-comment-id="last"]';
    await click('Like comment, 3 likes', scope);
    http.expectOne({ method: 'PUT', url: url + '/last/like' }).flush({ liked: true, likes: 6 });
    await update();
    await click('Unlike comment, 6 likes', scope);
    http.expectOne({ method: 'DELETE', url: url + '/last/like' }).flush({ liked: false, likes: 5 });
    await update();
    expect(element.querySelector(scope + ' [aria-pressed=false]')?.textContent).toContain('5');
  });

  it('reports other people’s posts, and deletes the signed-in player’s own', async () => {
    const { http, click, element, update } = setup();
    http.expectOne(url).flush({
      ...page,
      items: [root, { ...root, id: 'own', mine: true, canDelete: true, hidden: true }],
    });
    await update();
    await click('Report');
    expect(element.querySelector('app-report-dialog')?.textContent).toContain(
      'Report this comment'
    );
    await click('Cancel', 'app-report-dialog');
    expect(element.querySelector('app-hidden-notice')?.textContent).toContain(
      'Hidden by a moderator. Nobody else sees this comment.'
    );
    expect(element.querySelector('[data-comment-id="own"] app-report-button')).toBeNull();
    const sure = vi.spyOn(TestBed.inject(ConfirmService), 'ask').mockResolvedValue(false);
    await click('Delete');
    sure.mockResolvedValue(true);
    await click('Delete');
    http.expectOne({ method: 'DELETE', url: url + '/own' }).flush(null);
    await update();
    http.expectOne(url).flush(page);
    await update();
    expect(element.querySelector('[data-comment-id="own"]')).toBeNull();
  });

  it('lets publishers hide, restore and disable comments from Studio', async () => {
    const { http, click, element, update } = setup(true, true);
    vi.spyOn(TestBed.inject(ConfirmService), 'ask').mockResolvedValue(true);
    const data = { ...page, canManage: true };
    http.expectOne(url).flush(data);
    await update();
    await click('Hide comment');
    const hide = http.expectOne({ method: 'PUT', url: url + '/root/visibility' });
    expect(hide.request.body).toEqual({ hidden: true });
    hide.flush(null);
    await update();
    http.expectOne(url).flush({ ...data, items: [{ ...root, text: null, state: 'hidden' }] });
    await update();
    await click('Restore');
    const show = http.expectOne({ method: 'PUT', url: url + '/root/visibility' });
    expect(show.request.body).toEqual({ hidden: false });
    show.flush(null);
    await update();
    http.expectOne(url).flush(data);
    await update();
    element.querySelector<HTMLInputElement>('[role=switch]')!.click();
    const toggle = http.expectOne({ method: 'PUT', url: url + '/settings' });
    expect(toggle.request.body).toEqual({ enabled: false });
    toggle.flush(null);
    await update();
    http.expectOne(url).flush({ ...data, enabled: false, items: [] });
    await update();
    expect(element.querySelector('textarea,article')).toBeNull();
    expect(element.querySelector<HTMLInputElement>('[role=switch]')!.checked).toBe(false);
  });

  it('discards late results on navigation and clears drafts on sign-out', async () => {
    const { http, element, componentRef, userId, update, type, counts } = setup();
    const old = http.expectOne(url);
    componentRef.setInput('gameId', 'next');
    await update();
    http.expectOne('/api/games/next/comments').flush({ ...page, comments: 0, items: [] });
    await update();
    await type('Unsent message');
    old.flush(page);
    await update();
    expect(counts).toEqual([0]);
    expect(element.querySelector('textarea')?.value).toBe('Unsent message');
    userId.set(null);
    await update();
    http.expectOne('/api/games/next/comments').flush(null, { status: 404, statusText: 'Missing' });
    await update();
    expect(element.textContent).toContain('Comments are unavailable');
  });
});
