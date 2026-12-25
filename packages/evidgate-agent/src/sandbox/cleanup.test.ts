import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { createFakeClock, type FakeClock } from '../fakeClock.testing.js';

import { removeLabelled } from './cleanup.js';
import { createRecordingRuntime } from './recordingRuntime.testing.js';
import type { ContainerRuntime } from './types.js';

function lines(ids: readonly string[]): string {
  return ids.length === 0 ? '' : `${ids.join('\n')}\n`;
}

describe('removeLabelled', () => {
  let clock: FakeClock;

  beforeEach(() => {
    clock = createFakeClock();
  });

  afterEach(() => {
    clock.dispose();
  });

  it('removeLabelled_EveryLabel_PassesALabelFilterToEveryListing', async () => {
    const runtime = createRecordingRuntime(() => ({ code: 0, stdout: '' }));
    const labels = ['job=abc', 'role=test'];
    const filters = ['--filter', 'label=job=abc', '--filter', 'label=role=test'];
    await expect(removeLabelled(runtime, labels, clock)).resolves.toBe(true);
    expect(runtime.calls).toEqual([
      ['ps', '-a', '-q', '--no-trunc', ...filters],
      ['network', 'ls', '-q', '--no-trunc', ...filters],
      ['ps', '-a', '-q', '--no-trunc', ...filters],
      ['network', 'ls', '-q', '--no-trunc', ...filters],
    ]);
  });

  it('removeLabelled_ContainersAndNetworks_RemovesContainersFirstById', async () => {
    let containers = ['aaaa1111'];
    let networks = ['bbbb2222'];
    const runtime = createRecordingRuntime((args) => {
      if (args[0] === 'ps') {
        return { code: 0, stdout: lines(containers) };
      }
      if (args[0] === 'rm') {
        containers = [];
        return { code: 0, stdout: '' };
      }
      if (args[0] === 'network' && args[1] === 'ls') {
        return { code: 0, stdout: lines(networks) };
      }
      if (args[0] === 'network' && args[1] === 'rm') {
        networks = [];
        return { code: 0, stdout: '' };
      }
      return { code: 0, stdout: '' };
    });
    await expect(removeLabelled(runtime, ['job=abc'], clock)).resolves.toBe(true);
    const rmIndex = runtime.calls.findIndex((call) => call[0] === 'rm');
    const networkRmIndex = runtime.calls.findIndex(
      (call) => call[0] === 'network' && call[1] === 'rm',
    );
    expect(rmIndex).toBeGreaterThanOrEqual(0);
    expect(networkRmIndex).toBeGreaterThan(rmIndex);
    expect(runtime.calls[rmIndex]).toEqual(['rm', '-f', '-v', 'aaaa1111']);
    expect(runtime.calls[networkRmIndex]).toEqual(['network', 'rm', 'bbbb2222']);
  });

  it('removeLabelled_ContainerLeftAfterRemoval_ReturnsFalse', async () => {
    const runtime = createRecordingRuntime((args) =>
      args[0] === 'ps' ? { code: 0, stdout: 'aaaa1111\n' } : { code: 0, stdout: '' },
    );
    await expect(removeLabelled(runtime, ['job=abc'], clock)).resolves.toBe(false);
  });

  it('removeLabelled_NetworkLeftAfterRemoval_ReturnsFalse', async () => {
    const runtime = createRecordingRuntime((args) => {
      if (args[0] === 'ps') {
        return { code: 0, stdout: '' };
      }
      if (args[0] === 'network' && args[1] === 'ls') {
        return { code: 0, stdout: 'bbbb2222\n' };
      }
      return { code: 0, stdout: '' };
    });
    await expect(removeLabelled(runtime, ['job=abc'], clock)).resolves.toBe(false);
  });

  it('removeLabelled_FailedNetworkRemoval_RetriesThenSucceeds', async () => {
    let networkRmCalls = 0;
    const runtime = createRecordingRuntime((args) => {
      if (args[0] === 'ps') {
        return { code: 0, stdout: '' };
      }
      if (args[0] === 'network' && args[1] === 'ls') {
        return { code: 0, stdout: networkRmCalls >= 2 ? '' : 'bbbb2222\n' };
      }
      if (args[0] === 'network' && args[1] === 'rm') {
        networkRmCalls += 1;
        return { code: networkRmCalls === 1 ? 1 : 0, stdout: '' };
      }
      return { code: 0, stdout: '' };
    });
    await expect(removeLabelled(runtime, ['job=abc'], clock)).resolves.toBe(true);
    expect(networkRmCalls).toBe(2);
    expect(clock.sleeps).toEqual([100]);
  });

  it('removeLabelled_NetworkRemovalNeverSucceeds_ReturnsFalseAfterRetries', async () => {
    let networkRmCalls = 0;
    const runtime = createRecordingRuntime((args) => {
      if (args[0] === 'ps') {
        return { code: 0, stdout: '' };
      }
      if (args[0] === 'network' && args[1] === 'ls') {
        return { code: 0, stdout: 'bbbb2222\n' };
      }
      if (args[0] === 'network' && args[1] === 'rm') {
        networkRmCalls += 1;
        return { code: 1, stdout: '' };
      }
      return { code: 0, stdout: '' };
    });
    await expect(removeLabelled(runtime, ['job=abc'], clock)).resolves.toBe(false);
    expect(networkRmCalls).toBe(4);
    expect(clock.sleeps).toEqual([100, 100, 100]);
  });

  it('removeLabelled_ListingFails_ReturnsFalse', async () => {
    let psCalls = 0;
    const runtime = createRecordingRuntime((args) => {
      if (args[0] === 'ps') {
        psCalls += 1;
        if (psCalls === 1) {
          return { code: 0, stdout: '' };
        }
        return { code: 1, stdout: '' };
      }
      return { code: 0, stdout: '' };
    });
    await expect(removeLabelled(runtime, ['job=abc'], clock)).resolves.toBe(false);
    expect(runtime.calls.some((call) => call[0] === 'rm')).toBe(false);
  });

  it('removeLabelled_GarbageListing_ReturnsFalse', async () => {
    const runtime = createRecordingRuntime(() => ({ code: 0, stdout: 'not-an-id\n' }));
    await expect(removeLabelled(runtime, ['job=abc'], clock)).resolves.toBe(false);
    expect(runtime.calls.some((call) => call[0] === 'rm')).toBe(false);
  });

  it('removeLabelled_EmptyLabels_ThrowsBeforeAnyCall', async () => {
    const runtime = createRecordingRuntime(() => ({ code: 0, stdout: '' }));
    await expect(removeLabelled(runtime, [], clock)).rejects.toThrow(/label/i);
    expect(runtime.calls).toEqual([]);
  });

  it.each(['no-equals', '=value', 'key='])(
    'removeLabelled_MalformedLabel_ThrowsBeforeAnyCall',
    async (label) => {
      const runtime = createRecordingRuntime(() => ({ code: 0, stdout: '' }));
      await expect(removeLabelled(runtime, [label], clock)).rejects.toThrow(/label/i);
      expect(runtime.calls).toEqual([]);
    },
  );

  it('removeLabelled_RuntimeThrows_ReturnsFalse', async () => {
    const runtime: ContainerRuntime = {
      name: 'docker',
      run: () => Promise.reject(new Error('engine down')),
    };
    await expect(removeLabelled(runtime, ['job=abc'], clock)).resolves.toBe(false);
  });
});
