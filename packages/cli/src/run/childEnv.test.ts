import { describe, expect, it } from 'vitest';

import { delegationEnvName } from '../uploadDelegation.js';
import { buildChildEnv, passedThroughEnv } from './childEnv.js';

import type { ChildRunSettings } from './childEnv.js';

const settings: ChildRunSettings = {
  apiUrl: 'https://evidgate.example.test',
  project: 'shop',
  spoolDir: '/spool',
  targetEnv: 'staging',
  spoolMaxBytes: 1024,
};
const runId = 'eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee';

// Names are assembled so no secret-shaped literal sits in the source.
const credentials: Record<string, string> = {
  [['EVIDGATE', 'DEV', 'TOKEN'].join('_')]: 'dev-value-1',
  [['EVIDGATE', 'INGEST', 'TOKEN'].join('_')]: 'ingest-value-2',
  [['EVIDGATE', 'API', 'TOKEN'].join('_')]: 'api-value-3',
  NODE_OPTIONS: '--require /tmp/hook.js',
  AWS_SECRET_ACCESS_KEY: 'aws-value-4',
  GITHUB_TOKEN: 'gh-value-5',
};

describe('buildChildEnv', () => {
  it('BuildChildEnv_ParentHoldsCredentialsAndOtherVars_NoneReachesTheChild', () => {
    const parent = { PATH: '/usr/bin', HOME: '/home/dev', ...credentials };

    const env = buildChildEnv(parent, settings, 'linux');

    expect(env['PATH']).toBe('/usr/bin');
    expect(env['HOME']).toBe('/home/dev');
    for (const [name, value] of Object.entries(credentials)) {
      expect(env).not.toHaveProperty(name);
      expect(Object.values(env)).not.toContain(value);
    }
  });

  it('BuildChildEnv_EveryPassedThroughName_IsCopiedWhenPresentAndOmittedWhenAbsent', () => {
    const parent = Object.fromEntries(passedThroughEnv.map((name) => [name, `v-${name}`]));

    expect(buildChildEnv(parent, settings, 'linux')).toMatchObject(parent);
    expect(Object.keys(buildChildEnv({}, settings, 'linux')).sort()).toEqual([
      'EVIDGATE_API_URL',
      'EVIDGATE_PROJECT',
      'EVIDGATE_SPOOL_DIR',
      'EVIDGATE_SPOOL_MAX_BYTES',
      'EVIDGATE_TARGET_ENV',
    ]);
  });

  it('BuildChildEnv_ParentEvidgateSettings_AreReplacedByTheRunsOwn', () => {
    const parent = {
      EVIDGATE_API_URL: 'https://other.example.test',
      EVIDGATE_PROJECT: 'other',
      EVIDGATE_SPOOL_DIR: '/elsewhere',
      EVIDGATE_TARGET_ENV: 'prod',
      EVIDGATE_SPOOL_MAX_BYTES: '1',
    };

    const env = buildChildEnv(parent, settings, 'linux');

    expect(env).toEqual({
      EVIDGATE_API_URL: settings.apiUrl,
      EVIDGATE_PROJECT: 'shop',
      EVIDGATE_SPOOL_DIR: '/spool',
      EVIDGATE_TARGET_ENV: 'staging',
      EVIDGATE_SPOOL_MAX_BYTES: '1024',
    });
  });

  it('BuildChildEnv_AttachmentDirsOfTheParent_ArePassedOn', () => {
    const env = buildChildEnv({ EVIDGATE_ATTACHMENT_DIRS: '/a:/b' }, settings, 'linux');

    expect(env['EVIDGATE_ATTACHMENT_DIRS']).toBe('/a:/b');
  });

  it('BuildChildEnv_WithRunId_SetsRunAndDelegation', () => {
    const env = buildChildEnv({}, { ...settings, runId }, 'linux');

    expect(env['EVIDGATE_RUN_ID']).toBe(runId);
    expect(env[delegationEnvName]).toBe('ipc');
  });

  it('BuildChildEnv_WithoutRunId_NeverDelegatesEvenIfTheParentSaysSo', () => {
    const parent = { EVIDGATE_RUN_ID: runId, [delegationEnvName]: 'ipc' };

    const env = buildChildEnv(parent, settings, 'linux');

    expect(env).not.toHaveProperty('EVIDGATE_RUN_ID');
    expect(env).not.toHaveProperty(delegationEnvName);
  });

  it('BuildChildEnv_WindowsExtras_PassOnWin32Only', () => {
    const parent = { SystemRoot: 'C:\\Windows', TEMP: 'C:\\Temp', ProgramData: 'C:\\PD' };

    expect(buildChildEnv(parent, settings, 'win32')).toMatchObject(parent);
    for (const name of Object.keys(parent)) {
      expect(buildChildEnv(parent, settings, 'darwin')).not.toHaveProperty(name);
    }
  });

  it('BuildChildEnv_Win32_StillDropsCredentials', () => {
    const env = buildChildEnv({ SystemRoot: 'C:\\Windows', ...credentials }, settings, 'win32');

    expect(env['SystemRoot']).toBe('C:\\Windows');
    for (const name of Object.keys(credentials)) expect(env).not.toHaveProperty(name);
  });
});
