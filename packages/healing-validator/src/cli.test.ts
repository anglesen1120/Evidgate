import { spawn, spawnSync } from 'node:child_process';
import { once } from 'node:events';
import { closeSync, openSync, readdirSync, readFileSync } from 'node:fs';
import { createServer, type AddressInfo } from 'node:net';
import { createRequire } from 'node:module';
import { devNull } from 'node:os';
import { dirname, join } from 'node:path';

import { describe, expect, it } from 'vitest';

import { CLI, PACKAGE_DIR, responseOf, runNode } from './cli.testing.js';
import { BASE, inStep, mutate, script, step } from './grammar.testing.js';
import { contentHashOf } from './scriptText.js';

// Planted wherever a caller's text goes; no output may repeat it.
const MARK = 'zqxmarker';

const BASELINE = script([
  `  await page.goto(${JSON.stringify(BASE)});`,
  ...step([
    `await page.getByRole("button", { name: "Save ${MARK}", exact: true }).click();`,
    `await page.getByLabel("Email", { exact: true }).fill("${MARK}@example.test");`,
    'await page.getByTestId("consent").check();',
    'await expect(page.getByTestId("done")).toBeVisible();',
  ]),
]);

const edit = (from: string, to: string): string => mutate(BASELINE, from, to);
const RENAMED = edit(`"Save ${MARK}"`, `"Save the ${MARK}"`);

const rename = {
  schema_version: 1,
  base_script_revision: '0198a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b',
  base_content_hash: contentHashOf(BASELINE),
  step_no: 1,
  old_locator: { strategy: 'role', role: 'button', name: `Save ${MARK}`, exact: true },
  new_locator: { strategy: 'role', role: 'button', name: `Save the ${MARK}`, exact: true },
};

const head = { request_id: 'req-1', spec_version: 2, baseline_source: BASELINE };
const sourceForm = (patched: string): object => ({ ...head, patched_source: patched });
const patchForm = (patch: object): object => ({ ...head, patch });
const lineOf = (request: object): string => `${JSON.stringify(request)}\n`;
const valid = JSON.stringify(sourceForm(RENAMED));
const withMember = (member: string): string => `{${member},${valid.slice(1)}`;

describe('a refused request', () => {
  it.each([
    ['NoInput', '', null],
    ['OnlyALineBreak', '\n', null],
    ['TwoLines', `${valid}\n${valid}\n`, null],
    ['BytesThatAreNotUtf8', Buffer.concat([Buffer.from(valid), Buffer.from([0xff])]), null],
    ['AByteOrderMark', `\uFEFF${valid}`, null],
    ['TextThatIsNotJson', `${MARK}\n`, null],
    ['AnUnknownMember', withMember(`"${MARK}":"${MARK}"`), 'req-1'],
    ['APrototypeMember', withMember(`"__proto__":{"${MARK}":1}`), null],
    ['ARepeatedMember', withMember('"request_id":"req-0"'), null],
    [
      'ARepeatedMemberInsideThePatch',
      lineOf(patchForm(rename)).replace('"step_no":1', '"step_no":1,"step_no":2'),
      null,
    ],
    ['NestingPastTheLimit', '['.repeat(100_000), null],
    ['ALoneSurrogate', lineOf({ ...sourceForm(RENAMED), known_test_ids: ['\ud800'] }), null],
    ['AnotherSpecVersion', lineOf({ ...sourceForm(RENAMED), spec_version: 1 }), 'req-1'],
    ['BothPatchForms', lineOf({ ...patchForm(rename), patched_source: RENAMED }), 'req-1'],
    ['NeitherPatchForm', lineOf(head), 'req-1'],
    ['APatchWithAnAssertion', lineOf(patchForm({ ...rename, assertion: MARK })), 'req-1'],
  ])('%s_Sent_IsInvalidInput', async (_name, input, requestId) => {
    const run = await runNode(input);

    expect(responseOf(run)).toMatchObject({ request_id: requestId, reason_code: 'input_invalid' });
    expect(run.status).toBe(2);
    expect(run.stdout).not.toContain(MARK);
  });

  it.each([
    ['ALineOverTheLimit', `"${'a'.repeat(1_048_575)}"\n`],
    ['AStreamFarOverTheLimit', 'a'.repeat(8 * 1_048_576)],
  ])('%s_Sent_IsTooLarge', async (_name, input) => {
    const run = await runNode(input);

    expect(responseOf(run)).toMatchObject({ request_id: null, reason_code: 'patch_too_large' });
    expect(run.status).toBe(2);
  });

  // The deadline under test is the child process's own, so it runs on the real clock.
  it('InputThatIsNeverClosed_Waited_IsRefusedAtTheDeadline', async () => {
    const run = await runNode(lineOf(sourceForm(RENAMED)), { open: true });

    expect(responseOf(run)).toMatchObject({ reason_code: 'input_invalid' });
    expect(run.status).toBe(2);
    expect(run.ms).toBeLessThan(30_000);
  }, 40_000);

  it('CallerThatClosedBothPipes_Answered_EndsAtOnce', async () => {
    const child = spawn(process.execPath, [CLI], { timeout: 15_000, killSignal: 'SIGKILL' });
    child.stdout.destroy();
    child.stderr.destroy();
    const ended = once(child, 'exit');
    child.stdin.end(lineOf(sourceForm(RENAMED)));

    expect(await ended).toEqual([1, null]);
  }, 20_000);

  it('InputThatCannotBeRead_Run_FailsWithFixedTextAndNoAnswer', () => {
    const writeOnly = openSync(devNull, 'w');
    try {
      const run = spawnSync(process.execPath, [CLI], { stdio: [writeOnly, 'pipe', 'pipe'] });

      expect(run.status).toBe(1);
      expect(run.stdout.toString()).toBe('');
      expect(run.stderr.toString()).toBe('evidgate-healing-validator: internal failure\n');
    } finally {
      closeSync(writeOnly);
    }
  });
});

describe('a judged request', () => {
  it.each([
    ['patched source', sourceForm(RENAMED)],
    ['patch', patchForm(rename)],
  ])('ALocatorRenameAs_%s_IsAccepted', async (_name, request) => {
    const run = await runNode(lineOf(request));

    expect(responseOf(run)).toMatchObject({
      request_id: 'req-1',
      verdict: 'accept',
      ast_diff_summary: [{ kind: 'locator', step: 1, position: 1 }],
      patched_content_hash: contentHashOf(RENAMED),
    });
    expect(run.status).toBe(0);
    expect(run.stdout).not.toContain(MARK);
  });

  it.each([
    [
      'patched source',
      sourceForm(edit(`"Save ${MARK}"`, `"Delete ${MARK}"`)),
      'business_region_changed',
    ],
    [
      'patch',
      patchForm({ ...rename, new_locator: { ...rename.new_locator, name: `Delete ${MARK}` } }),
      'business_region_changed',
    ],
    ['patch', patchForm({ ...rename, step_no: 2 }), 'step_not_found'],
  ])('AChangeAs_%s_IsRejectedAs_%#', async (_name, request, reason) => {
    const run = await runNode(lineOf(request));

    expect(responseOf(run)).toMatchObject({ verdict: 'reject', reason_code: reason });
    expect(run.status).toBe(0);
    expect(run.stdout).not.toContain(MARK);
  });

  it.each([
    ['assertion_removed', edit('    await expect(page.getByTestId("done")).toBeVisible();\n', '')],
    ['assertion_weakened', edit('.toBeVisible()', '.toBeHidden()')],
    [
      'skip_fixme_injected',
      edit('  await page.goto', `  test.skip("${MARK}");\n  await page.goto`),
    ],
    ['force_true', edit('.check();', '.check({ force: true });')],
    ['catch_swallowed', edit('.check();', `.check().catch(() => "${MARK}");`)],
    [
      'business_mock',
      edit('  await page.goto', `  await page.route("${MARK}", () => {});\n  await page.goto`),
    ],
    ['network_check_disabled', edit('{ baseURL:', '{ ignoreHTTPSErrors: true, baseURL:')],
    ['unbounded_retry', edit('.check();', '.check({ timeout: 0 });')],
    ['testid_change', edit('getByTestId("consent")', `getByTestId("${MARK}")`)],
    ['build_config_change', edit('test("Checkout"', 'test.setTimeout(900000);\ntest("Checkout"')],
    ['policy_change', edit('test("Checkout"', `test("Checkout @${MARK}"`)],
    ['data_change', edit(`"${MARK}@example.test"`, `"other-${MARK}@example.test"`)],
    // A construct outside the grammar is, beside an accepted baseline, a change of scope.
    [
      'patch_scope_exceeded',
      edit('  await page.goto', `  // ${MARK}\n  const ${MARK} = 1;\n  await page.goto`),
    ],
  ])('%s_Sent_IsRejectedWithThatReasonAndNoScriptText', async (reason, patched) => {
    const run = await runNode(
      lineOf({ ...sourceForm(patched), known_test_ids: [`known-${MARK}`] }),
    );

    expect(responseOf(run)).toMatchObject({
      verdict: 'reject',
      reason_code: reason,
      patched_content_hash: null,
    });
    expect(run.status).toBe(0);
    expect(run.stdout).not.toContain(MARK);
  });
});

// Shapes the pre-scan lets through, on which the parser or the scanner does not come back.
const stalling: readonly (readonly [string, string])[] = [
  ['nested async element accesses', `${'async['.repeat(60)}1${']'.repeat(60)};`],
  ['nested async function assignments', `${'x=async function(){'.repeat(60)}${'}'.repeat(60)}`],
  ['nested infer constraints', `let x: ${'[infer A extends '.repeat(60)}1${' ?1:1]'.repeat(60)};`],
  ['a very long octal bigint', `0o${'7'.repeat(1_000_000)}n;`],
];
const accepted = inStep('await page.getByTestId("a").click();');

describe.concurrent('a script the parser does not finish', () => {
  it.each([
    ...stalling.map(([name, source]) => [`baseline of ${name}`, source, accepted] as const),
    ['patched text of nested async element accesses', accepted, stalling[0]?.[1] ?? ''] as const,
  ])(
    '%s_Sent_IsRefusedInside30Seconds',
    async (_name, baseline, patched) => {
      const run = await runNode(
        lineOf({ ...head, baseline_source: baseline, patched_source: patched }),
      );

      expect(responseOf(run)).toMatchObject({ verdict: 'reject', reason_code: 'input_invalid' });
      expect(run.status).toBe(0);
      expect(run.ms).toBeLessThan(30_000);
    },
    60_000,
  );
});

describe('isolation', () => {
  const typescriptDir = dirname(createRequire(import.meta.url).resolve('typescript/package.json'));
  // No `--allow-net`: the process may read its own code and the compiler, and nothing else.
  const restricted = [
    '--permission',
    `--allow-fs-read=${PACKAGE_DIR}`,
    `--allow-fs-read=${typescriptDir}`,
  ];

  it.each([
    ['patched source', sourceForm(RENAMED)],
    ['patch', patchForm(rename)],
  ])('RestrictedProcessWithNoEnvironment_Judging_%s_Answers', async (_name, request) => {
    const run = await runNode(lineOf(request), { args: [...restricted, CLI], env: {} });

    expect(responseOf(run)).toMatchObject({ verdict: 'accept' });
    expect(run.status).toBe(0);
  });

  it('RestrictedProcess_Connecting_IsDeniedOnThisNode', async () => {
    const server = createServer((socket) => socket.end());
    await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
    const { port } = server.address() as AddressInfo;
    const probe = `try {
      require('node:net').connect(${port}, '127.0.0.1')
        .on('connect', () => { console.log('connected'); process.exit(); })
        .on('error', (error) => { console.log(error.code); });
    } catch (error) { console.log(error.code); }`;
    try {
      const open = await runNode('', { args: ['-e', probe], env: {} });
      const denied = await runNode('', { args: [...restricted, '-e', probe], env: {} });

      expect(open.stdout).toBe('connected\n');
      expect(denied.stdout).toBe('ERR_ACCESS_DENIED\n');
    } finally {
      server.close();
    }
  });

  it('PackageSources_Read_NeverAskForTheEnvironment', () => {
    const sources = join(PACKAGE_DIR, 'src');
    const shipped = readdirSync(sources, { recursive: true, encoding: 'utf8' }).filter(
      (name) => name.endsWith('.ts') && !/\.(test|testing)\.ts$/.test(name),
    );

    expect(shipped).toContain('cli.ts');
    for (const name of shipped) {
      expect(readFileSync(join(sources, name), 'utf8'), name).not.toContain('process.env');
    }
  });
});
