import type { RequirementListItemDto } from '@evidgate/sdk';

export interface RequirementTreeRow {
  readonly row: RequirementListItemDto;
  readonly depth: number;
  readonly hasChildren: boolean;
  /** False when the parent is not among the loaded rows, so the row is shown as a root. */
  readonly parentLoaded: boolean;
}

/** Loaded rows as a depth-first list; children appear only under an expanded parent. */
export function flattenRequirements(
  rows: readonly RequirementListItemDto[],
  expanded: ReadonlySet<string>,
): readonly RequirementTreeRow[] {
  const loaded = new Set(rows.map((row) => row.requirement_id));
  const children = new Map<string, RequirementListItemDto[]>();
  const roots: RequirementListItemDto[] = [];
  for (const row of rows) {
    const parent = row.parent_requirement_id;
    if (!parent || !loaded.has(parent)) {
      roots.push(row);
      continue;
    }
    const siblings = children.get(parent);
    if (siblings) siblings.push(row);
    else children.set(parent, [row]);
  }
  const out: RequirementTreeRow[] = [];
  const visited = new Set<string>();
  const walk = (row: RequirementListItemDto, depth: number): void => {
    if (visited.has(row.requirement_id)) return;
    visited.add(row.requirement_id);
    const kids = children.get(row.requirement_id) ?? [];
    out.push({
      row,
      depth,
      hasChildren: kids.length > 0,
      parentLoaded: depth > 0 || !row.parent_requirement_id,
    });
    if (expanded.has(row.requirement_id)) for (const kid of kids) walk(kid, depth + 1);
  };
  for (const root of roots) walk(root, 0);
  return out;
}
