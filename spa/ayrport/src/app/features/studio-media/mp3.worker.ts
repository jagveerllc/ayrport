import { Mp3Encoder } from '@breezystack/lamejs';

async function encode(file: File) {
  const header = new DataView(await file.slice(0, 44).arrayBuffer());
  const channels = header.getUint16(22, true),
    rate = header.getUint32(24, true);
  const frames = (file.size - 44) / (2 * channels);
  if (
    header.getUint32(0) !== 0x52494646 ||
    header.getUint32(8) !== 0x57415645 ||
    header.getUint32(36) !== 0x64617461 ||
    header.getUint16(20, true) !== 1 ||
    header.getUint16(34, true) !== 16 ||
    ![1, 2].includes(channels) ||
    ![44100, 48000].includes(rate) ||
    !Number.isInteger(frames) ||
    frames < rate / 10 ||
    frames > rate * 900
  ) {
    throw new Error('Expected a PCM mix between 0.1 and 900 seconds.');
  }
  const encoder = new Mp3Encoder(channels, rate, 192);
  const chunks: Uint8Array<ArrayBuffer>[] = [];
  // Read in blocks so a long mix doesn't need a second full copy of the PCM.
  const block = 1152 * 32;
  for (let start = 0; start < frames; start += block) {
    const length = Math.min(frames - start, block);
    const pcm = new DataView(
      await file
        .slice(44 + 2 * channels * start, 44 + 2 * channels * (start + length))
        .arrayBuffer()
    );
    const left = new Int16Array(length),
      right = channels === 2 ? new Int16Array(length) : undefined;
    for (let n = 0; n < length; n++) {
      left[n] = pcm.getInt16(n * channels * 2, true);
      if (right) right[n] = pcm.getInt16(n * 4 + 2, true);
    }
    chunks.push(new Uint8Array(encoder.encodeBuffer(left, right)));
  }
  chunks.push(new Uint8Array(encoder.flush()));
  // Constant-rate frames include trailing encoder padding. The processor counts it too.
  if (chunks.reduce((total, chunk) => total + chunk.byteLength, 0) > (192000 / 8) * 900)
    throw new RangeError('Shorten the mix slightly to fit 900 seconds including MP3 padding.');
  return new File(chunks, file.name.replace(/\.wav$/i, '') + '.mp3', { type: 'audio/mpeg' });
}

self.onmessage = ({ data }: MessageEvent<File>) => {
  void encode(data)
    .then((file) => self.postMessage(file))
    .catch((error) =>
      self.postMessage(
        error instanceof RangeError
          ? error.message
          : 'Could not encode this mix. Use 44.1 or 48 kHz PCM, 0.1–900 seconds.'
      )
    );
};
