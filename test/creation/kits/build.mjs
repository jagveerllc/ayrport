// Node 24. Compile the exact editor code, in memory, against the production assets.
import { strict as assert } from 'node:assert';
import { createRequire } from 'node:module';
import { readFile,writeFile } from 'node:fs/promises';
import { fileURLToPath } from 'node:url';
import { createHash } from 'node:crypto';
import './check-pins.mjs';

const spa = new URL('../../../spa/ayrport/',import.meta.url);
const require = createRequire(new URL('package.json',spa));
const { build } = require('esbuild');
const { unzipSync } = require('fflate');
const editor = fileURLToPath(new URL('src/app/features/game-designer/',spa));
const result=await build({
  bundle:true, format:'esm',write:false,
  stdin:{contents:"export * from './lantern';export * from './kit-package'",resolveDir:editor, loader:'ts'}
});
const {kitPackage,starter,challenge}=await import('data:text/javascript;base64,'+Buffer.from(result.outputFiles[0].contents).toString('base64'));

let tamper = false;
globalThis.fetch = async(url,options)=>{
  assert.equal(options.credentials,'omit');
  assert.equal(options.redirect,'error');
  assert.match(url,/^\/(studio-kit\/v1\/[a-zA-Z.]+|sdk\/ayrport\.v2\.js)$/);
  return new Response(tamper ? 'other' : await readFile(new URL('public'+url,spa)));
};
const pack=async(data,include=true)=>new Uint8Array(await (await kitPackage(data,include)).arrayBuffer());
const project=starter();
const zip=await pack(project);
const reversed = JSON.parse(JSON.stringify(project,(_,v)=>v && typeof v==='object'&&!Array.isArray(v)?Object.fromEntries(Object.entries(v).reverse()):v));
assert.deepEqual(await pack(reversed),zip,'noncanonical ZIP');
const files=unzipSync(zip);
const text=f=>new TextDecoder().decode(f);
assert.deepEqual(Object.keys(files).sort(),['LICENSE.txt','NOTICE.txt','ayrport-game.json','ayrport.v2.js','index.html','launch.js','runtime.js']);
assert.equal(JSON.parse(text(files['ayrport-game.json'])).gamelets[0].slug,project.challenge.slug);
assert.equal(JSON.parse(text(unzipSync(await pack(project,false))['ayrport-game.json'])).gamelets,undefined);
assert.equal(challenge(project).levels.length,1);
const special=structuredClone(project);
special.levels[0].hint='</script><script>throw Error(1)</script>$&';
assert.ok(!text(unzipSync(await pack(special))['index.html']).includes('throw Error(1)</script>'));
await assert.rejects(pack({...project,secret:'private'}));
tamper = true;
await assert.rejects(pack(project), /game kit changed/);
console.log('Verified deterministic ZIP, challenge, code isolation and version checks',createHash('sha256').update(zip).digest('hex'));
if(process.argv[2]){
  await writeFile(process.argv[2],zip);
  await writeFile(process.argv[2]+'.json',JSON.stringify(project));
}
