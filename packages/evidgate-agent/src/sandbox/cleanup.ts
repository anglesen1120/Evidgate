// Removes what a job left behind by its labels, never by a container or network name: the labels
// are the only identity the agent controls across a restarted engine and a reused host. Containers
// go first, because a network with a live endpoint cannot be removed.
import { systemClock, type Clock } from '../clock.js';

import type { ContainerRuntime } from './types.js';

const maxNetworkAttempts = 4;
const retryDelayMs = 100;
const idPattern = /^[0-9a-f]+$/;

function validateLabels(labels: readonly string[]): void {
  if (labels.length === 0) {
    throw new Error('removeLabelled needs at least one label');
  }
  for (const label of labels) {
    const separator = label.indexOf('=');
    if (separator <= 0 || separator === label.length - 1) {
      throw new Error('a label must be key=value');
    }
  }
}

function labelFilters(labels: readonly string[]): string[] {
  return labels.flatMap((label) => ['--filter', `label=${label}`]);
}

async function listedIds(
  runtime: ContainerRuntime,
  args: readonly string[],
): Promise<string[] | undefined> {
  try {
    const result = await runtime.run(args, {});
    if (result.code !== 0) {
      return undefined;
    }
    const lines = result.stdout
      .split('\n')
      .map((line) => line.trim())
      .filter((line) => line.length > 0);
    return lines.every((line) => idPattern.test(line)) ? lines : undefined;
  } catch {
    return undefined;
  }
}

async function removed(runtime: ContainerRuntime, args: readonly string[]): Promise<boolean> {
  try {
    const result = await runtime.run(args, { discardOutput: true });
    return result.code === 0;
  } catch {
    return false;
  }
}

async function removeNetworks(
  runtime: ContainerRuntime,
  filters: readonly string[],
  clock: Clock,
): Promise<void> {
  const signal = new AbortController().signal;
  for (let attempt = 0; attempt < maxNetworkAttempts; attempt += 1) {
    const networks = await listedIds(runtime, ['network', 'ls', '-q', '--no-trunc', ...filters]);
    if (networks === undefined || networks.length === 0) {
      return;
    }
    if (await removed(runtime, ['network', 'rm', ...networks])) {
      return;
    }
    if (attempt + 1 < maxNetworkAttempts) {
      try {
        await clock.sleep(retryDelayMs, signal);
      } catch {
        return;
      }
    }
  }
}

async function isClear(runtime: ContainerRuntime, filters: readonly string[]): Promise<boolean> {
  const containers = await listedIds(runtime, ['ps', '-a', '-q', '--no-trunc', ...filters]);
  if (containers === undefined || containers.length > 0) {
    return false;
  }
  const networks = await listedIds(runtime, ['network', 'ls', '-q', '--no-trunc', ...filters]);
  return networks !== undefined && networks.length === 0;
}

/** True when a container with all these labels is still listed, or the listing failed. */
export async function containersRemain(
  runtime: ContainerRuntime,
  labels: readonly string[],
): Promise<boolean> {
  validateLabels(labels);
  const filters = labelFilters(labels);
  const containers = await listedIds(runtime, ['ps', '-a', '-q', '--no-trunc', ...filters]);
  return containers === undefined || containers.length > 0;
}

/**
 * Removes every container, then every network, that carries all `key=value` labels. Resolves true
 * only when a final listing shows neither; false when anything is left or a listing failed. It
 * never rejects for an engine failure; an empty label list is refused before any call.
 */
export async function removeLabelled(
  runtime: ContainerRuntime,
  labels: readonly string[],
  clock: Clock = systemClock(),
): Promise<boolean> {
  validateLabels(labels);
  const filters = labelFilters(labels);
  try {
    const containers = await listedIds(runtime, ['ps', '-a', '-q', '--no-trunc', ...filters]);
    if (containers === undefined) {
      return false;
    }
    if (containers.length > 0) {
      await removed(runtime, ['rm', '-f', '-v', ...containers]);
    }
    await removeNetworks(runtime, filters, clock);
    return await isClear(runtime, filters);
  } catch {
    return false;
  }
}
