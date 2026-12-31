import { formatNumber } from '@jagveerllc/platform/i18n';

/** Which score of a board is better. */
export type BoardOrder = 'highest' | 'lowest';

/** How a board's whole numbers read: with `decimals` digits after the point, or as milliseconds. */
export interface BoardDisplay {
  format: 'number' | 'time';
  decimals?: number;
}

const pad = (n: number, width: number) => String(n).padStart(width, '0');

/** A score as its board shows it: 12,345 or 12.34 as a number, 1:23.456 or 1:02:03.456 as a time. */
export function formatScore(score: number, { format, decimals = 0 }: BoardDisplay): string {
  const sign = score < 0 ? '−' : '';
  const size = Math.abs(Math.trunc(score));
  if (format === 'number') {
    const digits = { minimumFractionDigits: decimals, maximumFractionDigits: decimals };
    return sign + formatNumber(size / 10 ** decimals, digits);
  }
  const ms = pad(size % 1000, 3);
  const seconds = pad(Math.floor(size / 1000) % 60, 2);
  const minutes = Math.floor(size / 60_000) % 60;
  const hours = Math.floor(size / 3_600_000);
  return hours > 0
    ? `${sign}${formatNumber(hours)}:${pad(minutes, 2)}:${seconds}.${ms}`
    : `${sign}${minutes}:${seconds}.${ms}`;
}
