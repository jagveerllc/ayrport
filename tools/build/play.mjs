// SPDX-License-Identifier: Apache-2.0
// Plays a work as the format's `ayrport test` does, on a computer's screen and on a phone's at the same time. /input has the work in work/
// and what is asked for in test.json: { "route": [steps] or null, "seconds": how long it is tried without a route }.
import { createRequire } from 'node:module';
import { readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';

const require = createRequire(new URL('../../spa/ayrport/package.json', import.meta.url));
const { Tester, openWork, readRoute } = await import(pathToFileURL(require.resolve('ayrport-command/test')));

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
const phone = work.contents.display?.layout === 'wide' ? 'sideways' : 'phone';
await work.close();

const tester = await Tester.open({ browser: process.env.BROWSER_EXECUTABLE });
try {
  const reports = await Promise.all(
    ['wide', phone].map((screen) =>
      tester.test(folder, { screens: [screen], previews: true, toTheEnd: true, seconds: order.seconds, ...(steps && { route: steps }) }),
    ),
  );
  const runs = reports.flatMap((report) => report.runs);
  if (mistake) for (const run of runs) if (!run.preview && run.played === 'alone') run.problems.push({ kind: 'step', severity: 'error', text: mistake, at: 0, times: 1 });
  await writeFile(join(output, 'report.json'), JSON.stringify({ ...reports[0], ok: runs.every((run) => run.ok) && !mistake, runs }), { flag: 'wx' });
} finally {
  await tester.close();
}
