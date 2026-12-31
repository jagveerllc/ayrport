import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { type CanActivateFn, type ParamMap, Router } from '@angular/router';
import { inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';
import { type WorkView, workPath } from './work-view';

/**
 * Loads the work that an address is about: `/u/{maker}/{slug}`, or by its ID `/artifacts/{id}`, which leads there. Old links
 * and receipts have the second one, and so does a maker's test.
 */
@Injectable({ providedIn: 'root' })
export class WorkPages {
  private readonly http = inject(HttpClient);
  /** What was loaded to find the other address, for the page that shows there next. */
  private found: { path: string; work: WorkView } | null = null;

  load(params: ParamMap, { test = false } = {}): Promise<WorkView> {
    const [handle, slug] = [params.get('handle'), params.get('slug')];
    const { found } = this;
    this.found = null;
    if (handle && slug) {
      const path = workPath({ id: '', slug, maker: { handle } });
      if (found?.path === path) return Promise.resolve(found.work);
      return this.get(
        `/api/makers/${encodeURIComponent(handle)}/works/${encodeURIComponent(slug)}`
      );
    }
    const id = params.get('workId') ?? '';
    return this.get(`/api/works/${encodeURIComponent(id)}${test ? '?preview=true' : ''}`);
  }

  /** The address with the maker's name for a work's ID, or null without one. */
  async named(params: ParamMap): Promise<string | null> {
    try {
      const work = await this.load(params);
      const path = workPath(work);
      if (!path.startsWith('/u/')) return null;
      this.found = { path, work };
      return path;
    } catch {
      // The page asks again, and says what is wrong.
      return null;
    }
  }

  private get(url: string): Promise<WorkView> {
    return firstValueFrom(this.http.get<WorkView>(url, inlineErrors()));
  }
}

/** Leads `/artifacts/{id}`, and what is below it, to the address with the maker's name. */
export const toNamedAddress: CanActivateFn = async (route) => {
  // Someone who tests a version may not see who publishes the title, and the address says which version.
  if (route.queryParamMap.get('preview') === 'true') return true;
  const router = inject(Router);
  const path = await inject(WorkPages).named(route.paramMap);
  if (!path) return true;
  const below = route.url.slice(2).map(({ path }) => path);
  const named = router.parseUrl([path, ...below].join('/'));
  named.queryParams = route.queryParams;
  named.fragment = route.fragment;
  return named;
};
