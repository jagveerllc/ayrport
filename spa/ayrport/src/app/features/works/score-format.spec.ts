import { describe, expect, it } from 'vitest';
import { formatScore } from './score-format';

describe('formatScore', () => {
  it('groups whole numbers', () => {
    expect(formatScore(1_234_567, { format: 'number' })).toBe('1,234,567');
    expect(formatScore(-42, { format: 'number', decimals: 0 })).toBe('−42');
    expect(formatScore(0, { format: 'number' })).toBe('0');
  });

  it('puts the point where the board says', () => {
    expect(formatScore(1234, { format: 'number', decimals: 2 })).toBe('12.34');
    expect(formatScore(5, { format: 'number', decimals: 3 })).toBe('0.005');
    expect(formatScore(-1_000_000_000_000, { format: 'number', decimals: 4 })).toBe(
      '−100,000,000.0000'
    );
  });

  it('reads milliseconds as a time', () => {
    const time = { format: 'time' } as const;
    expect(formatScore(0, time)).toBe('0:00.000');
    expect(formatScore(83_456, time)).toBe('1:23.456');
    expect(formatScore(59_999, time)).toBe('0:59.999');
    expect(formatScore(3_723_004, time)).toBe('1:02:03.004');
    expect(formatScore(-1_500, time)).toBe('−0:01.500');
    expect(formatScore(1_000_000_000_000, time)).toBe('277,777:46:40.000');
  });
});
