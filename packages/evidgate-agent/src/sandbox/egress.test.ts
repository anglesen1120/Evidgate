// Address classification and name pinning: the proxy rules are written from these answers.
import { describe, expect, it } from 'vitest';

import { classifyAddress, pinEndpoints } from './egress.js';

const publicAnswer = () => Promise.resolve(['93.184.216.34']);

describe('classifyAddress', () => {
  it('classifyAddress_NeverReachableRanges_ReturnsNever', () => {
    for (const address of [
      '0.0.0.1',
      '127.0.0.1',
      '127.255.255.255',
      '169.254.169.254',
      '224.0.0.1',
      '240.0.0.1',
      '255.255.255.255',
    ]) {
      expect(classifyAddress(address)).toBe('never');
    }
  });

  it('classifyAddress_PrivateRanges_ReturnsPrivate', () => {
    for (const address of [
      '10.0.0.1',
      '172.16.0.1',
      '172.31.255.255',
      '192.168.0.1',
      '100.64.0.1',
      '198.18.0.1',
    ]) {
      expect(classifyAddress(address)).toBe('private');
    }
  });

  it('classifyAddress_PublicAndBoundaryAddresses_ReturnsPublic', () => {
    for (const address of [
      '1.1.1.1',
      '8.8.8.8',
      '9.255.255.255',
      '11.0.0.1',
      '172.15.255.255',
      '172.32.0.1',
      '192.169.0.1',
      '100.128.0.1',
      '198.20.0.1',
      '223.255.255.255',
    ]) {
      expect(classifyAddress(address)).toBe('public');
    }
  });

  it('classifyAddress_NotIpv4_ThrowsTypeError', () => {
    for (const value of ['::1', 'example.com', '300.1.1.1', '']) {
      expect(() => classifyAddress(value)).toThrow(TypeError);
    }
  });
});

describe('pinEndpoints', () => {
  it('pinEndpoints_Ipv4LiteralHost_UsesHostWithoutLookup', async () => {
    const lookup = () => Promise.reject(new Error('lookup must not be called'));

    const result = await pinEndpoints([{ host: '93.184.216.34', port: 443, private: false }], {
      lookup,
    });

    expect(result.refused).toEqual([]);
    expect(result.allowed).toEqual([
      { host: '93.184.216.34', port: 443, private: false, address: '93.184.216.34' },
    ]);
  });

  it('pinEndpoints_PrivateOrNeverLiteral_RefusedUnlessPrivateIsNotNever', async () => {
    const entries = [
      { host: '10.0.0.5', port: 443, private: false },
      { host: '10.0.0.6', port: 443, private: true },
      { host: '127.0.0.1', port: 443, private: true },
      { host: '169.254.169.254', port: 80, private: true },
    ];

    const result = await pinEndpoints(entries, { lookup: publicAnswer });

    expect(result.allowed).toEqual([
      { host: '10.0.0.6', port: 443, private: true, address: '10.0.0.6' },
    ]);
    expect(result.refused).toEqual([entries[0], entries[2], entries[3]]);
  });

  it('pinEndpoints_NameWithSeveralAnswers_PinsTheFirst', async () => {
    const seen: string[] = [];
    const lookup = (host: string) => {
      seen.push(host);
      return Promise.resolve(['93.184.216.34', '93.184.216.35']);
    };

    const result = await pinEndpoints([{ host: 'app.example.com', port: 443, private: false }], {
      lookup,
    });

    expect(seen).toEqual(['app.example.com']);
    expect(result.allowed[0]?.address).toBe('93.184.216.34');
  });

  it('pinEndpoints_LookupFailsOrReturnsNoIpv4_Refuses', async () => {
    const failing = (): Promise<readonly string[]> => Promise.reject(new Error('ENOTFOUND'));
    const noAnswers = (): Promise<readonly string[]> => Promise.resolve([]);
    const onlyIpv6 = (): Promise<readonly string[]> =>
      Promise.resolve(['2606:2800:220:1:248:1893:25c8:1946']);
    const entry = { host: 'app.example.com', port: 443, private: false };

    for (const lookup of [failing, noAnswers, onlyIpv6]) {
      const result = await pinEndpoints([entry], { lookup: lookup });
      expect(result.allowed).toEqual([]);
      expect(result.refused).toEqual([entry]);
    }
  });

  it('pinEndpoints_AnyNeverAnswer_RefusesEvenAfterPublicAnswer', async () => {
    const lookup = () => Promise.resolve(['93.184.216.34', '127.0.0.1']);
    const entry = { host: 'app.example.com', port: 443, private: true };

    const result = await pinEndpoints([entry], { lookup: lookup });

    expect(result.allowed).toEqual([]);
    expect(result.refused).toEqual([entry]);
  });

  it('pinEndpoints_AnyPrivateAnswer_RefusesUnlessEntryIsPrivate', async () => {
    const lookup = () => Promise.resolve(['93.184.216.34', '10.1.2.3']);
    const publicEntry = { host: 'app.example.com', port: 443, private: false };
    const privateEntry = { host: 'app.example.com', port: 443, private: true };

    const denied = await pinEndpoints([publicEntry], { lookup: lookup });
    const allowed = await pinEndpoints([privateEntry], { lookup: lookup });

    expect(denied.refused).toEqual([publicEntry]);
    expect(allowed.allowed).toEqual([{ ...privateEntry, address: '93.184.216.34' }]);
  });

  it('pinEndpoints_LookupSaysPrivateForPrivateEntry_AllowsAndPins', async () => {
    const lookup = () => Promise.resolve(['10.1.2.3']);
    const entry = { host: 'git.internal', port: 8443, private: true };

    const result = await pinEndpoints([entry], { lookup: lookup });

    expect(result.allowed).toEqual([{ ...entry, address: '10.1.2.3' }]);
  });

  it('pinEndpoints_AbortDuringALookupThatNeverAnswers_RefusesAtOnce', async () => {
    const controller = new AbortController();
    const lookup = () => new Promise<readonly string[]>(() => undefined);
    const entry = { host: 'slow.example.com', port: 443, private: false };

    const pending = pinEndpoints([entry], { lookup, signal: controller.signal });
    controller.abort();

    expect((await pending).refused).toEqual([entry]);
  });

  it('pinEndpoints_PublicAddressOfThisHost_Refuses', async () => {
    const entry = { host: 'me.example.com', port: 443, private: false };

    const result = await pinEndpoints([entry], {
      lookup: () => Promise.resolve(['93.184.216.34']),
      ownAddresses: new Set(['93.184.216.34']),
    });

    expect(result.refused).toEqual([entry]);
  });

  it('classifyAddress_CloudMetadataOutsideLinkLocal_IsNever', () => {
    expect(classifyAddress('100.100.100.200')).toBe('never');
    expect(classifyAddress('168.63.129.16')).toBe('never');
  });
});
