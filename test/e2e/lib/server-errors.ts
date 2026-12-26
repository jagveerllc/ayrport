// Runs once after every scenario (playwright.config.ts): an error in the server's log fails the run. It is how a
// background job that no request waits for shows that it doesn't work.
import { serverErrors } from './stack.ts';

export default function (): void {
  const errors = serverErrors();
  if (errors.length) throw new Error(`The server logged ${errors.length} error(s):\n\n${[...new Set(errors)].slice(0, 10).join('\n\n')}`);
}
