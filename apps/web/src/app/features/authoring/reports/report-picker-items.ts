import type { RequirementListItemDto } from '@evidgate/sdk';
import type { AuthoringNodePage } from '../authoring-tree-page';
import { flattenRequirements } from '../requirements/requirements-hierarchy';

/** One row of the picker; `inherited` rows are covered by a selected ancestor node. */
export interface PickerItem {
  readonly id: string;
  readonly title: string;
  readonly expandable: boolean;
  readonly expanded: boolean;
  readonly checked: boolean;
  readonly inherited: boolean;
  readonly children: readonly PickerItem[];
  readonly loading: boolean;
  readonly failed: boolean;
  readonly more: boolean;
  readonly capped: boolean;
}

type Branches = Readonly<Record<string, AuthoringNodePage>>;

/** The server takes the whole subtree of a selected node, so only the top-most ids are sent. */
export function topMostNodes(branches: Branches, selection: readonly string[]): readonly string[] {
  const parents = new Map<string, string | null>();
  for (const page of Object.values(branches)) {
    for (const node of page.items) parents.set(node.node_id, node.parent_id);
  }
  const selected = new Set(selection);
  return selection.filter((id) => {
    const seen = new Set<string>();
    for (let parent = parents.get(id); parent && !seen.has(parent); parent = parents.get(parent)) {
      if (selected.has(parent)) return false;
      seen.add(parent);
    }
    return true;
  });
}

export function nodeItems(
  branches: Branches,
  expanded: readonly string[],
  selection: readonly string[],
): readonly PickerItem[] {
  const open = new Set(expanded);
  const selected = new Set(selection);
  const build = (parentId: string, covered: boolean): PickerItem[] =>
    (branches[parentId]?.items ?? []).map((node) => {
      const branch = branches[node.node_id];
      const isOpen = open.has(node.node_id);
      const checked = covered || selected.has(node.node_id);
      return {
        id: node.node_id,
        title: node.title,
        expandable: node.child_count > 0,
        expanded: isOpen,
        checked,
        inherited: covered,
        children: isOpen ? build(node.node_id, checked) : [],
        loading: branch?.status === 'loading',
        failed: branch?.status === 'error',
        more: !!branch?.nextCursor,
        capped: branch?.status === 'capped',
      };
    });
  return build('', false);
}

const leaf = (row: RequirementListItemDto, checked: boolean) => ({
  id: row.requirement_id,
  title: row.title,
  checked,
  inherited: false,
  loading: false,
  failed: false,
  more: false,
  capped: false,
});

export function requirementItems(
  rows: readonly RequirementListItemDto[],
  expanded: readonly string[],
  selection: readonly string[],
  filter: string,
): readonly PickerItem[] {
  const selected = new Set(selection);
  const needle = filter.trim().toLocaleLowerCase();
  if (needle !== '') {
    return rows
      .filter((row) =>
        [row.title, row.external_ref ?? ''].some((text) =>
          text.toLocaleLowerCase().includes(needle),
        ),
      )
      .map((row) => ({
        ...leaf(row, selected.has(row.requirement_id)),
        expandable: false,
        expanded: false,
        children: [],
      }));
  }
  const roots: PickerItem[] = [];
  const open = new Set(expanded);
  const stack: PickerItem[][] = [roots];
  for (const entry of flattenRequirements(rows, open)) {
    const children: PickerItem[] = [];
    stack.length = entry.depth + 1;
    stack[entry.depth]?.push({
      ...leaf(entry.row, selected.has(entry.row.requirement_id)),
      expandable: entry.hasChildren,
      expanded: open.has(entry.row.requirement_id),
      children,
    });
    stack.push(children);
  }
  return roots;
}
