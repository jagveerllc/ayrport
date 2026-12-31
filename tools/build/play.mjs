// SPDX-License-Identifier: Apache-2.0
// Plays a work as the format's `ayrport test` does, on a computer's screen and on a phone's at the same time. /input has the work in work/
// and what is asked for in test.json: { "route": [steps] or null, "seconds": how long it is tried without a route }.
import { createRequire } from 'node:module';
import { readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';

const require = createRequire(new URL('../../spa/ayrport/package.json', import.meta.url));
const { Tester, openWork, readRoute } = await import(pathToFileURL(require.resolve('ayrport-command/test')));

/** Seconds for everything, which is less than run.py waits, and for the work without its previews. */
const ALL = 150, WHOLE = 100;
const left = () => ALL - process.uptime();

const [, , input, output] = process.argv;
const folder = join(input, 'work');
const order = JSON.parse(await readFile(join(input, 'test.json'), 'utf8'));

let steps, mistake;
try {
  steps = order.route ? readRoute(order.route) : undefined;
} catch (error) {
  mistake = `source/route.json can't be read: ${error.message}`;
}
const work = await openWork(folder);
const screens = ['wide', work.contents.display?.layout === 'wide' ? 'sideways' : 'phone'];
const previews = work.contents.previews ?? [];
await work.close();

/** What was played on each screen, in a browser that closes when the time is over. */
async function play(options, seconds, preview = null) {
  const tester = await Tester.open({ browser: process.env.BROWSER_EXECUTABLE });
  let timer;
  const late = new Promise((done) => (timer = setTimeout(done, seconds * 1000)));
  try {
    const runs = screens.map((screen) => {
      const test = tester.test(folder, { screens: [screen], toTheEnd: true, ...options }).then((report) => report.runs);
      test.catch(() => {});
      return Promise.race([test, late.then(() => [{ screen, preview, played: 'alone', started: true, problems: [
        { kind: 'time', severity: 'error', text: `It isn't at its end after ${Math.round(seconds)} seconds${preview ? ', in which the test pressed what it found' : ''}.` }] }])]);
    });
    return (await Promise.all(runs)).flat();
  } finally {
    clearTimeout(timer);
    await tester.close();
  }
}

const runs = await play({ seconds: order.seconds, ...(steps && { route: steps }) }, WHOLE);
if (mistake) for (const run of runs) if (run.played === 'alone') run.problems.push({ kind: 'step', severity: 'error', text: mistake });
for (const { id, seconds } of previews) {
  // One that there is no time for is left out.
  const most = seconds * 1.5 + 10;
  if (left() >= most) runs.push(...(await play({ previews: [id], onlyPreviews: true }, most, id)));
}
await writeFile(join(output, 'report.json'), JSON.stringify({ runs }), { flag: 'wx' });
