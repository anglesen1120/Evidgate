// Turns the flat block list of a parsed report section into what the screen renders. Refs, codes and
// titles are server text, so headings and table cells get their format characters made visible.
import { escapeFormatChars } from '../values/ref-name-display';
import type { ReportBlock, ReportStatusColumn, ReportTableBlock } from './report-blocks';
import type { ReportLanguage } from './report-document';

export type ReportViewItem =
  | { readonly kind: 'heading'; readonly level: 2 | 3; readonly text: string }
  | { readonly kind: 'paragraph'; readonly text: string }
  | { readonly kind: 'facts'; readonly rows: readonly (readonly string[])[] }
  | {
      readonly kind: 'table';
      readonly caption: string;
      readonly columns: readonly string[];
      readonly rows: readonly (readonly string[])[];
      readonly status?: ReportStatusColumn | undefined;
      readonly copyIds?: readonly string[] | undefined;
    }
  | { readonly kind: 'none'; readonly text: string };

export interface ReportCase {
  readonly key: number;
  readonly title: string;
  readonly blocks: readonly ReportBlock[];
}

export interface ReportCaseGroup {
  readonly key: number;
  readonly title: string;
  readonly path: string | null;
  readonly cases: readonly ReportCase[];
}

/** The empty-table word belongs to the report's language, like its column labels. */
export const REPORT_NONE: Readonly<Record<ReportLanguage, string>> = {
  en: 'None',
  vi: 'Không có',
};

interface Context {
  readonly language: ReportLanguage;
  /** Set inside one test case, whose tables have no heading of their own. */
  readonly captionPrefix: string | null;
  readonly heading: string;
}

function tableItem(block: ReportTableBlock, context: Context): ReportViewItem {
  const rows = block.rows.map((row) => row.map(escapeFormatChars));
  if (block.columns.length === 0) return { kind: 'facts', rows };
  const columns = block.columns.map(escapeFormatChars);
  const first = columns[0] ?? '';
  const prefix = context.captionPrefix;
  if (rows.length === 0) {
    const none = REPORT_NONE[context.language];
    return { kind: 'none', text: prefix === null ? none : `${first}: ${none}` };
  }
  const caption = prefix === null ? context.heading : `${escapeFormatChars(prefix)}: ${first}`;
  return { kind: 'table', caption, columns, rows, status: block.status, copyIds: block.copyIds };
}

export function layoutItems(
  blocks: readonly ReportBlock[],
  language: ReportLanguage,
  captionPrefix: string | null,
): ReportViewItem[] {
  let heading = '';
  return blocks.map((block): ReportViewItem => {
    if (block.kind === 'paragraph') return { kind: 'paragraph', text: block.text };
    if (block.kind === 'table') return tableItem(block, { language, captionPrefix, heading });
    heading = escapeFormatChars(block.text);
    return { kind: 'heading', level: block.level, text: heading };
  });
}

interface MutableCase {
  key: number;
  title: string;
  blocks: ReportBlock[];
}

interface MutableGroup {
  key: number;
  title: string;
  path: string | null;
  cases: MutableCase[];
}

/** The test-cases section is level-2 headings (features) over level-3 headings (cases). */
export function caseGroups(blocks: readonly ReportBlock[]): ReportCaseGroup[] {
  const groups: MutableGroup[] = [];
  let current: MutableCase | null = null;
  let cases = 0;
  for (const block of blocks) {
    const group = groups.at(-1);
    if (block.kind === 'heading' && block.level === 2) {
      const title = escapeFormatChars(block.text);
      groups.push({ key: groups.length, title, path: null, cases: [] });
      current = null;
    } else if (block.kind === 'heading') {
      current = { key: cases++, title: escapeFormatChars(block.text), blocks: [] };
      group?.cases.push(current);
    } else if (current) {
      current.blocks.push(block);
    } else if (group && block.kind === 'paragraph') {
      group.path = block.text;
    }
  }
  return groups;
}

/** The groups holding the cases `[start, end)` counted across all groups. */
export function caseSlice(
  groups: readonly ReportCaseGroup[],
  start: number,
  end: number,
): ReportCaseGroup[] {
  const total = groups.reduce((sum, group) => sum + group.cases.length, 0);
  const visible: ReportCaseGroup[] = [];
  let offset = 0;
  for (const group of groups) {
    const cases = group.cases.slice(Math.max(0, start - offset), Math.max(0, end - offset));
    // A feature without cases belongs to the page its position falls on.
    const emptyHere =
      group.cases.length === 0 && Math.min(offset, Math.max(0, total - 1)) >= start && offset < end;
    if (cases.length > 0 || emptyHere) visible.push({ ...group, cases });
    offset += group.cases.length;
  }
  return visible;
}
