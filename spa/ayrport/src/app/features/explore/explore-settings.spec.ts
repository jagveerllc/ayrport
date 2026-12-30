import { TestBed } from '@angular/core/testing';
import { HttpTestingController } from '@angular/common/http/testing';
import { Preferences } from '@jagveerllc/platform/preferences';
import { provideTestApp, StubAuthProvider } from '@jagveerllc/platform/testing';
import { afterEach, describe, expect, it } from 'vitest';
import { provideTestInstance, type TestInstance } from '@/core/instance.testing';
import { FEED_ORDER, ONLY_FOLLOWED, SHOW_MATURE, SHOW_SEEN, SHOW_WON } from '@/core/preferences';
import { ExploreSettings } from './explore-settings';
import { FeedChoice } from './feed-choice';

function setup(instance: TestInstance, auth?: StubAuthProvider) {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    providers: [provideTestApp({ auth }), provideTestInstance(instance)],
  });
  const fixture = TestBed.createComponent(ExploreSettings);
  fixture.detectChanges();
  const element = fixture.nativeElement as HTMLElement;
  const switches = () => [
    ...element.querySelectorAll<HTMLInputElement>('[data-testid=feed-kinds] [role=switch]'),
  ];
  return {
    choice: TestBed.inject(FeedChoice),
    element,
    names: () => switches().map((input) => input.labels![0].textContent!.trim()),
    on: () => switches().map((input) => input.checked),
    press(name: string) {
      switches()[this.names().indexOf(name)].click();
      fixture.detectChanges();
    },
    last: () => switches().map((input) => input.getAttribute('aria-disabled')),
  };
}

describe('Explore settings', () => {
  afterEach(() => localStorage.clear());

  it('has a switch for each kind that this Explore can show, all of them on', () => {
    const page = setup({ kinds: ['game', 'story', 'poem', 'track'] });
    // Without scenes from stories there are none in Explore.
    expect(page.names()).toEqual(['Artifacts', 'Poetry', 'Music']);
    expect(page.on()).toEqual([true, true, true]);
    expect(page.choice.query()).toBe('');
  });

  it('keeps the choice, and never lets go of the last kind', () => {
    const instance: TestInstance = { kinds: ['game', 'story', 'image'], storyExcerpts: true };
    const page = setup(instance);
    page.press('Stories');
    expect(page.choice.query()).toBe('&kinds=game,image');
    page.press('Artifacts');
    expect(page.last()).toEqual([null, null, 'true']);
    page.press('Graphics');
    expect(page.on()).toEqual([false, false, true]);

    const later = setup(instance);
    expect(later.on()).toEqual([false, false, true]);
    // An instance that has nothing left of what the person chose shows what it has.
    expect(setup({ kinds: ['game', 'story'], storyExcerpts: true }).on()).toEqual([true, true]);
    const back = setup(instance);
    back.press('Artifacts');
    back.press('Stories');
    expect(back.choice.query()).toBe('');
  });

  it('has the sound and the speed only where there is something to play', () => {
    const settings = (instance: TestInstance) => {
      const { element } = setup(instance);
      return ['setting-explore.sound', 'setting-stories.speed', 'feed-kinds'].map(
        (id) => !!element.querySelector(`[data-testid="${id}"]`)
      );
    };
    expect(settings({ kinds: ['game', 'story'], storyExcerpts: true })).toEqual([true, true, true]);
    expect(settings({ kinds: ['poem'] })).toEqual([true, false, false]);
    expect(settings({ kinds: ['story'] })).toEqual([false, true, false]);
  });

  it('says in the address of the feed what the person chose, and nothing while they chose nothing', async () => {
    const { choice, element } = setup({ kinds: ['game', 'poem'] });
    const preferences = TestBed.inject(Preferences);
    const orders = [
      ...element.querySelectorAll<HTMLInputElement>('[data-testid=feed-order] input'),
    ];
    expect(orders.map((order) => order.value)).toEqual([
      'random',
      'trending',
      'experimental',
      'personalized',
    ]);
    expect(orders.map((order) => order.checked)).toEqual([true, false, false, false]);
    expect(choice.query()).toBe('');
    orders[3].click();
    expect(choice.query()).toBe('&sort=personalized');
    void preferences.set(SHOW_SEEN, false);
    void preferences.set(SHOW_MATURE, true);
    expect(choice.query()).toBe('&sort=personalized&includeMature=true&hide=seen');
    void preferences.set(FEED_ORDER, 'random');
    void preferences.set(SHOW_WON, false);
    void preferences.set(ONLY_FOLLOWED, true);
    choice.show('poem', false);
    expect(choice.query()).toBe('&kinds=game&includeMature=true&following=true&hide=seen,won');
  });

  it('starts over on request, and when the person sees everything again', () => {
    const { element } = setup({ kinds: ['game', 'poem'] });
    const button = () => element.querySelector<HTMLButtonElement>('[data-testid=start-over]');
    const turn = () => {
      element.querySelector<HTMLInputElement>('[data-testid="setting-explore.seen"]')!.click();
      TestBed.tick();
    };
    const http = TestBed.inject(HttpTestingController);
    const forget = { method: 'DELETE', url: '/api/explore/seen' };
    expect(button()).toBeNull();
    turn();
    http.expectNone(forget);
    button()!.click();
    http.expectOne(forget).flush(null);
    turn();
    expect(button()).toBeNull();
    http.expectOne(forget).flush(null);
  });

  it('offers a visitor only what works without an account', () => {
    const { choice, element } = setup({ kinds: ['game', 'poem'] }, new StubAuthProvider());
    const preferences = TestBed.inject(Preferences);
    expect(element.querySelectorAll('[data-testid=feed-order] input').length).toBe(3);
    const switches = element.querySelectorAll('[data-testid=feed-shows] [role=switch]');
    expect(switches.length).toBe(1);
    expect(element.querySelector('[data-testid=feed-shows]')!.textContent).toContain('Sign in');
    for (const preference of [SHOW_SEEN, SHOW_WON]) void preferences.set(preference, false);
    void preferences.set(ONLY_FOLLOWED, true);
    void preferences.set(FEED_ORDER, 'personalized');
    expect(choice.query()).toBe('');
    void preferences.set(SHOW_MATURE, true);
    expect(choice.query()).toBe('&includeMature=true');
  });
});
