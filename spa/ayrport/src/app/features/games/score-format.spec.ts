import { describe, expect, it } from 'vitest';
import { formatLabel, formatScore, orderLabel } from './score-format';

describe('formatScore', () => {
  it('groups integers', () => {
    expect(formatScore(1_234_567, { format: 'integer', decimals: 0 })).toBe('1,234,567');
    expect(formatScore(-42, { format: 'integer', decimals: 0 })).toBe('−42');
    expect(formatScore(0, { format: 'integer', decimals: 0 })).toBe('0');
  });

  it('reads milliseconds as a time', () => {
    const time = { format: 'time', decimals: 0 } as const;
    expect(formatScore(0, time)).toBe('0:00.000');
    expect(formatScore(83_456, time)).toBe('1:23.456');
    expect(formatScore(59_999, time)).toBe('0:59.999');
    expect(formatScore(3_723_004, time)).toBe('1:02:03.004');
    expect(formatScore(-1_500, time)).toBe('−0:01.500');
    expect(formatScore(1_000_000_000_000, time)).toBe('277,777:46:40.000');
  });

  it('divides decimals exactly', () => {
    expect(formatScore(1234, { format: 'decimal', decimals: 2 })).toBe('12.34');
    expect(formatScore(5, { format: 'decimal', decimals: 3 })).toBe('0.005');
    expect(formatScore(-1_000_000_000_000, { format: 'decimal', decimals: 4 })).toBe(
      '−100,000,000.0000'
    );
    expect(formatScore(7, { format: 'decimal', decimals: 9 })).toBe('0.0007');
  });

  it('labels orders and formats', () => {
    expect(orderLabel('ascending')).toBe('Lower wins');
    expect(orderLabel('descending')).toBe('Higher wins');
    expect(formatLabel({ format: 'decimal', decimals: 1 })).toBe('Decimal (1 place)');
    expect(formatLabel({ format: 'time', decimals: 0 })).toBe('Time');
    expect(formatLabel({ format: 'integer', decimals: 0 })).toBe('Points');
  });
});
