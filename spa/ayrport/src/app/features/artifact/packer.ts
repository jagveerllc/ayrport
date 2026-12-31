import { Injectable } from '@angular/core';
import { StudioProblem } from './problem';
import type { Answer, Jobs } from './packing.worker';

/**
 * Reads, checks and packs works beside the page, so that it stays usable meanwhile. Each job has a worker of its own, which gives
 * back its memory when it is done.
 */
@Injectable({ providedIn: 'root' })
export class Packer {
  run<J extends keyof Jobs>(job: J, ...args: Parameters<Jobs[J]>): ReturnType<Jobs[J]> {
    const worker = new Worker(new URL('./packing.worker', import.meta.url), { type: 'module' });
    return new Promise((resolve, reject) => {
      worker.onmessage = ({ data }: MessageEvent<Answer>) => {
        if ('refused' in data) reject(new StudioProblem(data.refused));
        else resolve(data.value);
      };
      worker.onerror = (event) => {
        event.preventDefault();
        reject(
          new StudioProblem(
            'This browser couldn’t read the files. They may be too large for its memory.'
          )
        );
      };
      worker.postMessage({ job, args });
    }).finally(() => worker.terminate()) as ReturnType<Jobs[J]>;
  }
}
