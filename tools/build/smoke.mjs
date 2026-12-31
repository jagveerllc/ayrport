// SPDX-License-Identifier: Apache-2.0
import { createRequire } from 'node:module';
import { readFile, writeFile } from 'node:fs/promises';
import { join, extname } from 'node:path';
import { performance } from 'node:perf_hooks';
import { pathToFileURL } from 'node:url';

const require = createRequire(new URL('../../test/e2e/package.json', import.meta.url));
const {chromium} = require('playwright');
const types = {
  '.html': 'text/html', '.js':'text/javascript', '.mjs':'text/javascript',
  '.wasm':'application/wasm', '.css':'text/css', '.svg':'image/svg+xml',
  '.webp':'image/webp', '.png':'image/png', '.jpg':'image/jpeg', '.jpeg':'image/jpeg',
  '.json':'application/json', '.mp3':'audio/mpeg', '.mp4':'video/mp4', '.webm':'video/webm',
  '.wav':'audio/wav', '.ogg':'audio/ogg', '.woff2':'font/woff2', '.vtt':'text/vtt'
};
const origin='https://local.invalid';
const policy="default-src 'self' data: blob:; script-src 'self' 'unsafe-inline' 'wasm-unsafe-eval'; style-src 'self' 'unsafe-inline'; connect-src 'self' blob: data:; worker-src 'self' blob:; frame-src 'none'; base-uri 'none'; object-src 'none'; form-action 'none'";

export async function smoke(input, check) {
  const browser = await chromium.launch({
    executablePath: process.env.BROWSER_EXECUTABLE,
    chromiumSandbox: true,
    args:['--enable-unsafe-swiftshader', '--disable-background-networking'],
  });
  try {
    const context=await browser.newContext({serviceWorkers:'block'});
    const page=await context.newPage();
    let failed=false;
    page.on('pageerror',()=>{failed=true;});
    await context.route('**/*', async route=>{
      const url=new URL(route.request().url());
      const path=decodeURIComponent(url.pathname).slice(1);
      if (url.origin!==origin || !path.split('/').every(p=>/^[^.<>:"|?*\\#%][^<>:"|?*\\#%]*$/.test(p))) {
        failed=true;
        return route.abort();
      }
      try {
        const body=await readFile(join(input,path));
        await route.fulfill({body, contentType:types[extname(path)] ?? 'application/octet-stream',
          headers:{'content-security-policy':policy, 'x-content-type-options':'nosniff'}});
      } catch {
        failed=true;
        await route.abort();
      }
    });
    const start=performance.now();
    await page.goto(origin+'/index.html',{waitUntil:'networkidle',timeout:30000});
    const readyMs=Math.round(performance.now()-start);
    if (check) await check(page);
    if (failed || page.url()!==origin+'/index.html' || !await page.locator('body').isVisible())
      throw new Error('Playback did not complete normally.');
    return {status:'loaded',readyMs};
  } finally { await browser.close(); }
}

if (process.argv[1] && pathToFileURL(process.argv[1]).href === import.meta.url) {
  const result=await smoke(process.argv[2]);
  await writeFile(join(process.argv[3],'smoke.json'),JSON.stringify(result)+'\n',{flag:'wx'});
}
