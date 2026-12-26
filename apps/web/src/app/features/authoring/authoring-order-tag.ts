import type { NodeDto } from '@evidgate/sdk';

import { sha256Of } from './generation/generation-attachment-models';

/** Mirrors the server's order hash: every live sibling as id and version, sorted by id. */
export async function nodeOrderTag(
  siblings: readonly Pick<NodeDto, 'node_id' | 'version'>[],
): Promise<string> {
  const pairs = siblings
    .map(({ node_id, version }) => ({ id: node_id, version }))
    .sort((a, b) => (a.id < b.id ? -1 : 1));
  return `order:${await sha256Of(new Blob([JSON.stringify(pairs)]))}`;
}
