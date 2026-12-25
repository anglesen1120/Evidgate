// The proxy configuration: rule order decides which host and port pairs survive, and the host
// pattern must match the literal name and nothing else.
import { describe, expect, it } from 'vitest';

import { squidConfig } from './squid.js';
import type { Endpoint } from './types.js';

const publicEntry: Endpoint = { host: 'app.example.com', port: 443, private: false };
const privateEntry: Endpoint = { host: 'git.internal', port: 8443, private: true };

function linesOf(config: string): string[] {
  return config.trimEnd().split('\n');
}

function indexOf(lines: readonly string[], exact: string): number {
  const index = lines.indexOf(exact);
  expect(index, `missing rule: ${exact}`).toBeGreaterThanOrEqual(0);
  return index;
}

describe('squidConfig', () => {
  it('squidConfig_EmptyList_RendersOnlyDenyAllAndNeutralisesTheImage', () => {
    const config = squidConfig([]);
    const lines = linesOf(config);

    expect(lines).toContain('http_port 3128');
    expect(lines).toContain('cache deny all');
    expect(lines).toContain('access_log none');
    expect(lines).toContain('pid_filename none');
    expect(lines).toContain('coredump_dir /tmp');
    expect(lines).toContain('via off');
    expect(lines).toContain('forwarded_for delete');
    expect(lines).toContain('dns_nameservers 127.0.0.1');
    expect(lines).not.toContain('http_access allow all');
    expect(lines.filter((line) => line.startsWith('http_access '))).toEqual([
      'http_access deny manager',
      'http_access deny all',
    ]);
    // `manager` is squid's own: defining it again stops squid from starting.
    expect(lines.some((line) => line.startsWith('acl '))).toBe(false);
    expect(config.endsWith('\n')).toBe(true);
  });

  it('squidConfig_NonEmptyList_OrdersTheRulesSoNothingUnlistedOrForbiddenIsReached', () => {
    const lines = linesOf(squidConfig([publicEntry, privateEntry]));
    const manager = indexOf(lines, 'http_access deny manager');
    const notAllowed = indexOf(lines, 'http_access deny !allowed');
    const neverDst = lines.findIndex((line) => line.startsWith('http_access deny never_dst'));
    const allowPrivate = indexOf(lines, 'http_access allow pair1');
    const privateDst = lines.findIndex((line) => line.startsWith('http_access deny private_dst'));
    const allowPublic = indexOf(lines, 'http_access allow pair0');
    const denyAll = indexOf(lines, 'http_access deny all');

    expect(manager).toBeLessThan(notAllowed);
    expect(notAllowed).toBeLessThan(neverDst);
    expect(neverDst).toBeLessThan(allowPrivate);
    expect(allowPrivate).toBeLessThan(privateDst);
    expect(privateDst).toBeLessThan(allowPublic);
    expect(allowPublic).toBeLessThan(denyAll);
    expect(denyAll).toBe(lines.length - 1);
  });

  it('squidConfig_Always_DeniesNeverIpsAndPrivateRanges', () => {
    const lines = linesOf(squidConfig([publicEntry, privateEntry]));
    const never = lines.find((line) => line.startsWith('acl never_dst dst ')) ?? '';
    const priv = lines.find((line) => line.startsWith('acl private_dst dst ')) ?? '';

    for (const range of [
      '0.0.0.0/8',
      '127.0.0.0/8',
      '169.254.0.0/16',
      '224.0.0.0/4',
      '240.0.0.0/4',
      '::/128',
      '::1/128',
      'fe80::/10',
      'ff00::/8',
      'fd00:ec2::254/128',
    ]) {
      expect(never).toContain(range);
    }
    for (const range of [
      '10.0.0.0/8',
      '172.16.0.0/12',
      '192.168.0.0/16',
      '100.64.0.0/10',
      '198.18.0.0/15',
      'fc00::/7',
    ]) {
      expect(priv).toContain(range);
    }
  });

  it('squidConfig_EachEntry_MatchesExactHostAndItsOwnPortOnly', () => {
    const config = squidConfig([
      { host: 'app.example.com', port: 443, private: false },
      { host: 'app.example.com', port: 8080, private: false },
    ]);
    const lines = linesOf(config);
    const hostPattern = /^acl host0 dstdom_regex -n -i (\^.*\$$)/;
    const escaped = hostPattern.exec(lines.find((line) => line.startsWith('acl host0 ')) ?? '');
    const regex = new RegExp(escaped?.[1] ?? '');

    expect(escaped?.[1]).toBe('^app\\.example\\.com$');
    expect(regex.test('app.example.com')).toBe(true);
    expect(regex.test('appXexample.com')).toBe(false);
    expect(regex.test('evil.app.example.com')).toBe(false);
    expect(regex.test('app.example.com.evil')).toBe(false);
    expect(lines).toContain('acl port0 port 443');
    expect(lines).toContain('acl port1 port 8080');
    expect(lines).toContain('acl pair0 all-of host0 port0');
    expect(lines).toContain('acl pair1 all-of host1 port1');
    expect(lines).toContain('acl allowed any-of pair0 pair1');
  });

  it('squidConfig_PrivateEntries_DeniedPrivateDstOnlyAfterTheirAllow', () => {
    const lines = linesOf(squidConfig([privateEntry, publicEntry]));
    const allowPrivate = indexOf(lines, 'http_access allow pair0');
    const privateDst = lines.findIndex((line) => line.startsWith('http_access deny private_dst'));
    const allowPublic = indexOf(lines, 'http_access allow pair1');
    const allowedLine = lines.find((line) => line.startsWith('acl allowed ')) ?? '';

    expect(allowPrivate).toBeLessThan(privateDst);
    expect(privateDst).toBeLessThan(allowPublic);
    expect(allowedLine).toBe('acl allowed any-of pair0 pair1');
  });

  it('squidConfig_Ipv4LiteralEntry_MatchesLiteralAddress', () => {
    const lines = linesOf(squidConfig([{ host: '93.184.216.34', port: 443, private: false }]));

    expect(lines).toContain('acl host0 dstdom_regex -n -i ^93\\.184\\.216\\.34$');
    expect(lines).toContain('acl pair0 all-of host0 port0');
  });

  it('squidConfig_HostWithCharactersOutsideTheSet_Throws', () => {
    for (const host of [
      'App.example.com',
      'bad_host.example.com',
      'app.example.com:443',
      '*.example.com',
      'app example.com',
      'app\n.example.com',
      '',
    ]) {
      expect(() => squidConfig([{ host, port: 443, private: false }])).toThrow();
    }
  });

  it('squidConfig_PortOutsideRange_Throws', () => {
    for (const port of [0, 65536, -1, 1.5]) {
      expect(() => squidConfig([{ host: 'app.example.com', port, private: false }])).toThrow();
    }
  });
});
