import { formatNumber } from '@jagveerllc/platform/i18n';

/** "4.2 seconds", "1 day" or, `narrow`, "4.2s": the browser knows the plurals of every language. */
export function formatDuration(
  value: number,
  unit: 'second' | 'minute' | 'day',
  unitDisplay: 'long' | 'short' | 'narrow' = 'long'
): string {
  return formatNumber(value, { style: 'unit', unit, unitDisplay });
}
