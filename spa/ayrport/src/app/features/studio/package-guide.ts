/**
 * The publishing guide under the docs link (`app.links.docs`, the docs site's root: pages are `<root><page>/`), at the
 * section of an upload's `errorCode` when there is one; null without a docs link.
 */
export function packageGuideUrl(docs: string | null, code?: string | null): string | null {
  if (!docs) return null;
  try {
    const page = new URL('publishing/', docs.endsWith('/') ? docs : `${docs}/`);
    if (code && /^[a-z-]+$/.test(code)) page.hash = code;
    return page.toString();
  } catch {
    return null;
  }
}
