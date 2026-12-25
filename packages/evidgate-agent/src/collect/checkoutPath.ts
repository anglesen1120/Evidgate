// The artifact paths a container reports are untrusted: a request may name a link, a named pipe
// or a path that leaves the checkout. Every component from the checkout root is inspected with
// `lstat` first, then the last one is opened without following a link and `fstat`ed to confirm it
// is the same regular file; the CLI's upload guard re-opens and compares dev/ino once more.
import { constants as fsConstants, type Stats } from 'node:fs';
import { lstat, open, type FileHandle } from 'node:fs/promises';
import { join } from 'node:path';

import { errnoName, type UploadFile } from '@evidgate/cli/shared';

import { CollectRefusal } from './refusal.js';

/** Where the job's containers mount the checkout the agent's workspace holds. */
export const checkoutMount = '/workspace/checkout';

const checkoutName = 'checkout';
const readonlyFlags =
  fsConstants.O_RDONLY | (fsConstants.O_NOFOLLOW ?? 0) | (fsConstants.O_NONBLOCK ?? 0);

/** The checkout-relative segments of a container path, or `undefined` when it is not one. */
export function checkoutSegments(containerPath: string): readonly string[] | undefined {
  const prefix = `${checkoutMount}/`;
  if (!containerPath.startsWith(prefix)) {
    return undefined;
  }
  const segments = containerPath.slice(prefix.length).split('/');
  if (segments.some((segment) => segment === '' || segment === '.' || segment === '..')) {
    return undefined;
  }
  return segments;
}

/** One `allow_paths` entry as segments; an absolute or escaping entry admits nothing. */
export function relativeSegments(allowPath: string): readonly string[] | undefined {
  const segments = allowPath.split('/');
  return segments.some((segment) => segment === '' || segment === '.' || segment === '..')
    ? undefined
    : segments;
}

/** `allow_paths` parsed once; a malformed entry is dropped, which never widens the list. */
export function parseAllowPaths(allowPaths: readonly string[]): readonly (readonly string[])[] {
  const parsed: (readonly string[])[] = [];
  for (const allowPath of allowPaths) {
    const segments = relativeSegments(allowPath);
    if (segments !== undefined) {
      parsed.push(segments);
    }
  }
  return parsed;
}

/** A checkout-relative file is allowed when its segments start with one allow-list entry. */
export function isAllowed(
  segments: readonly string[],
  allow: readonly (readonly string[])[],
): boolean {
  return allow.some(
    (prefix) =>
      prefix.length <= segments.length &&
      prefix.every((segment, index) => segments[index] === segment),
  );
}

/**
 * Opens the checkout file the segments name. The checkout root and every component below it
 * must be a real directory or file (no link), the last a regular file, and the opened descriptor
 * must still be the same object the walk inspected. The caller owns the returned descriptor.
 */
export async function openCheckedFile(
  workspaceDirectory: string,
  segments: readonly string[],
  containerPath: string,
): Promise<UploadFile> {
  if (segments.length === 0) {
    throw new CollectRefusal('path_refused', true);
  }
  const root = join(workspaceDirectory, checkoutName);
  let info = await inspect(root);
  if (info.isSymbolicLink()) {
    throw new CollectRefusal('path_link', true);
  }
  if (!info.isDirectory()) {
    throw new CollectRefusal('path_refused', true);
  }
  let path = root;
  for (const [index, segment] of segments.entries()) {
    path = join(path, segment);
    const current = await inspect(path);
    if (current.isSymbolicLink()) {
      throw new CollectRefusal('path_link', true);
    }
    const last = index === segments.length - 1;
    if (last && !current.isFile()) {
      throw new CollectRefusal('path_not_regular', true);
    }
    if (!last && !current.isDirectory()) {
      throw new CollectRefusal('path_not_directory', true);
    }
    info = current;
  }
  return await openVerified(path, containerPath, info);
}

async function inspect(path: string): Promise<Stats> {
  try {
    return await lstat(path);
  } catch (error) {
    const code = errnoName(error);
    const missing = code === 'ENOENT' || code === 'ENOTDIR';
    throw new CollectRefusal(missing ? 'path_missing' : 'path_unreadable', false);
  }
}

async function openVerified(
  path: string,
  containerPath: string,
  inspected: Stats,
): Promise<UploadFile> {
  let handle: FileHandle;
  try {
    handle = await open(path, readonlyFlags);
  } catch (error) {
    const code = errnoName(error);
    throw new CollectRefusal(code === 'ELOOP' ? 'path_link' : 'path_unreadable', code === 'ELOOP');
  }
  try {
    const stats = await handle.stat();
    if (!stats.isFile()) {
      throw new CollectRefusal('path_not_regular', true);
    }
    if (stats.dev !== inspected.dev || stats.ino !== inspected.ino) {
      throw new CollectRefusal('path_changed', true);
    }
    return {
      path: containerPath,
      realPath: path,
      size: stats.size,
      dev: stats.dev,
      ino: stats.ino,
      handle,
    };
  } catch (error) {
    await handle.close().catch(() => undefined);
    throw error;
  }
}
