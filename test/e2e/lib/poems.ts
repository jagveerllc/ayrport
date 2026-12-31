import type { Api } from './api.ts';
import { ayrFile, publishPublic, readyWork, titleOf, type Contents, type Files } from './works.ts';

/** A poem whose excerpt is a page of its own. */
export async function publishPoem(publisher: Api, workspaceId: string, base: string) {
  const files: Files = {
    'index.html': '<!doctype html><html lang="en"><title>The tide</title><main><pre>The waves turn\n  below the pier.</pre></main></html>',
    'tide.html': '<!doctype html><html lang="en"><title>The tide</title><main>The waves turn</main></html>',
  };
  const contents: Contents = {
    title: titleOf(base), action: 'read', categories: ['poem'],
    previews: [{ id: 'tide', mode: 'excerpt', title: 'The tide', seconds: 15, entry: 'tide.html' }],
  };
  const work = await publishPublic(publisher, await readyWork(publisher, workspaceId, base, await ayrFile(contents, files)));
  return { work, title: 'The tide', contents, files };
}
