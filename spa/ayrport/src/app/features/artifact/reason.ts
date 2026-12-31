import { errorMessage } from '@jagveerllc/platform/http';
import { StudioProblem } from './problem';

/** What to say about an error: our own sentence, or the server's. */
export const reasonOf = (error: unknown): string =>
  error instanceof StudioProblem ? error.message : errorMessage(error);
