// Only used by the trusted unit test of fixtures/web. The browser job plays works with play.mjs.
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { join } from 'node:path';
import { readFile } from 'node:fs/promises';

const require = createRequire(new URL('../../spa/ayrport/package.json', import.meta.url));
const {chromium} = require('playwright-core');
const browser=await chromium.launch({executablePath:process.env.BROWSER_EXECUTABLE});
try {
  const requests=[];
  const page=await browser.newPage();
  await page.route('**/*', async route=>{
    const url=new URL(route.request().url());
    const match=/^\/(index\.html|assets\/[a-zA-Z0-9_-]+\.js)$/.exec(url.pathname);
    if (!match || url.origin!=='https://demo.invalid') return route.abort();
    requests.push(url.pathname);
    return route.fulfill({
      body:await readFile(join(process.argv[2],match[1])),
      contentType:match[1]==='index.html'?'text/html':'text/javascript',
    });
  });
  await page.goto('https://demo.invalid/index.html');
  const lazy=()=>requests.filter(path=>path.startsWith('/assets/tide-')).length;
  assert.equal(lazy(),0);
  await page.getByText('Watch the sunrise').click();
  await page.getByText('Watch the sunset').click();
  assert.equal(lazy(),1);
} finally {await browser.close();}
