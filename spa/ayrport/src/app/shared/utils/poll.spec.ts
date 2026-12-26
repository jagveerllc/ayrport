import { HttpErrorResponse } from '@angular/common/http';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { poll } from './poll';

describe('poll', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  const options = { deadlineMs: 10_000, active: () => true };
  const ready = (value: string) => value === 'Ready';

  it('keeps reading through failed reads until the value is accepted', async () => {
    const read = vi
      .fn<() => Promise<string>>()
      .mockResolvedValueOnce('Processing')
      .mockRejectedValueOnce(new HttpErrorResponse({ status: 0 }))
      .mockRejectedValueOnce(new HttpErrorResponse({ status: 503 }))
      .mockResolvedValueOnce('Ready');
    const result = poll(read, ready, options);
    await vi.advanceTimersByTimeAsync(8000);
    await expect(result).resolves.toBe('Ready');
    expect(read).toHaveBeenCalledTimes(4);
  });

  it.each([401, 403, 404])('stops at a %i', async (status) => {
    const read = vi.fn(() => Promise.reject(new HttpErrorResponse({ status })));
    const result = expect(poll(read, ready, options)).rejects.toMatchObject({ status });
    await vi.advanceTimersByTimeAsync(10_000);
    await result;
    expect(read).toHaveBeenCalledTimes(1);
  });

  it('gives up at the deadline, and when it is no longer wanted', async () => {
    const read = vi.fn(() => Promise.resolve('Processing'));
    const late = poll(read, ready, options);
    await vi.advanceTimersByTimeAsync(12_000);
    await expect(late).resolves.toBeNull();
    expect(read).toHaveBeenCalledTimes(5);

    const stopped = poll(read, ready, { ...options, active: () => false });
    await vi.advanceTimersByTimeAsync(2000);
    await expect(stopped).resolves.toBeNull();
    expect(read).toHaveBeenCalledTimes(5);
  });
});
