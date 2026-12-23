import type { NodeDto, RequirementListItemDto } from '@evidgate/sdk';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import type { AuthoringDataService } from '../authoring-data.service';
import { REQUIREMENT_KIND_LABELS } from './requirements.copy';
import { REQUIREMENTS_EDITOR_COPY as copy } from './requirements-editor.copy';

export interface ReferenceChoice {
  readonly id: string;
  readonly label: string;
}

/** The tree is read one parent at a time; past this many reads the author types the ID. */
const TREE_READ_LIMIT = 10;

function choiceLabel(kind: string, title: string, id: string): string {
  // The title is untrusted: a bidi control in it must not reorder the ID that follows.
  return `${kind} · ${escapeFormatChars(title)} · …${id.slice(-6)}`;
}

/** Loaded requirements that can become the parent without closing a loop. */
export function parentChoices(
  rows: readonly RequirementListItemDto[],
  selfId: string | null,
): ReferenceChoice[] {
  const excluded = new Set<string>(selfId ? [selfId] : []);
  // A set iterates entries added during the walk, so this reaches every descendant.
  for (const parent of excluded) {
    for (const row of rows) {
      if (row.parent_requirement_id === parent) excluded.add(row.requirement_id);
    }
  }
  return rows
    .filter((row) => !excluded.has(row.requirement_id))
    .map((row) => ({
      id: row.requirement_id,
      label: choiceLabel(REQUIREMENT_KIND_LABELS[row.kind], row.title, row.requirement_id),
    }));
}

/** Tree nodes level by level, starting at the roots. */
export async function featureChoices(
  authoring: Pick<AuthoringDataService, 'listTree'>,
  projectId: string,
  signal: AbortSignal,
): Promise<ReferenceChoice[]> {
  const parents: (string | undefined)[] = [undefined];
  const nodes: NodeDto[] = [];
  for (let next = 0; next < parents.length && next < TREE_READ_LIMIT; next++) {
    const parentId = parents[next];
    const page = await authoring.listTree(projectId, parentId ? { parentId } : {}, signal);
    for (const node of page.items) {
      nodes.push(node);
      if (node.child_count > 0) parents.push(node.node_id);
    }
  }
  return nodes.map((node) => ({
    id: node.node_id,
    label: choiceLabel(copy.nodeKinds[node.kind], node.title, node.node_id),
  }));
}
