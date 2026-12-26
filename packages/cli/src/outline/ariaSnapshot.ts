// Turns a parsed page outline into the closed `a11y_snapshot` document
// (`contracts/evidence/a11y-snapshot.v1.json`): roles, a few states and masked names, never a
// field value, an address or free text. A field and everything below it is what a person typed or
// chose, so the field keeps only its own label.
import { createNameMasker, type MaskTools } from './ariaNameMask.js';
import {
  parseOutline,
  type OutlineBlock,
  type OutlineLine,
  type OutlineScope,
} from './ariaOutline.js';

export interface SnapshotTools extends MaskTools {
  /** RFC 8785 canonical JSON (the CLI's implementation). */
  readonly canonicalize: (value: unknown) => string;
}

export const MAX_NODES = 5000;
export const MAX_DEPTH = 1000;
/** The byte cap of the document (`x-max-bytes`, and the kind's cap). */
export const MAX_DOCUMENT_BYTES = 262_144;

/** The contract's role list; any other role is sent as `other`. */
export const SNAPSHOT_ROLES: ReadonlySet<string> = new Set(
  (
    'alert alertdialog application article banner blockquote button caption cell checkbox code ' +
    'columnheader combobox complementary contentinfo definition deletion dialog directory ' +
    'document emphasis feed figure form generic grid gridcell group heading iframe img ' +
    'insertion link list listbox listitem log main mark marquee math menu menubar menuitem ' +
    'menuitemcheckbox menuitemradio meter navigation note option paragraph progressbar radio ' +
    'radiogroup region row rowgroup rowheader scrollbar search searchbox separator slider ' +
    'spinbutton status strong subscript superscript switch tab table tablist tabpanel term ' +
    'textbox time timer toolbar tooltip tree treegrid treeitem other'
  ).split(' '),
);

const INPUT_ROLES: ReadonlySet<string> = new Set([
  'textbox',
  'searchbox',
  'combobox',
  'spinbutton',
  'slider',
]);

/** Roles named by their content: with a field inside, the name is the field's value. */
const NAMED_BY_CONTENT: ReadonlySet<string> = new Set(
  (
    'button cell checkbox columnheader gridcell heading link menuitem menuitemcheckbox ' +
    'menuitemradio option radio row rowheader switch tab tooltip treeitem'
  ).split(' '),
);

interface Frame {
  /** A selected option. */
  readonly chosen: boolean;
  readonly inInput: boolean;
  readonly inCombobox: boolean;
  /** Set when a field sits anywhere below. */
  holdsInput: boolean;
}

interface Kept {
  readonly line: OutlineLine;
  readonly frame: Frame;
}

interface SnapshotNode {
  depth: number;
  role: string;
  name?: string;
  level?: number;
  checked?: true | 'mixed';
  disabled?: true;
  expanded?: true;
  selected?: true;
  pressed?: true | 'mixed';
}

/** Splits the outline into the elements to send and the values no name may repeat. */
function sortOut(lines: readonly OutlineLine[]): { kept: Kept[]; dropped: Set<string> } {
  const kept: Kept[] = [];
  const dropped = new Set<string>();
  const drop = (value: string | undefined): void => {
    if (value !== undefined) dropped.add(value);
  };
  const open: Frame[] = [];
  for (const line of lines) {
    open.length = line.depth;
    const parent = open[line.depth - 1];
    const below = parent?.inInput === true;
    if (line.role === 'text') {
      if (below) drop(line.value);
      continue;
    }
    const isInput = INPUT_ROLES.has(line.role);
    // A chosen option is a field's value wherever its list stands (listbox, multi-select).
    const chosen = line.role === 'option' && line.attributes.includes('selected');
    const frame: Frame = {
      chosen,
      inInput: below || isInput || chosen,
      inCombobox: parent?.inCombobox === true || line.role === 'combobox',
      holdsInput: false,
    };
    open.push(frame);
    if (chosen) {
      drop(line.name);
      drop(line.value);
    }
    if (isInput) {
      drop(line.value);
      // An ancestor that is already marked has marked its own ancestors.
      for (let at = line.depth - 1; at >= 0; at -= 1) {
        const ancestor = open[at];
        if (ancestor === undefined || ancestor.holdsInput) break;
        ancestor.holdsInput = true;
      }
    }
    if (!below) {
      kept.push({ line, frame });
      continue;
    }
    drop(line.value);
    // In a text field a nested name is typed content too; a list's choices are only when chosen.
    if (!frame.inCombobox || line.attributes.includes('selected')) drop(line.name);
  }
  return { kept, dropped };
}

function addState(node: SnapshotNode, attribute: string): void {
  switch (attribute) {
    case 'checked':
      node.checked = true;
      return;
    case 'checked=mixed':
      node.checked = 'mixed';
      return;
    case 'pressed':
      node.pressed = true;
      return;
    case 'pressed=mixed':
      node.pressed = 'mixed';
      return;
    case 'disabled':
    case 'expanded':
    case 'selected':
      node[attribute] = true;
      return;
    default: {
      const level = /^level=(\d{1,3})$/u.exec(attribute)?.[1];
      const value = Number(level ?? 0);
      if (value >= 1 && value <= 100) node.level = value;
    }
  }
}

function toNode(
  { line, frame }: Kept,
  maskName: (name: string) => string | undefined,
): SnapshotNode {
  const node: SnapshotNode = {
    depth: line.depth,
    role: SNAPSHOT_ROLES.has(line.role) ? line.role : 'other',
  };
  for (const attribute of line.attributes) addState(node, attribute);
  // A chosen option is named by the value itself, however short it is.
  const isValue = frame.chosen || (frame.holdsInput && NAMED_BY_CONTENT.has(line.role));
  if (line.name !== undefined && !isValue) {
    const name = maskName(line.name);
    if (name !== undefined) node.name = name;
  }
  return node;
}

/** The longest prefix of whole nodes that fits the node, depth and byte caps. */
function withinCaps(
  kept: readonly Kept[],
  maskName: (name: string) => string | undefined,
  canonicalize: (value: unknown) => string,
  scope: OutlineScope,
): { nodes: SnapshotNode[]; truncated: boolean } {
  const nodes: SnapshotNode[] = [];
  let bytes = Buffer.byteLength(
    canonicalize({ nodes, schema_version: 1, scope, truncated: false }),
  );
  for (const item of kept) {
    if (nodes.length === MAX_NODES || item.line.depth > MAX_DEPTH)
      return { nodes, truncated: true };
    const node = toNode(item, maskName);
    // Canonical JSON orders members but encodes them as `JSON.stringify` does: same length.
    bytes += Buffer.byteLength(JSON.stringify(node)) + (nodes.length === 0 ? 0 : 1);
    if (bytes > MAX_DOCUMENT_BYTES) return { nodes, truncated: true };
    nodes.push(node);
  }
  return { nodes, truncated: false };
}

/**
 * The canonical document for one outline block, or `undefined` when it holds no outline this
 * reads: then nothing is sent. `alsoDropped` are values the caller knows the page must not
 * repeat (typed text, address query values, cookie values): a name that contains one is dropped
 * like a name that repeats a field's value.
 */
export function outlineDocument(
  block: OutlineBlock,
  tools: SnapshotTools,
  alsoDropped: Iterable<string> = [],
): string | undefined {
  const lines = parseOutline(block.yaml);
  if (lines === undefined) return undefined;
  const { kept, dropped } = sortOut(lines);
  for (const value of alsoDropped) dropped.add(value);
  const { nodes, truncated } = withinCaps(
    kept,
    createNameMasker(dropped, tools),
    tools.canonicalize,
    block.scope,
  );
  if (nodes.length === 0) return undefined;
  return tools.canonicalize({ schema_version: 1, scope: block.scope, truncated, nodes });
}
