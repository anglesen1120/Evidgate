import { apiFailure } from './generation-stages.testing';
import {
  canRetry,
  classifyFile,
  formatBytes,
  problemFromError,
  sha256Of,
} from './generation-attachment-models';
import { DOCX, POLICY } from './generation-attachment.testing';

describe('attachment models', () => {
  it('judges a file by the policy alone, at its exact cap and one byte above', () => {
    const file = (name: string, type: string, size: number) =>
      classifyFile(POLICY, { name, type, size });
    expect(file('a.pdf', 'application/pdf', 1024)).toEqual({
      ok: true,
      kind: 'requirement_document',
      mediaType: 'application/pdf',
    });
    expect(file('a.pdf', 'application/pdf', 1025)).toMatchObject({
      ok: false,
      problem: { reason: 'oversized', capBytes: 1024 },
    });
    expect(file('a.webp', 'image/webp', 513)).toMatchObject({ problem: { reason: 'oversized' } });
    // The extension speaks only when the browser says nothing.
    expect(file('a.docx', '', 10)).toMatchObject({ ok: true, mediaType: DOCX });
    expect(file('a.pdf', 'text/plain', 10)).toMatchObject({
      problem: { reason: 'unsupported_type' },
    });
    expect(file('noextension', '', 10)).toMatchObject({ problem: { reason: 'unsupported_type' } });
    const off = { kinds: POLICY.kinds.map((kind) => ({ ...kind, enabled: false })) };
    expect(classifyFile(off, { name: 'a.pdf', type: 'application/pdf', size: 1 })).toMatchObject({
      problem: { reason: 'kind_disabled' },
    });
  });

  it('maps each refusal of the upload calls to the state it shows', () => {
    const reason = (overrides: Parameters<typeof apiFailure>[0]) =>
      problemFromError(apiFailure(overrides).error).reason;
    expect(reason({ kind: 'rate_limited', code: 'quota_exceeded' })).toBe('quota');
    expect(reason({ kind: 'payload_too_large', code: 'payload_too_large' })).toBe('oversized');
    // The server's envelope: the refusal is the code, the details only name the field.
    const refusals = [
      ['kind_disabled', 'kind', 'disabled', 'kind_disabled'],
      ['media_type_not_allowed', 'media_type', 'not_allowed', 'unsupported_type'],
      ['size_out_of_range', 'declared_bytes', 'out_of_range', 'empty_file'],
    ] as const;
    for (const [code, path, detail, state] of refusals) {
      const problem = problemFromError(
        apiFailure({ kind: 'validation', code, details: [{ path, reason: detail }] }).error,
      );
      expect(problem).toMatchObject({ reason: state, code });
    }
    expect(reason({ kind: 'validation', code: 'validation_failed', retryable: false })).toBe(
      'request_refused',
    );
    expect(reason({ kind: 'not_found', code: 'artifact_not_found', retryable: false })).toBe(
      'request_refused',
    );
    const limited = problemFromError(
      apiFailure({ kind: 'rate_limited', code: 'rate_limited', retryAfterSeconds: 7 }).error,
    );
    expect(limited).toMatchObject({ reason: 'rate_limited', retryAfterSeconds: 7 });
    expect(canRetry(limited)).toBe(true);
    expect(canRetry(problemFromError(apiFailure({ kind: 'forbidden' }).error))).toBe(false);
  });

  it('declares the checksum in the sha256:<hex> form', async () => {
    expect(await sha256Of(new Blob(['abc']))).toBe(
      'sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad',
    );
  });

  it('reads byte counts in bytes, KB and MB of the locale', () => {
    expect(formatBytes(1023, 'en')).toContain('1,023');
    expect(formatBytes(1, 'en')).toBe('1 byte');
    expect(formatBytes(18, 'en')).toBe('18 bytes');
    expect(formatBytes(1536, 'en')).toBe('1.5 kB');
    expect(formatBytes(10_485_760, 'vi')).toBe('10 MB');
  });
});
