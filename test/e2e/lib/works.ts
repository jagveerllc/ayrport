import type { Api } from './api.ts';
import { publishPublic, readyGame } from './games.ts';
import { zip } from './zip.ts';

/** A reading experience with a separately reviewable, self-contained sample. */
export async function publishPoem(publisher: Api, workspaceId: string, slug: string) {
  const title = 'The tide';
  const files = [
    { name: 'ayrport-game.json', data: JSON.stringify({
      schemaVersion: 3, runtime: 'web', entrypoint: 'index.html', action: 'read', categories: ['poem'],
      previews: [{ slug: 'tide', mode: 'view', title, durationSeconds: 15 }],
    }) },
    { name: 'index.html', data: '<main><pre>The waves turn\n  below the pier.</pre></main>' },
    { name: 'previews/tide/index.html', data: '<main>The waves turn</main>' },
  ];
  const work = await publishPublic(publisher, await readyGame(publisher, workspaceId, slug, zip(files)));
  const path = `/workspaces/${workspaceId}/games/${work.id}/gamelets`;
  const draft = await publisher.post<{ id: string; stateToken: string; revisions: { id: string }[] }>(path,
    { entry: 'project', slug: 'tide', releaseId: work.activeReleaseId });
  await publisher.put(`${path}/${draft.id}/publication`, { stateToken: draft.stateToken, revisionId: draft.revisions[0]!.id });
  return { work, title, files };
}
