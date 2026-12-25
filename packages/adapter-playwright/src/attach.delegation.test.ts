// A test container holds no credential: with the spool delegate set, the reporter's pipeline leaves
// one request per attachment for the agent and puts a placeholder id into the event.
import { existsSync, readFileSync, readdirSync, realpathSync } from 'node:fs';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

import { AttachmentPipeline } from './attach.js';
import {
  attachment,
  file,
  input,
  tempDir,
  EXECUTION_KEY,
  PRODUCER_ID,
  RUN_ID,
} from './attach.testing.js';

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

function spoolPipeline(root: string, spool: string): AttachmentPipeline {
  return new AttachmentPipeline({
    roots: [root],
    cwd: root,
    // No API address, project or token: the process can only leave requests behind.
    env: { EVIDGATE_ATTACHMENT_DELEGATE: 'spool', EVIDGATE_SPOOL_DIR: spool },
  });
}

describe('attachment pipeline in spool delegation mode', () => {
  it('leaves_one_request_per_attachment_and_references_its_placeholder', async () => {
    const root = tempDir('evidgate-attach-delegate-');
    const spool = tempDir('evidgate-attach-delegate-spool-');
    const trace = file(root, 'trace-delegate.zip');
    const pipeline = spoolPipeline(root, spool);

    const result = await pipeline.process(
      input([attachment(trace.path, 'trace-delegate.zip', 'application/zip')]),
    );
    await pipeline.finish();

    expect(result.warnings).toEqual([]);
    const [placeholder] = result.artifactIds;
    expect(placeholder).toMatch(uuid);
    const directory = join(spool, 'attachment-requests');
    expect(readdirSync(directory)).toEqual([`${placeholder ?? ''}.json`]);
    expect(JSON.parse(readFileSync(join(directory, `${placeholder ?? ''}.json`), 'utf8'))).toEqual({
      protocol: 'evidgate.attachment-request.v1',
      placeholderId: placeholder,
      runId: RUN_ID,
      producerId: PRODUCER_ID,
      executionKey: EXECUTION_KEY,
      attemptNo: 1,
      kind: 'trace',
      mediaType: 'application/zip',
      file: realpathSync(trace.path),
    });
  });

  it('writes_no_request_for_a_file_outside_the_allowed_roots', async () => {
    const root = tempDir('evidgate-attach-delegate-');
    const outside = tempDir('evidgate-attach-delegate-outside-');
    const spool = tempDir('evidgate-attach-delegate-spool-');
    const stray = file(outside, 'trace-stray.zip');
    const pipeline = spoolPipeline(root, spool);

    const result = await pipeline.process(
      input([attachment(stray.path, 'trace-stray.zip', 'application/zip')]),
    );
    await pipeline.finish();

    expect(result.artifactIds).toEqual([]);
    expect(existsSync(join(spool, 'attachment-requests'))).toBe(false);
  });
});
