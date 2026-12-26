// The `a11y_snapshot` attachment end to end through the pipeline and the reporter: Playwright's
// `error-context` markdown goes in, only the masked document is uploaded, and the golden bytes
// under `fixtures/a11y-snapshot/v1/` are exactly what the adapter writes and fit the contract.
import { readFileSync, symlinkSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

import { SNAPSHOT_ROLES } from '@evidgate/cli/shared';
import { Ajv2020 } from 'ajv/dist/2020.js';
import { describe, expect, it } from 'vitest';

import { MAX_ERROR_CONTEXT_BYTES } from './attachOutline.js';
import {
  attachment,
  codesOf,
  configFor,
  endOfRun,
  fakeResult,
  fakeTest,
  fakeUploader,
  file,
  harness,
  input,
  makeReporter,
  readEnvelopesAt,
  recordOf,
  recordsOf,
  tempDir,
  warningCodes,
} from './attach.testing.js';

const repo = fileURLToPath(new URL('../../../', import.meta.url));
const read = (path: string): string => readFileSync(join(repo, path), 'utf8');
const schema = JSON.parse(read('contracts/evidence/a11y-snapshot.v1.json')) as {
  $defs: { node: { properties: { role: { enum: string[] } } } };
};
const validate = new Ajv2020({ strict: false, allErrors: true }).compile(schema);
const goldenMarkdown = read('fixtures/a11y-snapshot/v1/error-context.md');
const golden = read('fixtures/a11y-snapshot/v1/a11y-snapshot.json');

const CAPS = { trace: 1024, a11y_snapshot: 262_144 };
/** The message of the golden markdown, byte for byte: the outline is located by it. */
const FAILED = {
  errorTexts: [
    "TimeoutError: page.click: Timeout 5000ms exceeded.\nCall log:\n  - waiting for locator('#checkout')\n",
  ],
};

function errorContext(dir: string, text: string = goldenMarkdown) {
  const path = join(dir, 'error-context.md');
  writeFileSync(path, text);
  return attachment(path, 'error-context', 'text/markdown');
}

describe('page outline attachment', () => {
  it('uploads_the_golden_document_and_never_the_markdown', async () => {
    const { pipeline, uploader, root } = harness({ kindMaxBytes: CAPS });

    const result = await pipeline.process({
      ...input([errorContext(root)], { sensitiveAnnotated: true }),
      failure: FAILED,
    });

    expect(uploader.calls).toHaveLength(1);
    const [call] = uploader.calls;
    expect(call).toMatchObject({ kind: 'a11y_snapshot', mediaType: 'application/json' });
    expect(call).not.toHaveProperty('sensitivity');
    expect(call?.file).not.toMatch(/\.md$/);
    expect(readFileSync(call?.file ?? '', 'utf8')).toBe(golden);
    expect(recordOf(result)).toMatchObject({
      kind: 'a11y_snapshot',
      outcome: 'uploaded',
      sensitive: true,
    });
    // Sensitive by kind: nothing to report about the annotation.
    expect(result.warnings).toEqual([]);
  });

  it('writes_a_golden_document_that_fits_the_contract_and_holds_no_planted_secret', () => {
    expect(validate(JSON.parse(golden)), JSON.stringify(validate.errors)).toBe(true);
    for (const secret of [
      'qa.user@example.test',
      'billing@example.test',
      'Synthetic-Passw0rd',
      '493021',
      'Contoso',
      '4111',
      'synthetic.bearer',
      'session',
      'Wrong password',
      'declined',
    ]) {
      expect(goldenMarkdown).toContain(secret);
      expect(golden).not.toContain(secret);
    }
  });

  it('knows_exactly_the_roles_of_the_contract', () => {
    expect([...SNAPSHOT_ROLES]).toEqual(schema.$defs.node.properties.role.enum);
  });

  it('leaves_the_attachment_of_a_passing_attempt_as_before', async () => {
    const { pipeline, uploader, root } = harness({ kindMaxBytes: CAPS });

    const result = await pipeline.process(input([errorContext(root)]));

    expect(uploader.calls).toEqual([]);
    expect(codesOf(result.warnings)).toEqual(['attachment_unmapped_type']);
  });

  it('does_not_read_a_markdown_file_the_test_attached_under_the_same_name', async () => {
    const { pipeline, uploader, root } = harness({ kindMaxBytes: CAPS });
    const copy = join(root, 'error-context-1a2b3c.md');
    writeFileSync(copy, goldenMarkdown);

    const result = await pipeline.process({
      ...input([attachment(copy, 'error-context', 'text/markdown')]),
      failure: FAILED,
    });

    expect(uploader.calls).toEqual([]);
    expect(codesOf(result.warnings)).toEqual(['attachment_unmapped_type']);
  });

  it('sends_nothing_and_says_nothing_when_an_older_playwright_attaches_no_context', async () => {
    const { pipeline, uploader, root } = harness({ kindMaxBytes: CAPS });
    const trace = file(root, 'trace.zip');

    const result = await pipeline.process({
      ...input([attachment(trace.path, 'trace', 'application/zip')]),
      failure: FAILED,
    });

    expect(uploader.calls.map((call) => call.kind)).toEqual(['trace']);
    expect(result.warnings).toEqual([]);
  });

  it('reports_an_unreadable_layout_once_per_run_without_quoting_the_page', async () => {
    const { pipeline, uploader, root } = harness({ kindMaxBytes: CAPS });
    const broken = errorContext(root, '# Page snapshot\n\n```yaml\nprivate words\n```');

    const first = await pipeline.process({ ...input([broken]), failure: FAILED });
    const second = await pipeline.process({
      ...input([broken], { attemptNo: 2 }),
      failure: FAILED,
    });

    expect(codesOf(first.warnings)).toEqual(['attachment_no_page_outline']);
    expect(second.warnings).toEqual([]);
    expect(JSON.stringify([first, second])).not.toContain('private words');
    for (const result of [first, second]) {
      expect(recordOf(result)).toMatchObject({
        outcome: 'skipped',
        code: 'attachment_no_page_outline',
        sensitive: true,
      });
    }
    expect(uploader.calls).toEqual([]);
  });

  it('does_not_read_a_markdown_file_over_8_mib', async () => {
    const { pipeline, uploader, root } = harness({ kindMaxBytes: CAPS });
    const page = '# Page snapshot\n\n```yaml\n- button "x"\n```';
    const padding = 'p'.repeat(MAX_ERROR_CONTEXT_BYTES);
    const oversized = errorContext(root, `${padding}\n${page}`);

    const result = await pipeline.process({ ...input([oversized]), failure: FAILED });

    expect(uploader.calls).toEqual([]);
    expect(codesOf(result.warnings)).toEqual(['attachment_no_page_outline']);
  });

  it('replaces_a_link_planted_at_the_document_name_instead_of_writing_through_it', async () => {
    const { pipeline, uploader, root } = harness({ kindMaxBytes: CAPS });
    const victim = file(tempDir('evidgate-attach-victim-'), 'victim.txt');
    const planted = join(root, 'error-context.a11y-snapshot.json');
    symlinkSync(victim.path, planted);

    await pipeline.process({ ...input([errorContext(root)]), failure: FAILED });

    expect(readFileSync(victim.path)).toHaveLength(victim.size);
    expect(uploader.calls).toHaveLength(1);
    expect(readFileSync(planted, 'utf8')).toBe(golden);
  });
});

describe('page outline through the reporter', () => {
  async function run(
    attempts: readonly { status: 'passed' | 'failed' | 'timedOut'; retry: number }[],
    expectedStatus: 'passed' | 'failed' = 'passed',
  ) {
    const root = tempDir('evidgate-attach-rep-');
    const spool = tempDir('evidgate-attach-spool-');
    const uploader = fakeUploader({ kindMaxBytes: CAPS });
    const reporter = makeReporter(spool, root, () => uploader.uploader);
    const testCase = { ...fakeTest(), expectedStatus };
    reporter.onBegin(configFor(root));
    for (const attempt of attempts) {
      const result = { ...fakeResult([errorContext(root)]), ...attempt };
      reporter.onTestBegin(testCase, result);
      reporter.onTestEnd(testCase, result);
    }
    await endOfRun(reporter);
    const envelopes = readEnvelopesAt(spool);
    return {
      calls: uploader.calls,
      records: envelopes.flatMap((envelope) => recordsOf(envelope)),
      warnings: warningCodes(envelopes),
    };
  }

  it('sends_one_document_for_the_failed_attempt_and_none_for_the_retry_that_passed', async () => {
    const { calls, records } = await run([
      { status: 'failed', retry: 0 },
      { status: 'passed', retry: 1 },
    ]);

    expect(calls.map((call) => [call.kind, call.attemptNo])).toEqual([['a11y_snapshot', 1]]);
    expect(records.filter((record) => record.kind === 'a11y_snapshot')).toHaveLength(1);
  });

  it('sends_the_document_of_a_timed_out_attempt', async () => {
    const { calls } = await run([{ status: 'timedOut', retry: 0 }]);

    expect(calls.map((call) => call.kind)).toEqual(['a11y_snapshot']);
  });

  it('sends_nothing_for_a_failure_the_test_expects', async () => {
    const { calls } = await run([{ status: 'failed', retry: 0 }], 'failed');

    expect(calls).toEqual([]);
  });
});
