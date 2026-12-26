import { RouteReuseStrategy } from '@angular/router';
import { provideProfiles } from '@jagveerllc/platform/profiles';
import type { AppOptions } from '@jagveerllc/platform/start';
import type { Settings } from './core/instance';
import { KeptPages } from './core/page-history';
import { WorkspaceService } from './core/workspaces/workspace.service';
import { pages, routes } from './app.routes';

export const appOptions = (settings: Settings): AppOptions => ({
  routes,
  pages: pages(settings),
  workspaces: WorkspaceService,
  providers: [provideProfiles(), { provide: RouteReuseStrategy, useExisting: KeptPages }],
});
