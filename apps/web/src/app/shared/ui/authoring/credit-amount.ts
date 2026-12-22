const MICRO_PER_CREDIT = 1_000_000n;

/** Micro-credits as an exact decimal string: integer arithmetic only, so nothing is rounded. */
export function creditDecimal(micro: number): string {
  const value = BigInt(micro);
  const sign = value < 0n ? '-' : '';
  const magnitude = value < 0n ? -value : value;
  const fraction = (magnitude % MICRO_PER_CREDIT).toString().padStart(6, '0').replace(/0+$/, '');
  const whole = (magnitude / MICRO_PER_CREDIT).toString();
  return fraction === '' ? `${sign}${whole}` : `${sign}${whole}.${fraction}`;
}
