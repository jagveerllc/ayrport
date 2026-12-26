import { useGraphicsKey } from './graphics-navigation';

describe('Graphics navigation', () => {
  it('keeps an older gallery home, order and visibility when upgrading', () => {
    const links = {
      landingPage: 'images',
      order: ['stories', 'images', 'music', 'graphics'],
      hidden: ['images', 'works'],
    };
    useGraphicsKey(links);
    expect(links).toEqual({
      landingPage: 'graphics',
      order: ['stories', 'graphics', 'music'],
      hidden: ['graphics', 'works'],
    });
  });

  it('leaves the default home and other keys alone', () => {
    const links = { order: ['games', 'graphics'], hidden: ['custom-images'] };
    useGraphicsKey(links);
    expect(links).toEqual({ order: ['games', 'graphics'], hidden: ['custom-images'] });
  });
});
