// Replay the pre-Create contracts. These fixtures deliberately bypass new editors and templates.
import { expect, test } from '@playwright/test';
import { team } from '../../lib/accounts.ts';
import { Api, type Launch } from '../../lib/api.ts';
import { Assistant, type ToolResult } from '../../lib/assistant.ts';
import { gameFile, redeem, ticketOf } from '../../lib/delivery.ts';
import { unique } from '../../lib/games.ts';
import { screenshot } from '../../lib/images.ts';
import { spend } from '../../lib/pace.ts';
import { uploadTrack, wav } from '../../lib/works.ts';
import { unzip, zip } from '../../lib/zip.ts';

const owner = new Api('publisher');
const member = new Api('member');
const viewer = new Api('viewer');
const visitor = new Api();

async function editionOf(kind: 'poem' | 'image' | 'track', workspace: string, id: string) {
  if (kind === 'poem') return { text: 'A bell\n\n  in the fog', direction: 'ltr', excerpt: 'A bell' };
  if (kind === 'image') {
    const image = await owner.media(workspace, id, { file: screenshot(), kind: 'illustration', altText: 'Blue sky' });
    expect(image.status).toBe('Ready');
    return { mediaIds: [image.id], allowDownload: true };
  }
  await spend('media');
  const audio = await uploadTrack(owner, workspace, id, wav(6));
  expect(audio.status).toBe('Ready');
  return { audioId: audio.id, lyrics: 'A steady tone.' };
}

for (const kind of ['game', 'story', 'poem', 'image', 'track'] as const) {
  test(`${kind} preserves private versions, delivery and editor exports after withdrawal`, async () => {
    const { id: workspace } = await team(`legacy-${kind}`, 'Compatibility', owner.name, { member: 'Member', viewer: 'Viewer' });
    const base = `/workspaces/${workspace}/games`;
    const { id } = await owner.post<{ id: string }>(base, {
      title: unique(`Legacy ${kind}`), slug: unique(`legacy-${kind}`), description: 'Legacy release.', kind,
    });
    const studio = `${base}/${id}`;
    const page = kind === 'game' ? `/games/${id}` : kind === 'story' ? `/stories/${id}` : `/works/${id}`;
    const html = `<!doctype html><title>Legacy ${kind}</title><p>The bell rings.</p>`;
    const edition = kind === 'game' || kind === 'story' ? null : await editionOf(kind, workspace, id);
    let releaseId: string;
    if (edition) {
      await spend('media', 2);
      expect((await viewer.call('POST', `${studio}/editions`, edition)).status).toBe(404);
      releaseId = (await owner.post<{ releaseId: string }>(`${studio}/editions`, edition)).releaseId;
    } else {
      // Plain HTML ZIPs predate the optional game manifest and official story reader.
      const build = zip([{ name: 'index.html', data: html }]);
      expect((await viewer.call('POST', `${studio}/uploads`, build)).status).toBe(403);
      const upload = await owner.upload(workspace, id, build);
      expect(upload.status, upload.errorCode ?? '').toBe('Ready');
      releaseId = upload.releaseId!;
    }
    expect(releaseId).toBeTruthy();
    expect(await member.game(workspace, id)).toMatchObject({ audience: 'Private', isPublished: false, activeReleaseId: releaseId });
    expect((await owner.releases(workspace, id)).map((r) => r.id)).toEqual([releaseId]);
    expect((await visitor.call('GET', page)).status).toBe(404);

    async function replay(api: Api, preview: boolean) {
      if (edition) {
        const path = preview ? `${page}?preview=true&releaseId=${releaseId}` : page;
        if (preview) expect((await viewer.call('GET', path)).status).toBe(404);
        const work = await api.get<{ images: { fullUrl: string }[]; audioUrl: string | null }>(path);
        expect(work).toMatchObject({ releaseId, edition });
        const asset = work.audioUrl ?? work.images[0]?.fullUrl;
        if (kind !== 'poem') {
          expect(asset).toBeTruthy();
          const route = asset!.replace(/^\/api/, '');
          expect((await api.download(route)).status).toBe(200);
          if (preview) expect((await viewer.download(route)).status).toBe(404);
        }
      } else {
        const path = `${page}/launch${preview ? `?preview=true&release=${releaseId}` : ''}`;
        if (kind === 'story') await spend('launch', preview ? 2 : 1);
        if (preview) expect((await viewer.call('POST', path)).status).toBe(404);
        const ticket = ticketOf(await api.post<Launch>(path));
        const session = await redeem(ticket);
        expect(session.status).toBe(204);
        expect((await gameFile(ticket.host, '/index.html', { cookie: session.cookie })).text).toBe(html);
      }
    }

    await replay(member, true);
    await owner.updateGame(workspace, id, { audience: 'Public' });
    expect((await visitor.call('GET', page)).status).toBe(404);
    expect((await viewer.call('PUT', `${studio}/publication`, { published: true })).status).toBe(404);
    expect((await owner.setPublished(workspace, id, true)).isPublished).toBe(true);
    await replay(visitor, false);
    await owner.setPublished(workspace, id, false);
    expect((await visitor.call('GET', page)).status).toBe(404);

    const path = edition ? `${studio}/editions/${releaseId}/export` : `${studio}/releases/${releaseId}/package`;
    expect((await viewer.download(path)).status).toBe(404);
    const file = await member.download(path);
    expect(file.status).toBe(200);
    expect(file.headers.get('cache-control')).toContain('no-store');
    expect(file.headers.get('content-disposition')).toMatch(/^attachment/);
    if (edition) {
      expect(JSON.parse(file.body.toString())).toMatchObject({ kind, releaseId, edition: { schemaVersion: 1, ...edition } });
    } else {
      expect(unzip(file.body).get('index.html')?.toString()).toBe(html);
    }
  });
}

test('a read-only MCP connection cannot invoke cached save or publication tools', async () => {
  const reader = await Assistant.of(owner, ['ayrport.read']);
  const { tools } = await reader.send<{ tools: { name: string }[] }>('tools/list', {});
  const names = tools.map((tool) => tool.name);
  expect(names).toContain('ayrport_context');
  for (const name of ['ayrport_save_game', 'ayrport_save_story', 'ayrport_save_poem', 'ayrport_save_graphic', 'ayrport_save_track', 'ayrport_publish']) {
    expect(names).not.toContain(name);
    const refusal = await reader.send<ToolResult<unknown>>('tools/call', { name, arguments: {} });
    expect(refusal.isError).toBe(true);
    expect(refusal.content[0]?.text).toContain('unavailable to this connection');
  }
});
