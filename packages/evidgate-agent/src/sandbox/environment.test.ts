// The closed environment of a job's containers and the variable names a job's secrets get.
import { describe, expect, it } from 'vitest';

import { SecretValue } from '../secrets.js';

import { proxyAlias } from './containerArgs.js';
import { proxyEnvironment, secretEnvironment } from './environment.js';
import { proxyPort } from './squid.js';

function value(text: string): SecretValue {
  return new SecretValue(text);
}

describe('proxyEnvironment', () => {
  it('proxyEnvironment_Always_SetsEveryProxyVariableAndNothingElse', () => {
    const proxy = `http://${proxyAlias}:${String(proxyPort)}`;
    const direct = 'localhost,127.0.0.1,::1';
    expect(proxyEnvironment()).toEqual({
      NODE_USE_ENV_PROXY: '1',
      HTTP_PROXY: proxy,
      http_proxy: proxy,
      HTTPS_PROXY: proxy,
      https_proxy: proxy,
      NO_PROXY: direct,
      no_proxy: direct,
      FTP_PROXY: '',
      ftp_proxy: '',
      ALL_PROXY: '',
      all_proxy: '',
    });
  });
});

describe('secretEnvironment', () => {
  it('secretEnvironment_MixedPunctuation_BecomesUnderscoreVariableNames', () => {
    const result = secretEnvironment(
      new Map([
        ['secret:api.token', value('one-0001')],
        ['secret:NPM-TOKEN', value('two-0002')],
        ['secret:a/b.c:d', value('three-0003')],
      ]),
    );
    expect(result.ok).toBe(true);
    if (result.ok) {
      expect([...result.values.keys()]).toEqual(['api_token', 'NPM_TOKEN', 'a_b_c_d']);
      expect(result.values.get('api_token')?.reveal()).toBe('one-0001');
    }
  });

  it('secretEnvironment_ReservedOrAgentOwnNames_RefusesTheEnvironment', () => {
    const refused = [
      'secret:path',
      'secret:Home',
      'secret:ci',
      'secret:TMPDIR',
      'secret:NODE_OPTIONS',
      'secret:LD_PRELOAD',
      'secret:PLAYWRIGHT_BROWSERS_PATH',
      'secret:EVIDGATE_TOKEN',
      'secret:HTTP_PROXY',
      'secret:my_proxy',
    ];
    for (const reference of refused) {
      expect(secretEnvironment(new Map([[reference, value('value-0001')]]))).toEqual({
        ok: false,
        code: 'secret_name_refused',
      });
    }
  });

  it('secretEnvironment_EmptyName_RefusesTheEnvironment', () => {
    expect(secretEnvironment(new Map([['secret:', value('value-0001')]]))).toEqual({
      ok: false,
      code: 'secret_name_refused',
    });
  });

  it('secretEnvironment_TwoNamesThatNormaliseAlike_RefusesWithCollision', () => {
    const result = secretEnvironment(
      new Map([
        ['secret:a.b', value('value-0001')],
        ['secret:a-b', value('value-0002')],
      ]),
    );
    expect(result).toEqual({ ok: false, code: 'secret_name_collision' });
  });

  it('secretEnvironment_NoSecrets_IsEmptyAndOk', () => {
    const result = secretEnvironment(new Map());
    expect(result.ok).toBe(true);
    if (result.ok) {
      expect(result.values.size).toBe(0);
    }
  });
});
