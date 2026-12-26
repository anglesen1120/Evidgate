// The blocks every section mapper writes (ReportDocument.cs) and the small builders they share.
import type { StatusTone } from '../chips/status-pill.component';
import { cell, nullableText, text, type JsonObject } from './report-payload';

export interface ReportHeadingBlock {
  readonly kind: 'heading';
  readonly level: 2 | 3;
  readonly text: string;
}

export interface ReportParagraphBlock {
  readonly kind: 'paragraph';
  readonly text: string;
}

/** The column the screen shows as status pills; `tones` holds one entry per row. */
export interface ReportStatusColumn {
  readonly column: number;
  readonly tones: readonly StatusTone[];
}

export interface ReportTableBlock {
  readonly kind: 'table';
  readonly columns: string[];
  readonly rows: string[][];
  readonly status?: ReportStatusColumn | undefined;
  /** Per row, an identifier offered as a copy action in the first cell and never printed. */
  readonly copyIds?: readonly string[] | undefined;
}

export type ReportBlock = ReportHeadingBlock | ReportParagraphBlock | ReportTableBlock;

export function table(
  columns: string[],
  rows: string[][],
  status?: ReportStatusColumn,
): ReportTableBlock {
  return { kind: 'table', columns, rows, status };
}

// A key/value table has no header row, so its columns are the pairs themselves.
export function keyValues(...pairs: [string, string][]): ReportTableBlock {
  return { kind: 'table', columns: [], rows: pairs };
}

export function heading(level: 2 | 3, textValue: string): ReportHeadingBlock {
  return { kind: 'heading', level, text: textValue };
}

export function paragraph(textValue: string): ReportParagraphBlock {
  return { kind: 'paragraph', text: textValue };
}

export function requirementText(requirement: JsonObject): string {
  const reference = nullableText(requirement, 'ref');
  return reference !== null
    ? `${reference} ${cell(requirement, 'title')}`
    : cell(requirement, 'title');
}

/** Nothing for a section without the member, so older snapshots render unchanged. */
export function scopeNote(data: JsonObject): ReportParagraphBlock[] {
  return Object.hasOwn(data, 'scope_note') ? [paragraph(text(data, 'scope_note'))] : [];
}
