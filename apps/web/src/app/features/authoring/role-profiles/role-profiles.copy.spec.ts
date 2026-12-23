import { reasonMessage, ROLE_PROFILE_REASONS } from './role-profiles.copy';

/** Every `details[].reason` the role profile routes document. */
const SERVED_REASONS = [
  'required',
  'invalid',
  'too_long',
  'invalid_text',
  'secret_value_detected',
  'duplicate',
  'not_allowed_value',
  'unknown_field',
  'profile_quota_exceeded',
];

describe('role profile refusal copy', () => {
  it.each(SERVED_REASONS)('explains %s in both languages', (reason) => {
    expect(ROLE_PROFILE_REASONS[reason]?.en).toBeTruthy();
    expect(ROLE_PROFILE_REASONS[reason]?.vi).toBeTruthy();
    expect(reasonMessage(reason, 'vi')).not.toBe(reasonMessage(reason, 'en'));
  });

  it('never shows an unknown server word as copy', () => {
    for (const locale of ['en', 'vi'] as const) {
      expect(reasonMessage('brand_new_reason', locale)).not.toContain('brand_new_reason');
      expect(reasonMessage('constructor', locale)).toBe(reasonMessage('brand_new_reason', locale));
    }
  });
});
