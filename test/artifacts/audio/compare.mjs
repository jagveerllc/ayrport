// Developer-only experiment. Supply a new local directory to receive the two
// renders. Never load a .csd, options, or instruments from an uploaded work.
import { execFileSync } from 'node:child_process';
import { mkdir, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

export async function compare(page, directory) {
  await mkdir(directory);
  const { audio, events } = await page.evaluate(async () => ({
    audio: Array.from(new Uint8Array(await wav(await render('mix')).arrayBuffer())),
    events: tracks.flatMap((track, i) => track.notes.flatMap((note, n) =>
      note ? [[n * step, step, frequency(track.pitches[note - 1]), i]] : [])),
  }));
  const lines = events.map(event => {
    if (event.length !== 4 || !event.every(Number.isFinite)) throw Error('Invalid event');
    return 'i1 ' + event.join(' ');
  });
  const csd = `<CsoundSynthesizer>
<CsOptions>
-d -W -s
</CsOptions>
<CsInstruments>
sr = 44100
ksmps = 1
nchnls = 1
0dbfs = 1
instr 1
  aEnvelope transeg 0, 0.009, 0, 0.22, p3*0.92-0.009, -5.4, 0.001, p3*0.08, 0, 0
  aTone oscili 1, p4, 1
  if p5 == 1 then
    aTone vco2 1, p4, 12
  endif
  out aEnvelope * aTone
endin
</CsInstruments>
<CsScore>
f1 0 16384 10 1
f0 4.44444444444444
${lines.join('\n')}
e
</CsScore>
</CsoundSynthesizer>
`;
  await writeFile(join(directory, 'web.wav'), Buffer.from(audio));
  await writeFile(join(directory, 'pulse.csd'), csd);
  execFileSync('csound', ['-o', 'candidate.wav', 'pulse.csd'], { cwd: directory, stdio: 'inherit' });
}
