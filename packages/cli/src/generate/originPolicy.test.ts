import { describe, expect, it } from 'vitest';

import { CliError } from '../errors.js';
import {
  classifyAddress,
  createOriginPolicy,
  parseOrigin,
  PolicyRefusal,
  type OriginPolicy,
  type Resolver,
} from './originPolicy.js';

function resolverFrom(
  answers: Readonly<Record<string, readonly string[]>>,
): Resolver & { readonly calls: string[] } {
  const calls: string[] = [];
  const resolve: Resolver = (host) => {
    calls.push(host);
    if (host in answers) {
      return Promise.resolve(answers[host] ?? []);
    }
    return Promise.reject(new Error('no such host'));
  };
  return Object.assign(resolve, { calls });
}

async function expectCliCode(promise: Promise<unknown>, code: string): Promise<CliError> {
  try {
    await promise;
  } catch (error) {
    expect(error).toBeInstanceOf(CliError);
    const cli = error as CliError;
    expect(cli.code).toBe(code);
    return cli;
  }
  throw new Error('expected a CliError');
}

async function expectRefusal(promise: Promise<unknown>): Promise<PolicyRefusal> {
  try {
    await promise;
  } catch (error) {
    expect(error).toBeInstanceOf(PolicyRefusal);
    return error as PolicyRefusal;
  }
  throw new Error('expected a PolicyRefusal');
}

describe('classifyAddress', () => {
  it('classifies public, private, loopback and blocked literals', () => {
    expect(classifyAddress('8.8.8.8')).toBe('public');
    expect(classifyAddress('2606:4700:4700::1111')).toBe('public');
    expect(classifyAddress('10.1.2.3')).toBe('private');
    expect(classifyAddress('172.16.0.1')).toBe('private');
    expect(classifyAddress('192.168.1.20')).toBe('private');
    expect(classifyAddress('fd12:3456::1')).toBe('private');
    expect(classifyAddress('127.0.0.1')).toBe('loopback');
    expect(classifyAddress('::1')).toBe('loopback');
    expect(classifyAddress('::ffff:127.0.0.1')).toBe('loopback');
  });

  it('blocks link-local, metadata, unspecified, multicast and tunnel ranges', () => {
    for (const address of [
      '169.254.169.254',
      '169.254.1.1',
      '::ffff:169.254.169.254',
      'fe80::1',
      '0.0.0.0',
      '::',
      '224.0.0.1',
      'ff02::1',
      '100.100.100.200',
      '168.63.129.16',
      'fd00:ec2::254',
      '2002:7f00:1::',
      '64:ff9b::7f00:1',
      'fe80::1%en0',
      'not-an-ip',
      '',
    ]) {
      expect(classifyAddress(address), address).toBe('blocked');
    }
  });
});

describe('parseOrigin', () => {
  it('normalises scheme, host case, default ports and trailing dot', () => {
    expect(parseOrigin('HTTP://Example.COM.:80')).toEqual({
      scheme: 'http',
      host: 'example.com',
      port: 80,
    });
    expect(parseOrigin('https://example.com')).toEqual({
      scheme: 'https',
      host: 'example.com',
      port: 443,
    });
    expect(parseOrigin('http://[::1]:8080')).toEqual({
      scheme: 'http',
      host: '::1',
      port: 8080,
    });
  });

  it('refuses non-http(s) schemes and unparseable values without echoing them', async () => {
    for (const value of [
      'ftp://example.com',
      'file:///etc/passwd',
      'javascript:alert(1)',
      'not a url',
    ]) {
      const error = await expectCliCode(
        Promise.resolve().then(() => parseOrigin(value)),
        'origin_not_allowed',
      );
      expect(error.message).not.toContain('passwd');
      expect(error.message).not.toContain('alert');
    }
  });
});

describe('createOriginPolicy start', () => {
  it('pins one address class across every approved host', async () => {
    const resolver = resolverFrom({
      'a.test': ['127.0.0.1'],
      'b.test': ['::1'],
    });
    const policy = createOriginPolicy({
      allowedOrigins: ['http://a.test:3000', 'http://b.test:3001'],
      resolver,
    });
    await expect(policy.start()).resolves.toBe('loopback');
    expect(resolver.calls).toEqual(['a.test', 'b.test']);
  });

  it('refuses approved hosts resolving to different address classes', async () => {
    const resolver = resolverFrom({
      'a.test': ['8.8.8.8'],
      'b.test': ['10.0.0.5'],
    });
    const policy = createOriginPolicy({
      allowedOrigins: ['http://a.test', 'http://b.test'],
      resolver,
    });
    await expectCliCode(policy.start(), 'origin_not_allowed');
  });

  it('refuses one host whose answers mix classes', async () => {
    const resolver = resolverFrom({ 'mixed.test': ['8.8.8.8', '10.0.0.5'] });
    const policy = createOriginPolicy({
      allowedOrigins: ['https://mixed.test'],
      resolver,
    });
    await expectCliCode(policy.start(), 'origin_not_allowed');
  });

  it('refuses a metadata or loopback-pinned approved origin without querying DNS', async () => {
    for (const allowed of [
      'http://169.254.169.254',
      'http://[fd00:ec2::254]',
      'http://[::ffff:169.254.169.254]',
      'http://[fe80::1]',
    ]) {
      const resolver = resolverFrom({});
      const policy = createOriginPolicy({ allowedOrigins: [allowed], resolver });
      await expectCliCode(policy.start(), 'origin_not_allowed');
      expect(resolver.calls).toEqual([]);
    }
  });

  it('refuses a host that resolves to a link-local address', async () => {
    const policy = createOriginPolicy({
      allowedOrigins: ['http://rebind.test'],
      resolver: resolverFrom({ 'rebind.test': ['169.254.169.254'] }),
    });
    await expectCliCode(policy.start(), 'origin_not_allowed');
  });

  it('refuses an empty allowlist, an unresolvable host, and a non-origin entry', async () => {
    await expectCliCode(
      createOriginPolicy({ allowedOrigins: [], resolver: resolverFrom({}) }).start(),
      'origin_not_allowed',
    );
    await expectCliCode(
      createOriginPolicy({
        allowedOrigins: ['http://missing.test'],
        resolver: resolverFrom({}),
      }).start(),
      'origin_not_allowed',
    );
    await expectCliCode(
      Promise.resolve().then(() =>
        createOriginPolicy({ allowedOrigins: ['ftp://a.test'], resolver: resolverFrom({}) }),
      ),
      'origin_not_allowed',
    );
  });
});

describe('createOriginPolicy connectTarget and allowsUrl', () => {
  const allowed = ['http://127.0.0.1:3000'];
  const started = async (
    allowedOrigins: readonly string[],
    resolver: Resolver,
  ): Promise<OriginPolicy> => {
    const policy = createOriginPolicy({ allowedOrigins, resolver });
    await policy.start();
    return policy;
  };

  it('returns the pinned IP for an allowed literal host without resolving again', async () => {
    const resolver = resolverFrom({});
    const policy = await started(allowed, resolver);
    await expect(policy.connectTargets('127.0.0.1', 3000)).resolves.toEqual(['127.0.0.1']);
    expect(resolver.calls).toEqual([]);
  });

  it('refuses a host or port outside the allowlist before resolving', async () => {
    const resolver = resolverFrom({});
    const policy = await started(allowed, resolver);
    expect((await expectRefusal(policy.connectTargets('127.0.0.1', 3001))).reason).toBe(
      'origin_not_allowed',
    );
    expect((await expectRefusal(policy.connectTargets('example.com', 80))).reason).toBe(
      'origin_not_allowed',
    );
    expect(resolver.calls).toEqual([]);
  });

  it('refuses every connection before start has pinned the origins', async () => {
    const policy = createOriginPolicy({ allowedOrigins: allowed, resolver: resolverFrom({}) });
    expect((await expectRefusal(policy.connectTargets('127.0.0.1', 3000))).reason).toBe(
      'origin_not_allowed',
    );
  });

  it('refuses a rebinding host that now resolves to a private address', async () => {
    let answer = '127.0.0.1';
    const resolver: Resolver = () => Promise.resolve([answer]);
    const policy = await started(['http://pinned.test:3000'], resolver);
    await expect(policy.connectTargets('pinned.test', 3000)).resolves.toEqual(['127.0.0.1']);
    answer = '10.0.0.7';
    expect((await expectRefusal(policy.connectTargets('pinned.test', 3000))).reason).toBe(
      'address_class_changed',
    );
    answer = '169.254.169.254';
    expect((await expectRefusal(policy.connectTargets('pinned.test', 3000))).reason).toBe(
      'address_blocked',
    );
    answer = '127.0.0.1';
    await expect(policy.connectTargets('pinned.test', 3000)).resolves.toEqual(['127.0.0.1']);
  });

  it('returns every validated address in resolver order so the caller can try each', async () => {
    const policy = await started(['http://localhost:3000'], () =>
      Promise.resolve(['::1', '127.0.0.1']),
    );
    await expect(policy.connectTargets('localhost', 3000)).resolves.toEqual(['::1', '127.0.0.1']);
  });

  it('refuses a mixed-class answer as a whole rather than returning its valid subset', async () => {
    let answers = ['127.0.0.1'];
    const policy = await started(['http://localhost:3000'], () => Promise.resolve(answers));
    answers = ['127.0.0.1', '10.0.0.1'];
    expect((await expectRefusal(policy.connectTargets('localhost', 3000))).reason).toBe(
      'address_class_changed',
    );
  });

  it('refuses a later answer that leaves the pinned class', async () => {
    let answers = ['127.0.0.1'];
    const policy = await started(['http://pinned.test:3000'], () => Promise.resolve(answers));
    answers = ['127.0.0.1', '10.0.0.1'];
    expect((await expectRefusal(policy.connectTargets('pinned.test', 3000))).reason).toBe(
      'address_class_changed',
    );
  });

  it('refuses a host that becomes unresolvable', async () => {
    let fail = false;
    const resolver: Resolver = () =>
      fail ? Promise.reject(new Error('ENOTFOUND')) : Promise.resolve(['127.0.0.1']);
    const policy = await started(['http://pinned.test:3000'], resolver);
    fail = true;
    expect((await expectRefusal(policy.connectTargets('pinned.test', 3000))).reason).toBe(
      'unresolvable',
    );
  });

  it('allows ws(s) as its http(s) twin and refuses other schemes and ports', async () => {
    const policy = await started(
      ['http://127.0.0.1:3000', 'https://secure.test'],
      resolverFrom({ 'secure.test': ['127.0.0.1'] }),
    );
    expect(policy.allowsUrl('http://127.0.0.1:3000/path?q=1')).toBe(true);
    expect(policy.allowsUrl('ws://127.0.0.1:3000/socket')).toBe(true);
    expect(policy.allowsUrl('https://secure.test/')).toBe(true);
    expect(policy.allowsUrl('wss://secure.test/socket')).toBe(true);
    expect(policy.allowsUrl('http://127.0.0.1:3001/')).toBe(false);
    expect(policy.allowsUrl('https://127.0.0.1:3000/')).toBe(false);
    expect(policy.allowsUrl('http://127.0.0.1:3000.evil.test/')).toBe(false);
    expect(policy.allowsUrl('data:text/plain,hello')).toBe(false);
    expect(policy.allowsUrl('blob:http://127.0.0.1:3000/x')).toBe(false);
    expect(policy.allowsUrl('file:///etc/passwd')).toBe(false);
    expect(policy.allowsUrl('not a url')).toBe(false);
  });
});
