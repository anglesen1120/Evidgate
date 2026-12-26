// Storing captured files: the three calls per file, what each refusal is counted as, the file
// limit and the two time bounds. Nothing here may throw or carry server text out.
import { createHash } from 'node:crypto';

import { describe, expect, it } from 'vitest';

import type { CaptureOutcome, CapturedFile } from './captureTypes.js';
import { evidenceDeadlineMs, fileDeadlineMs, uploadEvidence } from './uploadEvidence.js';
import {
  artifactId,
  harness,
  json,
  projectId,
  refusal,
  scriptId,
  type Call,
} from './uploadEvidence.testing.js';

function file(no: number, kind: CapturedFile['kind'] = 'a11y_snapshot'): CapturedFile {
  return { kind, bytes: Buffer.from(`document ${no}`), stepNos: [no] };
}

function captured(count: number, extra: Partial<CaptureOutcome> = {}): CaptureOutcome {
  return {
    files: Array.from({ length: count }, (_, index) => file(index + 1)),
    unavailable: 0,
    overLimit: 0,
    ...extra,
  };
}

const paths = (calls: readonly Call[]): string[] =>
  calls.map((call) => `${call.method} ${call.path.split('/').pop() ?? ''}`);

describe('evidence upload', () => {
  it('mints_under_the_script_puts_the_bytes_and_completes', async () => {
    const run = harness();
    const shot: CapturedFile = { kind: 'screenshot', bytes: Buffer.from('png'), stepNos: [2, 5] };
    const summary = await uploadEvidence(
      run.target,
      { files: [shot], unavailable: 0, overLimit: 0 },
      20,
    );

    expect(summary).toEqual({ stored: 1, skipped: 0, failed: 0, reasons: {} });
    const [mint, put, complete] = run.calls;
    const base = `/v1/projects/${projectId}/generated-scripts/${scriptId}/artifacts`;
    expect(mint?.path).toBe(`${base}/upload-url`);
    expect(mint?.headers.get('idempotency-key')).toBeTruthy();
    expect(JSON.parse(mint!.body.toString('utf8'))).toEqual({
      kind: 'screenshot',
      media_type: 'image/png',
      bytes: 3,
      sha256: `sha256:${createHash('sha256').update('png').digest('hex')}`,
      step_nos: [2, 5],
    });
    expect(put?.method).toBe('PUT');
    expect(put?.body.toString('utf8')).toBe('png');
    expect(put?.headers.get('authorization')).toBeNull();
    expect(complete?.path).toBe(`${base}/${artifactId}/complete`);
    expect(complete?.headers.get('idempotency-key')).toBeTruthy();
  });

  it('counts_a_file_the_server_already_holds_as_stored_without_sending_it', async () => {
    const run = harness({ mint: () => refusal(409, 'artifact_already_stored') });
    const summary = await uploadEvidence(run.target, captured(1), 20);

    expect(summary).toEqual({ stored: 1, skipped: 0, failed: 0, reasons: {} });
    expect(paths(run.calls)).toEqual(['POST upload-url']);
  });

  it.each([
    [422, 'kind_disabled', 'kind_disabled', 'skipped'],
    [413, 'payload_too_large', 'payload_too_large', 'skipped'],
    [429, 'quota_exceeded', 'quota_exceeded', 'skipped'],
    [409, 'script_file_limit', 'file_limit', 'skipped'],
    [403, 'forbidden', 'upload_refused', 'failed'],
  ])('counts_%i_%s_as_%s_after_one_call', async (status, code, reason, bucket) => {
    const run = harness({ mint: () => refusal(status, code) });
    const summary = await uploadEvidence(run.target, captured(1), 20);

    expect(summary).toEqual({
      stored: 0,
      skipped: 0,
      failed: 0,
      reasons: { [reason]: 1 },
      [bucket]: 1,
    });
    expect(run.calls).toHaveLength(1);
    expect(JSON.stringify(summary)).not.toContain('canary');
  });

  it('counts_a_refusing_store_and_still_sends_the_next_file', async () => {
    const run = harness({
      put: (index) => new Response(null, { status: index === 0 ? 403 : 200 }),
    });
    const summary = await uploadEvidence(run.target, captured(2), 20);

    expect(summary).toEqual({ stored: 1, skipped: 0, failed: 1, reasons: { upload_refused: 1 } });
    expect(paths(run.calls).filter((call) => call.startsWith('POST complete'))).toHaveLength(1);
  });

  it('counts_a_rejected_complete_as_refused', async () => {
    const run = harness({
      complete: () =>
        json(200, {
          artifact_id: artifactId,
          state: 'rejected',
          bytes: null,
          scan_state: null,
          failure_code: 'checksum_mismatch',
        }),
    });
    const summary = await uploadEvidence(run.target, captured(1), 20);

    expect(summary).toEqual({ stored: 0, skipped: 0, failed: 1, reasons: { upload_refused: 1 } });
  });

  it('gives_one_file_no_more_than_its_time', async () => {
    const run = harness({ put: () => new Response(null, { status: 503 }) });
    const summary = await uploadEvidence(run.target, captured(1), 20);

    expect(summary).toEqual({ stored: 0, skipped: 0, failed: 1, reasons: { upload_timeout: 1 } });
    expect(run.clock).toBeLessThanOrEqual(fileDeadlineMs);
  });

  it('sends_nothing_more_once_the_time_for_all_files_is_spent', async () => {
    const run = harness({
      complete: () => {
        run.clock += evidenceDeadlineMs;
        return json(200, {
          artifact_id: artifactId,
          state: 'ready',
          bytes: 1,
          scan_state: 'pending',
          failure_code: null,
        });
      },
    });
    const summary = await uploadEvidence(run.target, captured(3), 20);

    expect(summary).toEqual({ stored: 1, skipped: 0, failed: 2, reasons: { upload_timeout: 2 } });
    expect(paths(run.calls)).toEqual(['POST upload-url', 'PUT put', 'POST complete']);
  });

  it('sends_twenty_of_twenty_one_files_and_reports_what_was_not_captured', async () => {
    const run = harness();
    const summary = await uploadEvidence(
      run.target,
      captured(21, { unavailable: 2, overLimit: 1 }),
      20,
    );

    expect(summary).toEqual({
      stored: 20,
      skipped: 4,
      failed: 0,
      reasons: { capture_unavailable: 2, file_limit: 2 },
    });
    expect(paths(run.calls).filter((call) => call === 'POST upload-url')).toHaveLength(20);
  });
});
