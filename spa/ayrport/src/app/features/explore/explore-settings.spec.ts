import { TestBed } from '@angular/core/testing';
import { provideTestApp } from '@jagveerllc/platform/testing';
import { afterEach, describe, expect, it } from 'vitest';
import { provideTestInstance, type TestInstance } from '@/core/instance.testing';
import { ExploreSettings } from './explore-settings';
import { FeedKinds } from './feed-kinds';

function setup(instance: TestInstance) {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    providers: [provideTestApp(), provideTestInstance(instance)],
  });
  const fixture = TestBed.createComponent(ExploreSettings);
  fixture.detectChanges();
  const element = fixture.nativeElement as HTMLElement;
  const switches = () => [
    ...element.querySelectorAll<HTMLInputElement>('[data-testid=feed-kinds] [role=switch]'),
  ];
  return {
    kinds: TestBed.inject(FeedKinds),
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
    expect(page.names()).toEqual(['Games', 'Poetry', 'Music']);
    expect(page.on()).toEqual([true, true, true]);
    expect(page.kinds.query()).toBe('');
  });

  it('keeps the choice, and never lets go of the last kind', () => {
    const instance: TestInstance = { kinds: ['game', 'story', 'image'], storyExcerpts: true };
    const page = setup(instance);
    page.press('Stories');
    expect(page.kinds.query()).toBe('&kinds=game,image');
    page.press('Games');
    expect(page.last()).toEqual([null, null, 'true']);
    page.press('Graphics');
    expect(page.on()).toEqual([false, false, true]);

    const later = setup(instance);
    expect(later.on()).toEqual([false, false, true]);
    // An instance that has nothing left of what the person chose shows what it has.
    expect(setup({ kinds: ['game', 'story'], storyExcerpts: true }).on()).toEqual([true, true]);
    const back = setup(instance);
    back.press('Games');
    back.press('Stories');
    expect(back.kinds.query()).toBe('');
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
});
