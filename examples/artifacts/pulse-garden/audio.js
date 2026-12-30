// Render the same samples for audition and export. The loop is aligned to a
// whole number of frames, so a long performance doesn't drift from the display.
const rate = 44100;
const frames = Math.round(16 * 30 / 108 * rate);
const step = frames / rate / 16;

function frequency(pitch) {
  const semitones = { C: 0, D: 2, E: 4, G: 7, A: 9 };
  return 440 * 2 ** ((12 * (Number(pitch[1]) - 4) + semitones[pitch[0]] - 9) / 12);
}

async function render(stem, recording) {
  const context = new OfflineAudioContext(1, frames, rate);
  for (const track of tracks) {
    if (stem !== 'mix' && stem !== track.id) continue;
    track.notes.forEach((note, index) => {
      if (!note) return;
      const start = index * step;
      const wave = context.createOscillator();
      wave.type = track.tone;
      wave.frequency.value = frequency(track.pitches[note - 1]);
      const level = context.createGain();
      level.gain.setValueAtTime(0, start);
      level.gain.linearRampToValueAtTime(0.22, start + 0.009);
      level.gain.exponentialRampToValueAtTime(0.001, start + step * 0.92);
      level.gain.linearRampToValueAtTime(0, start + step);
      wave.connect(level).connect(context.destination);
      wave.start(start);
      wave.stop(start + step);
    });
  }
  if (recording && (stem === 'mix' || stem === 'clip')) {
    const source = context.createBufferSource();
    source.buffer = recording;
    const level = context.createGain();
    const end = Math.min(recording.duration, frames / rate);
    const fade = Math.min(0.008, end / 3);
    level.gain.setValueAtTime(0, 0);
    level.gain.linearRampToValueAtTime(0.48, fade);
    level.gain.setValueAtTime(0.48, end - fade);
    level.gain.linearRampToValueAtTime(0, end);
    source.connect(level).connect(context.destination);
    source.start(0);
  }
  return context.startRendering();
}

function wav(buffer) {
  const pcm = buffer.getChannelData(0);
  const bytes = new DataView(new ArrayBuffer(44 + pcm.length * 2));
  function tag(offset, text) {
    for (let i = 0; i < text.length; i++) bytes.setUint8(offset + i, text.charCodeAt(i));
  }
  tag(0, 'RIFF');
  bytes.setUint32(4, bytes.byteLength - 8, true);
  tag(8, 'WAVEfmt ');
  bytes.setUint32(16, 16, true);
  bytes.setUint16(20, 1, true);
  bytes.setUint16(22, 1, true);
  bytes.setUint32(24, buffer.sampleRate, true);
  bytes.setUint32(28, buffer.sampleRate * 2, true);
  bytes.setUint16(32, 2, true);
  bytes.setUint16(34, 16, true);
  tag(36, 'data');
  bytes.setUint32(40, pcm.length * 2, true);
  pcm.forEach((sample, i) => {
    bytes.setInt16(44 + i * 2, Math.round(32767 * Math.max(-1, Math.min(1, sample))), true);
  });
  return new Blob([bytes], { type: 'audio/wav' });
}
