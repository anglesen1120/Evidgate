// What the engine runner refuses before anything runs, and what each step is handed when it does:
// order, networks, proxy rules, the closed environment, and where the credentials go.
import { createEngineRunner } from './engineRunner.js';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { eventually } from '../agentFixture.testing.js';
import { createFakeClock, type FakeClock } from '../fakeClock.testing.js';
import { SecretValue } from '../secrets.js';
import { useScratchDirectory, type ScratchDirectory } from '../scratchDirectory.testing.js';

import {
  agentId,
  allowedHosts,
  appHost,
  commit,
  endpoint,
  engineFixture,
  envOf,
  flagValues,
  jobId,
  jobPlan,
  jobSecret,
  proxyCreate,
  registryHost,
  repoHost,
  repoToken,
  repositoryEntry,
  repositoryWithoutSecret,
  repoUrl,
  sandboxConfig,
  pemFile,
  stepCreates,
  type EngineFixture,
} from './engineFixture.testing.js';
import type { EngineResult } from './types.js';

const proxyNames = [
  'NODE_USE_ENV_PROXY',
  'HTTP_PROXY',
  'http_proxy',
  'HTTPS_PROXY',
  'https_proxy',
  'NO_PROXY',
  'no_proxy',
  'FTP_PROXY',
  'ftp_proxy',
  'ALL_PROXY',
  'all_proxy',
];
const baseNames = ['HOME', ...proxyNames];
const canary = 'canary-value-never-in-a-container';

function sorted(values: Iterable<string>): string[] {
  return [...values].sort();
}

function creates(fake: EngineFixture['fake']): string[] {
  return fake.calls
    .filter((args) => args[0] === 'create')
    .map((args) => flagValues(args, '--name')[0] ?? '');
}

function expectRefused(result: EngineResult, phase: string, code: string): void {
  expect(result).toEqual({ kind: 'setup_failed', phase, code });
}

describe('createEngineRunner', () => {
  const scratch: ScratchDirectory = useScratchDirectory();
  let clock: FakeClock;
  let fixture: EngineFixture;
  const saved = { canary: process.env['CANARY_AGENT'], path: process.env['PATH'] };

  beforeEach(async () => {
    clock = createFakeClock();
    fixture = await engineFixture({ base: scratch.path(), clock });
    process.env['CANARY_AGENT'] = canary;
  });

  afterEach(() => {
    clock.dispose();
    if (saved.canary === undefined) {
      delete process.env['CANARY_AGENT'];
    } else {
      process.env['CANARY_AGENT'] = saved.canary;
    }
  });

  async function withConfig(config: ReturnType<typeof sandboxConfig>): Promise<EngineFixture> {
    fixture = await engineFixture({ base: scratch.path(), clock, config });
    return fixture;
  }

  describe('refusals before any runtime call', () => {
    it('EngineRunner_RepositoryNotListed_RefusesWithNoRuntimeCall', async () => {
      const run = await withConfig(sandboxConfig({ repositories: new Map() }));
      const result = await run.run({ plan: jobPlan({ repo: 'https://elsewhere.example.com/x' }) });
      expectRefused(result, 'repository', 'repository_not_listed');
      expect(run.fake.calls).toEqual([]);
      expect(run.logs).toContainEqual({
        event: 'sandbox_refused',
        fields: { job_id: jobId, code: 'repository_not_listed' },
      });
    });

    it('EngineRunner_EngineFamilyNotConfigured_RefusesWithNoRuntimeCall', async () => {
      const run = await withConfig(sandboxConfig({ engines: new Map() }));
      expectRefused(await run.run(), 'image', 'engine_not_configured');
      expect(run.fake.calls).toEqual([]);
    });

    it('EngineRunner_SecretNameRefused_RefusesWithNoRuntimeCall', async () => {
      const secrets = new Map([['secret:path', new SecretValue(jobSecret)]]);
      const result = await fixture.run({ secrets });
      expectRefused(result, 'test', 'secret_name_refused');
      expect(fixture.fake.calls).toEqual([]);
    });

    it('EngineRunner_SecretNameCollision_RefusesWithNoRuntimeCall', async () => {
      const secrets = new Map([
        ['secret:a.b', new SecretValue('value-one-0001')],
        ['secret:a-b', new SecretValue('value-two-0002')],
      ]);
      expectRefused(await fixture.run({ secrets }), 'test', 'secret_name_collision');
      expect(fixture.fake.calls).toEqual([]);
    });

    it('EngineRunner_JobSecretEqualToRepositoryToken_RefusesWithNoRuntimeCall', async () => {
      const secrets = new Map([['secret:api.token', new SecretValue(repoToken)]]);
      expectRefused(await fixture.run({ secrets }), 'repository', 'credential_named_by_job');
      expect(fixture.fake.calls).toEqual([]);
    });

    it('EngineRunner_UnreadableRegistryCa_RefusesWithNoRuntimeCall', async () => {
      const run = await withConfig(
        sandboxConfig({
          registry: {
            url: 'https://registry.example.com',
            host: registryHost,
            port: 443,
            private: false,
            caFile: scratch.path(),
          },
        }),
      );
      expectRefused(await run.run(), 'repository', 'ca_unreadable');
      expect(run.fake.calls).toEqual([]);
    });

    it('EngineRunner_UnreadableRepositoryCa_RefusesWithNoRuntimeCall', async () => {
      const caFile = `${scratch.path()}/missing-ca.pem`;
      const run = await withConfig(
        sandboxConfig({
          repositories: new Map([[repoUrl, repositoryEntry({ caFile })]]),
        }),
      );
      expectRefused(await run.run(), 'repository', 'ca_unreadable');
      expect(run.fake.calls).toEqual([]);
    });

    it('EngineRunner_RepositorySecretUnset_RefusesWithNoRuntimeCall', async () => {
      const run = fixture;
      const withoutToken: EngineFixture['host'] = {
        ...run.host,
        secrets: { sources: run.host.secrets.sources, env: {}, log: () => undefined },
      };
      const result = await createEngineRunner(withoutToken).run(run.input);
      expectRefused(result, 'repository', 'credential_unavailable');
      expect(run.fake.calls).toEqual([]);
    });
  });

  describe('step order and arguments', () => {
    it('EngineRunner_WithPrepareOperation_StartsCheckoutInstallTestInOrder', async () => {
      const result = await fixture.run();
      expect(result).toEqual({ kind: 'finished', exitCode: 0 });
      expect(fixture.fake.attached).toEqual(['checkout', 'install', 'test']);
      expect(creates(fixture.fake)).toEqual([
        `evidgate-${jobId}-proxy-checkout`,
        `evidgate-${jobId}-checkout`,
        `evidgate-${jobId}-proxy-install`,
        `evidgate-${jobId}-install`,
        `evidgate-${jobId}-proxy-test`,
        `evidgate-${jobId}-test`,
      ]);
      expect(fixture.fake.containers.size).toBe(0);
      expect(fixture.fake.networks.size).toBe(0);
    });

    it('EngineRunner_NoPrepareOperation_SkipsTheInstallStep', async () => {
      const plan = jobPlan({
        operations: [{ stage: 'execute', operation: 'run_tests', selectors: [] }],
      });
      expect(await fixture.run({ plan })).toEqual({ kind: 'finished', exitCode: 0 });
      expect(fixture.fake.attached).toEqual(['checkout', 'test']);
      const test = stepCreates(fixture.fake)[1] ?? [];
      const argv = test.slice(test.indexOf('--') + 1);
      expect(argv.at(-1)).toBe(`/workspace/checkout/${'.'}`);
    });

    it('EngineRunner_UniformSteps_OnlyTheProxyIsConnectedToTheEgressNetwork', async () => {
      await fixture.run();
      const internal = `evidgate-${jobId}-int`;
      const external = `evidgate-${jobId}-ext`;
      for (const args of fixture.fake.calls.filter((call) => call[0] === 'create')) {
        expect(flagValues(args, '--network')).toEqual([internal]);
      }
      const connected = fixture.fake.calls.filter(
        (args) => args[0] === 'network' && args[1] === 'connect',
      );
      expect(connected).toEqual([
        ['network', 'connect', external, `evidgate-${jobId}-proxy-checkout`],
        ['network', 'connect', external, `evidgate-${jobId}-proxy-install`],
        ['network', 'connect', external, `evidgate-${jobId}-proxy-test`],
      ]);
    });

    it('EngineRunner_EveryContainerCreate_CarriesEveryHardeningFlag', async () => {
      await fixture.run();
      for (const args of fixture.fake.calls.filter((call) => call[0] === 'create')) {
        expect(flagValues(args, '--cap-drop')).toEqual(['ALL']);
        expect(flagValues(args, '--security-opt')).toEqual(['no-new-privileges']);
        expect(args).toContain('--read-only');
        expect(flagValues(args, '--user')).toEqual(['1000:1000']);
        const proxy = args.includes('--network-alias');
        expect(flagValues(args, '--pids-limit')).toEqual([proxy ? '128' : '512']);
        expect(flagValues(args, '--memory')).toEqual([proxy ? '256m' : '1024m']);
        expect(flagValues(args, '--memory-swap')).toEqual([proxy ? '256m' : '1024m']);
        expect(flagValues(args, '--log-driver')).toEqual(['none']);
        expect(flagValues(args, '--restart')).toEqual(['no']);
        expect(flagValues(args, '--ulimit')).toEqual(
          args.includes('--network-alias') ? ['core=0'] : ['core=0', 'fsize=2147483648'],
        );
        expect(args).toContain('--init');
        expect(args).toContain('--interactive');
        expect(flagValues(args, '--pull')).toEqual(['never']);
      }
    });

    it('EngineRunner_TestStep_MountsSpoolReporterAndShmOnlyThere', async () => {
      await fixture.run();
      const [checkout, install, test] = stepCreates(fixture.fake).map((args) =>
        flagValues(args, '--mount'),
      );
      expect(checkout).toEqual([`type=bind,source=${fixture.repoDirectory},target=/workspace`]);
      expect(install).toEqual([`type=bind,source=${fixture.repoDirectory},target=/workspace`]);
      expect(test).toEqual([
        `type=bind,source=${fixture.repoDirectory},target=/workspace`,
        `type=bind,source=${fixture.spoolDirectory},target=/spool`,
        'type=bind,source=/opt/evidgate/reporter,target=/opt/evidgate/node_modules/r,readonly',
      ]);
      const shm = stepCreates(fixture.fake).map((args) => flagValues(args, '--shm-size'));
      expect(shm).toEqual([[], [], ['1024m']]);
    });

    it('EngineRunner_MissingImage_PullsItBeforeCreatingANetwork', async () => {
      const image = `mcr.microsoft.com/playwright@${fixture.input.plan.engine.imageDigest}`;
      fixture.fake.missingImages.add(image);
      expect(await fixture.run()).toEqual({ kind: 'finished', exitCode: 0 });
      const kinds = fixture.fake.calls.map((args) => (args[0] === 'network' ? 'network' : args[0]));
      expect(fixture.fake.calls).toContainEqual(['pull', '--quiet', image]);
      expect(kinds.indexOf('pull')).toBeLessThan(kinds.indexOf('network'));
    });

    it('EngineRunner_ImageUnavailable_RefusesBeforeCreatingANetwork', async () => {
      const image = `mcr.microsoft.com/playwright@${fixture.input.plan.engine.imageDigest}`;
      fixture.fake.missingImages.add(image);
      fixture.fake.intercept = (args) => (args[0] === 'pull' ? { code: 1, stdout: '' } : undefined);
      expectRefused(await fixture.run(), 'image', 'image_unavailable');
      expect(fixture.fake.calls.some((args) => args[0] === 'network' && args[1] === 'create')).toBe(
        false,
      );
    });

    it('EngineRunner_NetworkCreateFails_RefusesWithNetworkFailed', async () => {
      fixture.fake.intercept = (args) =>
        args[0] === 'network' && args[1] === 'create' ? { code: 1, stdout: '' } : undefined;
      expectRefused(await fixture.run(), 'network', 'network_failed');
      expect(creates(fixture.fake)).toEqual([]);
    });
  });

  describe('proxy allow lists', () => {
    it('EngineRunner_EachStep_AllowsOnlyItsOwnHosts', async () => {
      await fixture.run();
      expect(allowedHosts(proxyCreate(fixture.fake, 'checkout'))).toEqual([repoHost]);
      expect(allowedHosts(proxyCreate(fixture.fake, 'install'))).toEqual([registryHost, appHost]);
      expect(allowedHosts(proxyCreate(fixture.fake, 'test'))).toEqual([appHost]);
      for (const step of ['checkout', 'install', 'test']) {
        const args = proxyCreate(fixture.fake, step);
        expect(flagValues(args, '--add-host')).toEqual(
          allowedHosts(args).map((host) =>
            host === repoHost
              ? `${host}:93.184.216.34`
              : `${host}:${host === registryHost ? '93.184.216.35' : '93.184.216.36'}`,
          ),
        );
        expect(flagValues(args, '--network-alias')).toEqual(['egress-proxy']);
      }
    });

    it('EngineRunner_RefusedOptionalHost_IsDroppedFromTheAllowList', async () => {
      const egress = [endpoint({ host: appHost }), endpoint({ host: 'blocked.example.com' })];
      fixture = await engineFixture({
        base: scratch.path(),
        clock,
        config: sandboxConfig({ egress }),
      });
      expect(await fixture.run()).toEqual({ kind: 'finished', exitCode: 0 });
      expect(allowedHosts(proxyCreate(fixture.fake, 'install'))).toEqual([registryHost, appHost]);
      expect(allowedHosts(proxyCreate(fixture.fake, 'test'))).toEqual([appHost]);
      expect(fixture.logs).toContainEqual({
        event: 'sandbox_egress_refused',
        fields: { job_id: jobId, code: 'install' },
      });
      expect(fixture.logs).toContainEqual({
        event: 'sandbox_egress_refused',
        fields: { job_id: jobId, code: 'test' },
      });
    });

    it('EngineRunner_RefusedRepositoryAddress_RefusesWithAddressRefused', async () => {
      fixture = await engineFixture({
        base: scratch.path(),
        clock,
        host: { lookup: () => Promise.resolve(['127.0.0.1']) },
      });
      expectRefused(await fixture.run(), 'network', 'address_refused');
      expect(creates(fixture.fake)).toEqual([]);
    });

    it('EngineRunner_RefusedRegistryAddress_RefusesAtTheInstallStep', async () => {
      const lookup = (host: string) =>
        Promise.resolve(host === registryHost ? ['10.0.0.5'] : ['93.184.216.34']);
      fixture = await engineFixture({ base: scratch.path(), clock, host: { lookup } });
      expectRefused(await fixture.run(), 'network', 'address_refused');
      expect(creates(fixture.fake)).toEqual([
        `evidgate-${jobId}-proxy-checkout`,
        `evidgate-${jobId}-checkout`,
      ]);
    });
  });

  describe('closed environment and secret placement', () => {
    it('EngineRunner_EachStepContainer_HasExactlyItsClosedEnvironment', async () => {
      const savedPath = saved.path;
      fixture.host.secrets.env['CANARY_AGENT'] = canary;
      await fixture.run();
      const [checkout, install, test] = stepCreates(fixture.fake).map((args) => envOf(args));
      expect(sorted(checkout?.keys() ?? [])).toEqual(sorted(baseNames));
      expect(sorted(install?.keys() ?? [])).toEqual(
        sorted([...baseNames, 'npm_config_cache', 'npm_config_update_notifier', 'REGISTRY_URL']),
      );
      expect(sorted(test?.keys() ?? [])).toEqual(
        sorted([...baseNames, 'CI', 'NODE_PATH', 'EVIDGATE_SPOOL_DIR', 'EVIDGATE_RUN_ID']),
      );
      for (const created of fixture.fake.calls.filter((args) => args[0] === 'create')) {
        const text = created.join('\n');
        expect(text).not.toContain(canary);
        expect(text).not.toContain(savedPath ?? '\u0000');
      }
      for (const input of Object.values(fixture.fake.inputs)) {
        expect(input).not.toContain(canary);
      }
    });

    it('EngineRunner_CaFiles_ArePassedOnlyToTheStepThatNeedsThem', async () => {
      const repositoryCa = await pemFile(scratch.path(), 'git-ca.pem');
      const registryCa = await pemFile(scratch.path(), 'registry-ca.pem');
      fixture = await engineFixture({
        base: scratch.path(),
        clock,
        config: sandboxConfig({
          repositories: new Map([[repoUrl, repositoryEntry({ caFile: repositoryCa })]]),
          registry: {
            url: 'https://registry.example.com',
            host: registryHost,
            port: 443,
            private: false,
            caFile: registryCa,
          },
        }),
      });
      await fixture.run();
      const [checkout, install, test] = stepCreates(fixture.fake).map((args) => envOf(args));
      expect(sorted(checkout?.keys() ?? [])).toEqual(sorted([...baseNames, 'GIT_CA_PEM']));
      expect(sorted(install?.keys() ?? [])).toEqual(
        sorted([
          ...baseNames,
          'npm_config_cache',
          'npm_config_update_notifier',
          'REGISTRY_URL',
          'REGISTRY_CA_PEM',
        ]),
      );
      expect(sorted(test?.keys() ?? [])).toEqual(
        sorted([...baseNames, 'CI', 'NODE_PATH', 'EVIDGATE_SPOOL_DIR', 'EVIDGATE_RUN_ID']),
      );
      expect(checkout?.get('GIT_CA_PEM')).toContain('BEGIN CERTIFICATE');
      expect(install?.get('REGISTRY_CA_PEM')).toContain('BEGIN CERTIFICATE');
    });

    it('EngineRunner_Secrets_AppearOnlyInTheTestStepInput', async () => {
      await fixture.run();
      const basic = Buffer.from(`x-access-token:${repoToken}`).toString('base64');
      expect(fixture.fake.inputs.checkout).toBe(`${basic}\n`);
      expect(fixture.fake.inputs.install).toBe('');
      expect(fixture.fake.inputs.test).toBe(`${JSON.stringify({ api_token: jobSecret })}\n`);
      const args = fixture.fake.calls.flat().join('\n');
      expect(args).not.toContain(repoToken);
      expect(args).not.toContain(basic);
      expect(args).not.toContain(jobSecret);
      expect(args).toContain(commit);
    });

    it('EngineRunner_NoRepositorySecret_CheckoutInputIsEmpty', async () => {
      fixture = await engineFixture({
        base: scratch.path(),
        clock,
        config: sandboxConfig({
          repositories: new Map([[repoUrl, repositoryWithoutSecret(repositoryEntry())]]),
        }),
      });
      expect(await fixture.run()).toEqual({ kind: 'finished', exitCode: 0 });
      expect(fixture.fake.inputs.checkout).toBe('\n');
      expect(fixture.fake.calls.flat().join('\n')).not.toContain(repoToken);
    });
  });

  describe('repository tokens', () => {
    const otherToken = 'token-of-the-other-repository';

    async function twoRepositories(secrets: ReadonlyMap<string, SecretValue>) {
      const other = { ...repositoryEntry(), url: `${repoUrl}-other`, secret: 'other-token' };
      return engineFixture({
        base: scratch.path(),
        clock,
        secrets,
        config: sandboxConfig({
          repositories: new Map([
            [repoUrl, repositoryEntry()],
            [other.url, other],
          ]),
        }),
        host: {
          secrets: {
            sources: new Map([
              ['git-token', { env: 'GIT_TOKEN' }],
              ['other-token', { env: 'OTHER_TOKEN' }],
            ]),
            env: { GIT_TOKEN: repoToken, OTHER_TOKEN: otherToken },
            log: () => undefined,
          },
        },
      });
    }

    it('EngineRunner_JobNamesAnotherRepositorysCredential_RefusesBeforeAnyContainer', async () => {
      fixture = await twoRepositories(new Map([['secret:other-token', new SecretValue('any')]]));
      expectRefused(await fixture.run(), 'repository', 'credential_named_by_job');
      expect(creates(fixture.fake)).toEqual([]);
    });

    it('EngineRunner_JobSecretEqualsAnotherRepositorysToken_RefusesBeforeAnyContainer', async () => {
      fixture = await twoRepositories(new Map([['secret:api.token', new SecretValue(otherToken)]]));
      expectRefused(await fixture.run(), 'repository', 'credential_named_by_job');
      expect(creates(fixture.fake)).toEqual([]);
    });
  });

  describe('limits of the config', () => {
    it('EngineRunner_JobAsksForMoreMemory_GetsTheConfiguredCeiling', async () => {
      fixture = await withConfig(
        sandboxConfig({ limits: { pids: 512, workspaceMb: 2048, cpus: 2, memoryMb: 512 } }),
      );
      await fixture.run();
      for (const args of stepCreates(fixture.fake)) {
        expect(flagValues(args, '--memory')).toEqual(['512m']);
      }
      expect(stepCreates(fixture.fake)).toHaveLength(3);
    });
  });

  describe('cleanup', () => {
    it('EngineRunner_FinishedJob_RemovesEverythingByLabels', async () => {
      await fixture.run();
      const filters = [
        '--filter',
        `label=evidgate.agent=${agentId}`,
        '--filter',
        `label=evidgate.job=${jobId}`,
      ];
      expect(fixture.fake.calls.at(-5)).toEqual(['ps', '-a', '-q', '--no-trunc', ...filters]);
      expect(fixture.fake.calls.at(-4)).toEqual(['network', 'ls', '-q', '--no-trunc', ...filters]);
      expect(fixture.fake.calls.at(-3)?.slice(0, 2)).toEqual(['network', 'rm']);
      expect(fixture.fake.calls.at(-2)).toEqual(['ps', '-a', '-q', '--no-trunc', ...filters]);
      expect(fixture.fake.calls.at(-1)).toEqual(['network', 'ls', '-q', '--no-trunc', ...filters]);
      expect(fixture.fake.containers.size).toBe(0);
      expect(fixture.fake.networks.size).toBe(0);
      expect(fixture.logs.some((entry) => entry.event === 'sandbox_resources_left')).toBe(false);
    });

    it('EngineRunner_ProxyNotRemoved_StopsBeforeTheNextStep', async () => {
      fixture.fake.stuckRemoval = true;
      expectRefused(await fixture.run(), 'network', 'proxy_not_removed');
      expect(creates(fixture.fake)).toEqual([
        `evidgate-${jobId}-proxy-checkout`,
        `evidgate-${jobId}-checkout`,
      ]);
    });

    it('EngineRunner_LastProxyNotRemoved_KeepsTheTestResult', async () => {
      fixture.fake.intercept = (args) =>
        args[0] === 'rm' && args.at(-1) === `evidgate-${jobId}-proxy-test`
          ? { code: 1, stdout: '' }
          : undefined;
      expect(await fixture.run()).toEqual({ kind: 'finished', exitCode: 0 });
    });

    it('EngineRunner_AbortedWhileAnEarlierJobIsRemoved_ReturnsAborted', async () => {
      const runner = createEngineRunner(fixture.host);
      fixture.fake.intercept = (args) =>
        args[0] === 'network' && args[1] === 'rm' ? { code: 1, stdout: '' } : undefined;
      await runner.run(fixture.input);
      const run = fixture.fake.run.bind(fixture.fake);
      let stuck = false;
      // The engine stops answering: the removal of the earlier job never ends.
      fixture.fake.run = (args, options) => {
        if (args[0] !== 'ps') {
          return run(args, options);
        }
        stuck = true;
        return new Promise(() => undefined);
      };
      const controller = new AbortController();
      const running = runner.run({ ...fixture.input, signal: controller.signal });
      await eventually(() => stuck, 'the removal of the earlier job');
      controller.abort();
      expect(await running).toEqual({ kind: 'aborted' });
    });

    it('EngineRunner_RemovalFails_AbandonsTheWorkspaceAndRunsNothingUntilItIsGone', async () => {
      let abandoned = 0;
      const workspace = { ...fixture.input.workspace, abandon: () => (abandoned += 1) };
      const runner = createEngineRunner(fixture.host);
      const run = () => runner.run({ ...fixture.input, workspace });
      fixture.fake.intercept = (args) =>
        args[0] === 'network' && args[1] === 'rm' ? { code: 1, stdout: '' } : undefined;

      expect(await run()).toEqual({ kind: 'finished', exitCode: 0 });
      expect(abandoned).toBe(1);
      expect(fixture.logs).toContainEqual({
        event: 'sandbox_resources_left',
        fields: { job_id: jobId },
      });
      const before = creates(fixture.fake).length;
      expectRefused(await run(), 'workspace', 'earlier_job_not_removed');
      expect(creates(fixture.fake)).toHaveLength(before);

      fixture.fake.intercept = undefined;
      expect(await run()).toEqual({ kind: 'finished', exitCode: 0 });
    });
  });
});
