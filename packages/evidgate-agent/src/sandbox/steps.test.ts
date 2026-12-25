// The three steps of a job: what each runs, what it is given, whom it may reach, and what its exit
// code means.
import { describe, expect, it } from 'vitest';

import type { JobPlan, PlanOperation } from '../jobspec.js';
import { SecretValue } from '../secrets.js';

import { reporterModules } from './reporterMounts.js';
import { exitCodes, checkoutScript, installScript, testScript } from './scripts.js';
import { jobSteps, stepResult, type JobParts } from './steps.js';
import type { Endpoint, RepositoryEntry } from './types.js';

const repo: RepositoryEntry = {
  url: 'https://git.example.com/acme/app',
  host: 'git.example.com',
  port: 443,
  private: false,
  username: 'x-access-token',
  secret: 'git-token',
};
const registry = {
  url: 'https://registry.example.com',
  host: 'registry.example.com',
  port: 443,
  private: false,
};
const egress: Endpoint = { host: 'cdn.example.com', port: 443, private: false };
const version = '1.56.1';
const secret = new SecretValue('api-secret-value-9876543210');

function operations(
  prepare: readonly string[],
  selectors: readonly string[],
): readonly PlanOperation[] {
  return [
    ...prepare.map((directory): PlanOperation => ({
      stage: 'prepare',
      operation: 'install_dependencies',
      ...(directory === '' ? {} : { directory }),
    })),
    { stage: 'execute', operation: 'run_tests', selectors },
    { stage: 'collect', operation: 'collect_artifacts' },
    { stage: 'cleanup', operation: 'remove_run_data' },
  ];
}

interface PartsOverrides extends Omit<Partial<JobParts>, 'credential'> {
  /** `null` leaves the repository without a credential. */
  readonly credential?: SecretValue | null;
}

function parts(overrides: PartsOverrides = {}): JobParts {
  const { credential, ...rest } = overrides;
  const chosen =
    credential === undefined ? new SecretValue('git-token-value-0123456789') : credential;
  const plan: JobPlan = {
    runNamespace: 'run-0123456789abcdef0123456789abcdef',
    sideEffecting: false,
    repo: repo.url,
    commit: '0123456789abcdef0123456789abcdef01234567',
    suiteRevisionId: 'suite-rev',
    appDigest: 'sha256:app',
    environmentRevisionId: 'env-rev',
    engine: { family: 'playwright', version, imageDigest: 'sha256:abc' },
    queueTimeoutS: 60,
    executionTimeoutS: 600,
    limits: { memoryMb: 1024, wallClockS: 60 },
    secretRefs: ['secret:api.secret'],
    artifactPolicy: {
      allowPaths: [],
      maxBytes: 1024,
      kinds: ['raw_report'],
      defaultSensitivity: 'normal',
    },
    operations: operations([''], ['tests/a.spec.ts']),
  };
  return {
    plan,
    producerId: 'shard-1',
    repository: repo,
    registry,
    secrets: new Map([['api_secret', secret]]),
    egress: [egress],
    workspace: '/srv/work',
    spool: '/srv/spool',
    reporter: [
      {
        source: '/opt/r',
        target: `${reporterModules}/@evidgate/playwright-reporter`,
        readOnly: true,
      },
    ],
    ...(chosen === null ? {} : { credential: chosen }),
    ...rest,
  };
}

describe('jobSteps', () => {
  it('jobSteps_PrepareWithoutDirectory_RunsCheckoutInstallTest', () => {
    expect(jobSteps(parts()).map((step) => step.name)).toEqual(['checkout', 'install', 'test']);
  });

  it('jobSteps_NoPrepareOperation_RunsCheckoutAndTestOnly', () => {
    const base = parts();
    const plan: JobPlan = { ...base.plan, operations: operations([], []) };
    expect(jobSteps({ ...base, plan }).map((step) => step.name)).toEqual(['checkout', 'test']);
  });

  it('jobSteps_CheckoutStep_RunsTheFixedScriptWithTheCredentialOnStdin', () => {
    const [checkout] = jobSteps(parts());
    const basic = Buffer.from(`x-access-token:${'git-token-value-0123456789'}`).toString('base64');
    expect(checkout).toMatchObject({
      name: 'checkout',
      command: ['sh', '-c', checkoutScript, 'checkout', repo.url, parts().plan.commit, version],
      input: `${basic}\n`,
      mounts: [{ source: '/srv/work', target: '/workspace', readOnly: false }],
      egress: [repo],
      required: [repo],
    });
    expect(checkout?.environment).toMatchObject({ HOME: '/tmp' });
    expect(checkout?.environment['GIT_CA_PEM']).toBeUndefined();
  });

  it('jobSteps_NoCredentialAndACa_CheckoutInputIsEmptyAndCaIsAVariable', () => {
    const base = parts({ credential: null, repositoryCa: 'PEM-TEXT' });
    const [checkout] = jobSteps(base);
    expect(checkout?.input).toBe('\n');
    expect(checkout?.environment['GIT_CA_PEM']).toBe('PEM-TEXT');
  });

  it('jobSteps_ManyPrepareOperations_InstallCoversEachDirectoryOnce', () => {
    const base = parts();
    const plan: JobPlan = {
      ...base.plan,
      operations: operations(
        ['apps/web', 'apps/web', '', 'packages/lib'],
        ['b.spec.ts', 'a.spec.ts', 'b.spec.ts'],
      ),
    };
    const [, install, test] = jobSteps({ ...base, plan });
    expect(install?.command).toEqual([
      'sh',
      '-c',
      installScript,
      'install',
      version,
      'apps/web',
      'apps/web',
      '.',
      'packages/lib',
    ]);
    expect(install?.environment).toMatchObject({
      npm_config_cache: '/workspace/npm-cache',
      npm_config_update_notifier: 'false',
      REGISTRY_URL: registry.url,
    });
    expect(install?.environment['REGISTRY_CA_PEM']).toBeUndefined();
    expect(install?.egress).toEqual([registry, egress]);
    expect(install?.required).toEqual([registry]);
    expect(install?.input).toBe('');
    expect(test?.command).toEqual([
      'node',
      '--input-type=module',
      '-e',
      testScript,
      '--',
      '/workspace/checkout/apps/web',
      'b.spec.ts',
      'a.spec.ts',
    ]);
  });

  it('jobSteps_RegistryCa_InstallGetsTheRegistryCaVariable', () => {
    const base = parts({
      registry: { ...registry, caFile: '/etc/ca.pem' },
      registryCa: 'REGISTRY-PEM',
    });
    const [, install] = jobSteps(base);
    expect(install?.environment['REGISTRY_CA_PEM']).toBe('REGISTRY-PEM');
  });

  it('jobSteps_OneEmptySelectorList_AsksForTheWholeSuite', () => {
    const base = parts();
    const plan: JobPlan = {
      ...base.plan,
      operations: [
        { stage: 'prepare', operation: 'install_dependencies', directory: '.' },
        { stage: 'execute', operation: 'run_tests', selectors: ['a.spec.ts'] },
        { stage: 'execute', operation: 'run_tests', selectors: [] },
      ],
    };
    const [, , test] = jobSteps({ ...base, plan });
    expect(test?.command.slice(-2)).toEqual(['--', '/workspace/checkout/.']);
  });

  it('jobSteps_TestStep_EnvironmentInputAndMountsAreClosed', () => {
    const base = parts();
    const plan: JobPlan = { ...base.plan, operations: operations(['apps/web'], []) };
    const [, , test] = jobSteps({ ...base, plan });
    expect(test?.environment).toMatchObject({
      HOME: '/tmp',
      CI: '1',
      NODE_PATH: '/workspace/checkout/apps/web/node_modules:/workspace/checkout/./node_modules',
      EVIDGATE_SPOOL_DIR: '/spool',
      EVIDGATE_RUN_ID: '01234567-89ab-cdef-0123-456789abcdef',
      EVIDGATE_PRODUCER_ID: 'shard-1',
      EVIDGATE_ATTACHMENT_DELEGATE: 'spool',
    });
    expect(test?.input).toBe(`${JSON.stringify({ api_secret: 'api-secret-value-9876543210' })}\n`);
    expect(test?.mounts).toEqual([
      { source: '/srv/work', target: '/workspace', readOnly: false },
      { source: '/srv/spool', target: '/spool', readOnly: false },
      base.reporter[0],
    ]);
    expect(test?.egress).toEqual([egress]);
    expect(test?.required).toEqual([]);
    expect(test?.shmMb).toBe(1024);
  });
});

describe('stepResult', () => {
  it('stepResult_TestStep_IsFinishedUnlessPlaywrightIsMissing', () => {
    expect(stepResult('test', 0, '', version)).toEqual({ kind: 'finished', exitCode: 0 });
    expect(stepResult('test', 3, '', version)).toEqual({ kind: 'finished', exitCode: 3 });
    expect(stepResult('test', exitCodes.playwrightMissing, '', version)).toEqual({
      kind: 'setup_failed',
      phase: 'test',
      code: 'playwright_missing',
    });
  });

  it('stepResult_PassingCheckoutOrInstall_LetsTheNextStepRun', () => {
    expect(stepResult('checkout', 0, '', version)).toBeUndefined();
    expect(stepResult('install', 0, '', version)).toBeUndefined();
  });

  it('stepResult_KnownFailureCodes_MapToTheirPhasesAndCodes', () => {
    const cases: readonly [Parameters<typeof stepResult>[0], number, string, string][] = [
      ['checkout', exitCodes.fetchFailed, 'checkout', 'fetch_failed'],
      ['checkout', exitCodes.checkoutFailed, 'checkout', 'checkout_failed'],
      ['checkout', exitCodes.commitMismatch, 'checkout', 'commit_mismatch'],
      ['install', exitCodes.directoryMissing, 'install', 'directory_missing'],
      ['install', exitCodes.lockFileMissing, 'install', 'lock_file_missing'],
      ['install', exitCodes.installFailed, 'install', 'install_failed'],
      ['install', exitCodes.playwrightMissing, 'install', 'playwright_missing'],
    ];
    for (const [step, code, phase, name] of cases) {
      expect(stepResult(step, code, '', version)).toEqual({
        kind: 'setup_failed',
        phase,
        code: name,
      });
    }
  });

  it('stepResult_UnknownFailureCode_FallsBackToTheStepName', () => {
    expect(stepResult('checkout', 1, '', version)).toEqual({
      kind: 'setup_failed',
      phase: 'checkout',
      code: 'step_failed',
    });
    expect(stepResult('install', 1, '', version)).toEqual({
      kind: 'setup_failed',
      phase: 'install',
      code: 'step_failed',
    });
  });

  it('stepResult_EngineMismatch_ReportsTheExpectedAndFoundVersions', () => {
    expect(stepResult('checkout', exitCodes.engineMismatch, '1.40.0', version)).toEqual({
      kind: 'setup_failed',
      phase: 'engine',
      code: 'engine_version_mismatch',
      versions: { expected: version, found: '1.40.0' },
    });
    expect(stepResult('install', exitCodes.playwrightMismatch, '1.40.0', version)).toEqual({
      kind: 'setup_failed',
      phase: 'engine',
      code: 'engine_version_mismatch',
      versions: { expected: version, found: '1.40.0' },
    });
  });

  it('stepResult_FoundVersionNotVersionShaped_IsReportedUnreadable', () => {
    for (const output of ['', '1.40.0\n', '1.40.0; echo', 'x'.repeat(65), '1_40']) {
      expect(stepResult('checkout', exitCodes.engineMismatch, output, version)).toMatchObject({
        versions: { expected: version, found: 'unreadable' },
      });
    }
  });
});
