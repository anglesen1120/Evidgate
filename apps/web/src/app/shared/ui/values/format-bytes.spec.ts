import { formatBytes } from './format-bytes';

describe('formatBytes', () => {
  it('reads byte counts in bytes, KB and MB of the locale', () => {
    expect(formatBytes(1023, 'en')).toContain('1,023');
    expect(formatBytes(1, 'en')).toBe('1 byte');
    expect(formatBytes(18, 'en')).toBe('18 bytes');
    expect(formatBytes(1536, 'en')).toBe('1.5 kB');
    expect(formatBytes(10_485_760, 'vi')).toBe('10 MB');
  });
});
