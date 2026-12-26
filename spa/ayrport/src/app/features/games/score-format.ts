import { formatNumber } from '@jagveerllc/platform/i18n';
/** How a board ranks its scores: higher wins (points) or lower wins (times, strokes). */
export type BoardOrder = 'descending' | 'ascending';

/** How a board's integer scores read: as they are, as milliseconds, or over 10^decimals. */
export type BoardFormat = 'integer' | 'time' | 'decimal';

export interface BoardDisplay {
  format: BoardFormat;
  decimals: number;
}

export const MAX_BOARD_DECIMALS = 4;

function pad(n: number, width: number): string {
  return String(n).padStart(width, '0');
}

/**
 * A score as its board shows it: `integer` 12,345; `time` (milliseconds) 1:23.456 or 1:02:03.456; `decimal` the
 * integer over 10^decimals, 12.34. Exact for every score a board keeps (at most 10^12 in size).
 */
export function formatScore(score: number, board: BoardDisplay): string {
  const sign = score < 0 ? '−' : '';
  const abs = Math.abs(Math.trunc(score));
  switch (board.format) {
    case 'time': {
      const ms = abs % 1000;
      const seconds = Math.floor(abs / 1000) % 60;
      const minutes = Math.floor(abs / 60_000) % 60;
      const hours = Math.floor(abs / 3_600_000);
      return hours > 0
        ? `${sign}${formatNumber(hours)}:${pad(minutes, 2)}:${pad(seconds, 2)}.${pad(ms, 3)}`
        : `${sign}${minutes}:${pad(seconds, 2)}.${pad(ms, 3)}`;
    }
    case 'decimal': {
      const places = Math.min(Math.max(Math.trunc(board.decimals), 1), MAX_BOARD_DECIMALS);
      const digits = { minimumFractionDigits: places, maximumFractionDigits: places };
      return sign + formatNumber(abs / 10 ** places, digits);
    }
    default:
      return `${sign}${formatNumber(abs)}`;
  }
}

/** "Higher wins" or "Lower wins". */
export function orderLabel(order: BoardOrder): string {
  return order === 'ascending' ? 'Lower wins' : 'Higher wins';
}

/** "Points", "Time" or "Decimal (2 places)". */
export function formatLabel(board: BoardDisplay): string {
  switch (board.format) {
    case 'time':
      return 'Time';
    case 'decimal':
      return `Decimal (${board.decimals} ${board.decimals === 1 ? 'place' : 'places'})`;
    default:
      return 'Points';
  }
}
