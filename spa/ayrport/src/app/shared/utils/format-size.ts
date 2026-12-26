import { formatNumber } from '@jagveerllc/platform/i18n';

export const MIB = 1048576;

/** "12.4 MiB", or GiB from 1,024 MiB on: the units that plans use. */
export function formatSize(bytes: number): string {
  const [value, unit] = bytes < 1024 * MIB ? [bytes / MIB, 'MiB'] : [bytes / (1024 * MIB), 'GiB'];
  return `${formatNumber(value, { maximumFractionDigits: 1 })} ${unit}`;
}
