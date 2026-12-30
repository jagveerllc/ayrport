import { createHash } from 'node:crypto';
import { readdirSync, readFileSync } from 'node:fs';
import { join, relative } from 'node:path';
import { fileURLToPath } from 'node:url';
import { test } from 'node:test';
import assert from 'node:assert/strict';

const root = fileURLToPath(new URL('../../', import.meta.url));
const manifest = JSON.parse(readFileSync(new URL('starters.json', import.meta.url), 'utf8'));

// Recheck both the editable content and its notices when a starter changes.
// Include relative paths and lengths so that a rename also requires review.
function digest(dir) {
  const hash = createHash('sha256');
  const visit = path => {
    for (const entry of readdirSync(path, {withFileTypes: true}).sort((a, b) => a.name < b.name ? -1 : 1)) {
      const file = join(path, entry.name);
      if (file === join(root, 'examples/web-game/dist') && entry.isDirectory()) continue;
      if (entry.isDirectory()) visit(file);
      else {
        assert.ok(entry.isFile(), file);
        const bytes = readFileSync(file);
        hash.update(JSON.stringify([relative(dir, file).replaceAll('\\', '/'), bytes.length])).update(bytes);
      }
    }
  };
  visit(dir);
  return hash.digest('hex');
}

test('bundled starter content and license notices match the reviewed inventory', () => {
  const folder = 'sdk/stories/templates';
  assert.deepEqual(readdirSync(join(root, folder)).sort(), manifest.starters
    .filter(s => s.path.startsWith(folder + '/')).map(s => s.path.slice(folder.length + 1)).sort());
  assert.equal(manifest.starters.filter(s => s.path === 'examples/web-game').length, 1);
  for (const kit of ['lantern', 'ember']) {
    assert.equal(manifest.starters.filter(s => s.path === 'sdk/' + kit).length, 1, kit);
  }
  for (const item of manifest.starters) {
    assert.equal(item.license, 'Apache-2.0');
    assert.ok(item.revision > 0);
    assert.equal(digest(join(root, item.path)), item.sha256, item.path + ' requires a new inventory revision');
  }
  assert.deepEqual(manifest.notices.map(n => n.path).sort(), [
    'examples/LICENSE', 'sdk/LICENSE', 'sdk/NOTICE',
    'sdk/stories/reader/fonts/cormorant-garamond-OFL.txt',
    'sdk/stories/reader/fonts/source-serif-4-OFL.txt',
  ]);
  for (const {path, license, sha256} of manifest.notices) {
    const contents = readFileSync(join(root, path));
    assert.ok(contents.toString().includes(license), path);
    assert.equal(createHash('sha256').update(contents).digest('hex'), sha256, path);
  }
});
