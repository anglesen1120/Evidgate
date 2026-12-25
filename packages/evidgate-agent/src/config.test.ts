// `evidgate-agent.yaml` names the API, the identity and where the key and secrets live; unknown
// keys are refused and a parse error never repeats what the file held.
import { join } from 'node:path';

import { describe, expect, it, vi } from 'vitest';

import { loadConfig, parseConfig } from './config.js';
import { useScratchDirectory } from './scratchDirectory.testing.js';

const identity = '018f0000-0000-7000-8000-00000000a9e1';
const base = [
  'api_url: https://api.evidgate.test',
  `identity_id: ${identity}`,
  'key_file: keys/agent.pem',
  'secrets:',
  '  token:',
  '    env: AGENT_TOKEN',
  '  bundle:',
  '    file: secrets/bundle.txt',
].join('\n');

function errorOf(text: string, baseDirectory = '/srv/agent'): Error & { code?: string } {
  try {
    parseConfig(text, baseDirectory);
  } catch (error) {
    if (error instanceof Error) {
      return error;
    }
    throw new Error('parseConfig threw a non-Error');
  }
  throw new Error('the configuration was accepted');
}

describe('parseConfig', () => {
  it('accepts the full configuration and resolves paths against its directory', () => {
    const config = parseConfig(base, '/srv/agent');

    expect(config.apiUrl).toBe('https://api.evidgate.test');
    expect(config.identityId).toBe(identity);
    expect(config.keyFile).toBe('/srv/agent/keys/agent.pem');
    expect(config.secrets.get('token')).toEqual({ env: 'AGENT_TOKEN' });
    expect(config.secrets.get('bundle')).toEqual({ file: '/srv/agent/secrets/bundle.txt' });
    expect(Object.isFrozen(config)).toBe(true);
  });

  it('accepts timeout defaults and bounds', () => {
    const defaults = parseConfig(base, '/srv/agent');
    expect(defaults.stopTimeoutS).toBe(600);
    expect(defaults.deliveryTimeoutS).toBe(600);
    const bounded = parseConfig(
      `${base}\nstop_timeout_s: 5\ndelivery_timeout_s: 86400\n`,
      '/srv/agent',
    );
    expect(bounded.stopTimeoutS).toBe(5);
    expect(bounded.deliveryTimeoutS).toBe(86_400);
    expect(() => parseConfig(`${base}\nstop_timeout_s: 0\n`, '/srv/agent')).toThrow(
      /stop_timeout_s/,
    );
  });

  it('accepts loopback http and https roots, stripping trailing slashes', () => {
    for (const url of [
      'http://localhost:8080/',
      'http://127.0.0.1:8080//',
      'http://[::1]:8080',
      'https://api.evidgate.test/',
    ]) {
      const config = parseConfig(base.replace('https://api.evidgate.test', url), '/srv/agent');

      expect(config.apiUrl.endsWith('/')).toBe(false);
      expect(config.apiUrl.startsWith('http')).toBe(true);
    }
  });

  it('refuses an unknown top-level key and names the known keys', () => {
    const error = errorOf(`${base}\nextra_member: true`);

    expect(error.code).toBe('invalid_config');
    expect(error.message).toContain('the file has an unknown key');
    expect(error.message).toContain('api_url, identity_id, key_file, secrets');
  });

  it('refuses an unknown key inside a secret source entry', () => {
    const text = base.replace(
      '  token:\n    env: AGENT_TOKEN',
      '  token:\n    env: AGENT_TOKEN\n    extra: x',
    );

    const error = errorOf(text);

    expect(error.message).toContain('secrets.token has an unknown key');
    expect(error.message).toContain('env, file');
  });

  it('refuses a __proto__ key without polluting prototypes', () => {
    const text = [
      'api_url: https://api.evidgate.test',
      `identity_id: ${identity}`,
      'key_file: keys/agent.pem',
      '__proto__:',
      '  polluted: true',
      'secrets:',
      '  token:',
      '    env: AGENT_TOKEN',
    ].join('\n');

    const error = errorOf(text);

    expect(error.message).toContain('the file has an unknown key');
    expect(Object.prototype).not.toHaveProperty('polluted');
    // Positive control: the same document without that key is accepted.
    const accepted = parseConfig(text.replace('__proto__:\n  polluted: true\n', ''), '/srv/agent');
    expect(accepted.secrets.get('token')).toEqual({ env: 'AGENT_TOKEN' });
  });

  it('refuses a value read as an unknown tag without printing the line', () => {
    const warnings = vi.spyOn(process, 'emitWarning').mockImplementation(() => undefined);
    const pasted = '!Tr0ub4dor-x9';

    const error = errorOf(`${base}\nextra: ${pasted}`);

    expect(error.message).toContain('not valid YAML');
    expect(error.message).not.toContain('Tr0ub4dor');
    expect(warnings).not.toHaveBeenCalled();
    warnings.mockRestore();
  });

  it('refuses a YAML alias even when it points at a known member', () => {
    const text = [
      'api_url: &api https://api.evidgate.test',
      `identity_id: ${identity}`,
      'key_file: *api',
    ].join('\n');

    const error = errorOf(text);

    expect(error.message).toContain('not valid YAML');
  });

  it('refuses http to a non-loopback host', () => {
    const error = errorOf(base.replace('https://api.evidgate.test', 'http://api.example.com'));

    expect(error.message).toContain('http: is only allowed for loopback hosts');
  });

  it('refuses userinfo, query and fragment in api_url without quoting them', () => {
    const credentials = 'supersecretvalue';
    const userInfoUrl = new URL('https://api.evidgate.test');
    userInfoUrl.username = 'agent';
    userInfoUrl.password = credentials;
    const withUserInfo = errorOf(base.replace('https://api.evidgate.test', userInfoUrl.href));
    const withQuery = errorOf(
      base.replace('https://api.evidgate.test', `https://api.evidgate.test?token=${credentials}`),
    );
    const withFragment = errorOf(
      base.replace('https://api.evidgate.test', `https://api.evidgate.test#${credentials}`),
    );

    expect(withUserInfo.message).toContain('must not contain userinfo');
    expect(withQuery.message).toContain('must not contain a query or fragment');
    expect(withFragment.message).toContain('must not contain a query or fragment');
    for (const error of [withUserInfo, withQuery, withFragment]) {
      expect(error.message).not.toContain(credentials);
    }
  });

  it('refuses a secret with both env and file, and one with neither', () => {
    const both = errorOf(
      base.replace(
        '  token:\n    env: AGENT_TOKEN',
        '  token:\n    env: AGENT_TOKEN\n    file: secrets/token.txt',
      ),
    );
    const neither = errorOf(base.replace('  token:\n    env: AGENT_TOKEN', '  token: {}'));

    expect(both.message).toContain('secrets.token needs exactly one of env and file');
    expect(neither.message).toContain('secrets.token needs exactly one of env and file');
  });

  it('refuses a bad identity_id but not the valid lower-case UUID', () => {
    for (const bad of ['018F0000-0000-7000-8000-00000000A9E1', 'not-a-uuid', '']) {
      const error = errorOf(base.replace(identity, bad));
      expect(error.message).toMatch(/identity_id/);
    }
    const good = parseConfig(base, '/srv/agent');
    expect(good.identityId).toBe(identity);
  });

  it('refuses a bad secret env name', () => {
    const error = errorOf(base.replace('env: AGENT_TOKEN', 'env: "9BAD-NAME"'));

    expect(error.message).toContain('secrets.token.env is not a variable name');
  });

  it('refuses a non-mapping root', () => {
    const error = errorOf('- one\n- two\n');

    expect(error.message).toContain('the file must be a mapping');
  });

  it('reports a parse error by position without quoting file content', () => {
    const sentinel = 'leakedsecretvalue';
    const error = errorOf(`api_url: "https://api.evidgate.test/${sentinel}\nidentity_id: [\n`);

    expect(error.code).toBe('invalid_config');
    expect(error.message).toContain('the file is not valid YAML');
    expect(error.message).not.toContain(sentinel);
  });
});

describe('loadConfig', () => {
  const scratch = useScratchDirectory();

  it('resolves key_file and file secrets against the configuration file directory', async () => {
    const path = await scratch.write('evidgate-agent.yaml', base);

    const config = await loadConfig(path);

    expect(config.keyFile).toBe(join(scratch.path(), 'keys/agent.pem'));
    expect(config.secrets.get('bundle')).toEqual({
      file: join(scratch.path(), 'secrets/bundle.txt'),
    });
  });

  it('names the path and failure when the file cannot be read', async () => {
    const missing = join(scratch.path(), 'absent.yaml');

    const error = await loadConfig(missing).then(
      () => new Error('the missing config was accepted'),
      (reason: unknown) => reason,
    );

    expect(error).toBeInstanceOf(Error);
    if (error instanceof Error) {
      expect(error.message).toContain('cannot read');
      expect(error.message).toContain('absent.yaml');
      expect(error.message).toContain('ENOENT');
    }
  });
});
