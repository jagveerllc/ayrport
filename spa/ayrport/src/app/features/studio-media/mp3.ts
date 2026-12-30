/** Encode privately, off the editor thread. Only our rendered PCM mixes go through here. */
export async function mp3(wav: File): Promise<File> {
  const worker = new Worker(new URL('./mp3.worker', import.meta.url), { type: 'module' });
  try {
    return await new Promise<File>((resolve, reject) => {
      worker.onmessage = ({ data }: MessageEvent<File | string>) =>
        typeof data === 'string' ? reject(new Error(data)) : resolve(data);
      worker.onerror = () =>
        reject(new Error('MP3 encoding failed. Keep the WAV mix or try a shorter section.'));
      worker.postMessage(wav);
    });
  } finally {
    worker.terminate();
  }
}
