import {
  checkFiles,
  cleanFiles,
  openFile,
  openFolder,
  openTemplate,
  packFiles,
  readFiles,
  withBuild,
} from './packing';
import { StudioProblem } from './problem';

/** What the page asks for: the name of the function and what it takes. The answer is what that gives. */
const jobs = {
  checkFiles,
  cleanFiles,
  openFile,
  openFolder,
  openTemplate,
  packFiles,
  readFiles,
  withBuild,
};
export type Jobs = typeof jobs;
export type Answer = { value: unknown } | { refused: string };

const page = self as unknown as {
  onmessage: (event: MessageEvent<{ job: keyof Jobs; args: never[] }>) => void;
  postMessage(answer: Answer): void;
};
page.onmessage = async ({ data: { job, args } }) => {
  try {
    const run = jobs[job] as (...args: never[]) => Promise<unknown>;
    page.postMessage({ value: await run(...args) });
  } catch (error) {
    if (!(error instanceof StudioProblem)) throw error;
    page.postMessage({ refused: error.message });
  }
};
