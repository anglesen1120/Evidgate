/** A byte count in the unit a person reads it in: bytes, KB or MB (1024 based). */
export function formatBytes(bytes: number, locale: string): string {
  const unit = bytes < 1024 ? 'byte' : bytes < 1_048_576 ? 'kilobyte' : 'megabyte';
  const value = unit === 'byte' ? bytes : unit === 'kilobyte' ? bytes / 1024 : bytes / 1_048_576;
  return new Intl.NumberFormat(locale, {
    style: 'unit',
    unit,
    // The short form of a byte count has no plural ("18 byte").
    unitDisplay: unit === 'byte' ? 'long' : 'short',
    maximumFractionDigits: 1,
  }).format(value);
}
