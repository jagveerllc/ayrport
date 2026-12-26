import type { Customization } from '@jagveerllc/platform/config';

type CatalogLinks = Pick<Customization['navigation'], 'landingPage' | 'order' | 'hidden'>;

/** Older installations used "images" as the menu key. Normalize it before the shell builds routes and menus. */
export function useGraphicsKey(links: CatalogLinks): void {
  const canonical = (keys: string[]) => [
    ...new Set(keys.map((key) => (key === 'images' ? 'graphics' : key))),
  ];
  if (links.landingPage === 'images') links.landingPage = 'graphics';
  links.order = canonical(links.order);
  links.hidden = canonical(links.hidden);
}
