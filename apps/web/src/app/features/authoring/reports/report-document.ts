// Pure port of ReportDocumentMapper.cs (+ .Traceability.cs) and ReportPayloadReader.cs: one stored
// snapshot becomes plain-text blocks. Returns null wherever the C# mapper refuses the payload.
import {
  reportHeader,
  reportValue,
  type ReportHeaderKey,
  type ReportLanguage,
} from './report-column-labels';

export type { ReportLanguage };

export type ReportSectionId = 'test_plan' | 'test_cases' | 'traceability' | 'execution';

export interface ReportHeadingBlock {
  readonly kind: 'heading';
  readonly level: 2 | 3;
  readonly text: string;
}

export interface ReportParagraphBlock {
  readonly kind: 'paragraph';
  readonly text: string;
}

export interface ReportTableBlock {
  readonly kind: 'table';
  readonly columns: string[];
  readonly rows: string[][];
}

export type ReportBlock = ReportHeadingBlock | ReportParagraphBlock | ReportTableBlock;

export interface ReportSection {
  readonly id: ReportSectionId;
  readonly title: string;
  readonly blocks: ReportBlock[];
}

export interface ReportDocument {
  readonly language: ReportLanguage;
  readonly sections: ReportSection[];
}

class ReportMalformedError extends Error {}

type JsonObject = Record<string, unknown>;

const SCHEMA_VERSION = 1;

function asObject(value: unknown, field: string): JsonObject {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) {
    throw new ReportMalformedError(field);
  }
  return value as JsonObject;
}

function property(parent: JsonObject, name: string): unknown {
  if (!Object.hasOwn(parent, name)) {
    throw new ReportMalformedError(name);
  }
  return parent[name];
}

function items(parent: JsonObject, name: string): unknown[] {
  const value = property(parent, name);
  if (!Array.isArray(value)) {
    throw new ReportMalformedError(name);
  }
  return value;
}

function objects(parent: JsonObject, name: string): JsonObject[] {
  return items(parent, name).map((item) => asObject(item, name));
}

function stringValue(value: unknown, field: string): string {
  if (typeof value !== 'string') {
    throw new ReportMalformedError(field);
  }
  return value;
}

function text(parent: JsonObject, name: string): string {
  return stringValue(property(parent, name), name);
}

function strings(parent: JsonObject, name: string): string[] {
  return items(parent, name).map((item) => stringValue(item, name));
}

function nullableText(parent: JsonObject, name: string): string | null {
  const value = property(parent, name);
  return value === null ? null : stringValue(value, name);
}

function int(parent: JsonObject, name: string): number {
  const value = property(parent, name);
  if (
    typeof value !== 'number' ||
    !Number.isInteger(value) ||
    value < -2147483648 ||
    value > 2147483647
  ) {
    throw new ReportMalformedError(name);
  }
  return value;
}

// A table cell: null is empty, a string is its text, a number or boolean its JSON text.
function cell(parent: JsonObject, name: string): string {
  const value = property(parent, name);
  if (value === null) {
    return '';
  }
  if (typeof value === 'string') {
    return value;
  }
  if (typeof value === 'number' || typeof value === 'boolean') {
    return String(value);
  }
  throw new ReportMalformedError(name);
}

function child(parent: JsonObject, name: string): JsonObject {
  return asObject(property(parent, name), name);
}

function cells(row: JsonObject, ...fields: string[]): string[] {
  return fields.map((field) => cell(row, field));
}

function table(columns: string[], rows: string[][]): ReportTableBlock {
  return { kind: 'table', columns, rows };
}

// A key/value table has no header row, so its columns are the pairs themselves.
function keyValues(...pairs: [string, string][]): ReportTableBlock {
  return { kind: 'table', columns: [], rows: pairs };
}

function heading(level: 2 | 3, textValue: string): ReportHeadingBlock {
  return { kind: 'heading', level, text: textValue };
}

function paragraph(textValue: string): ReportParagraphBlock {
  return { kind: 'paragraph', text: textValue };
}

function headerRow(language: ReportLanguage, ...keys: ReportHeaderKey[]): string[] {
  return keys.map((key) => reportHeader(language, key));
}

function labelRow(labels: JsonObject, ...keys: string[]): string[] {
  return keys.map((key) => text(labels, key));
}

function requirementRef(requirement: JsonObject): string {
  return nullableText(requirement, 'ref') ?? cell(requirement, 'title');
}

function requirementText(requirement: JsonObject): string {
  const reference = nullableText(requirement, 'ref');
  return reference !== null
    ? `${reference} ${cell(requirement, 'title')}`
    : cell(requirement, 'title');
}

// A snapshot with no version for a requirement leaves the cell empty rather than failing.
function requirementVersion(requirement: JsonObject): string {
  const version = Object.hasOwn(requirement, 'version_no') ? requirement['version_no'] : null;
  return typeof version === 'number' ? String(version) : '';
}

function caseText(testCase: JsonObject): string {
  return `${cell(testCase, 'code')} ${cell(testCase, 'title')}`;
}

function codeText(testCase: JsonObject): string {
  return cell(testCase, 'code');
}

function joined(row: JsonObject, name: string, render: (item: JsonObject) => string): string {
  return objects(row, name).map(render).join(', ');
}

// An optional object renders as an empty cell when the snapshot holds null.
function optional(row: JsonObject, name: string, render: (item: JsonObject) => string): string {
  return property(row, name) === null ? '' : render(child(row, name));
}

function noteBlocks(section: JsonObject): ReportBlock[] {
  return [
    heading(2, text(section, 'label')),
    paragraph(nullableText(section, 'text') ?? text(section, 'empty_note')),
  ];
}

function requirementTable(
  language: ReportLanguage,
  headerText: string,
  versionKey: ReportHeaderKey,
  requirements: JsonObject[],
): ReportTableBlock {
  const rows = requirements.map((r) => [requirementText(r), requirementVersion(r)]);
  return table([headerText, reportHeader(language, versionKey)], rows);
}

function mapTestPlan(data: JsonObject, language: ReportLanguage): ReportBlock[] {
  const scope = child(data, 'scope');
  const requirements = child(data, 'requirements');
  const priorities = child(data, 'priorities');
  const selected = objects(scope, 'selected').map((s) => cells(s, 'id', 'title'));
  const requirementItems = objects(requirements, 'items').map((r) => [
    reportValue(language, 'kind', cell(r, 'kind')),
    cell(r, 'ref'),
    cell(r, 'title'),
    cell(r, 'version_no'),
  ]);
  const priorityItems = objects(priorities, 'items').map((p) => [
    reportValue(language, 'priority', cell(p, 'priority')),
    cell(p, 'checklist_items'),
    cell(p, 'cases'),
  ]);
  return [
    heading(2, text(scope, 'label')),
    paragraph(text(scope, 'kind_label')),
    table(headerRow(language, 'id', 'title'), selected),
    heading(2, text(requirements, 'label')),
    table(headerRow(language, 'kind', 'ref', 'title', 'version_no'), requirementItems),
    heading(2, text(priorities, 'label')),
    table(headerRow(language, 'priority', 'checklist_items', 'cases'), priorityItems),
    ...noteBlocks(child(data, 'strategy')),
    ...noteBlocks(child(data, 'environment')),
  ];
}

function mapCase(
  testCase: JsonObject,
  labels: JsonObject,
  language: ReportLanguage,
): ReportBlock[] {
  const steps = objects(testCase, 'steps').map((s) => cells(s, 'no', 'action', 'data', 'expected'));
  const stepColumns = labelRow(labels, 'step', 'action', 'data', 'expected');
  const priority = reportValue(language, 'priority', cell(testCase, 'priority'));
  const state = reportValue(language, 'state', cell(testCase, 'state'));
  return [
    heading(3, `${cell(testCase, 'code')} ${cell(testCase, 'title')}`),
    keyValues(
      [reportHeader(language, 'priority'), priority],
      [reportHeader(language, 'state'), state],
      [reportHeader(language, 'version_no'), cell(testCase, 'version_no')],
      [reportHeader(language, 'description'), cell(testCase, 'description')],
      [text(labels, 'precondition'), cell(testCase, 'precondition')],
    ),
    table(stepColumns, steps),
    requirementTable(
      language,
      text(labels, 'linked_requirements'),
      'version_no',
      objects(testCase, 'requirements'),
    ),
    requirementTable(
      language,
      text(labels, 'stale_requirements'),
      'current_version_no',
      objects(testCase, 'stale_requirements'),
    ),
  ];
}

function mapTestCases(data: JsonObject, language: ReportLanguage): ReportBlock[] {
  const labels = child(data, 'labels');
  const blocks: ReportBlock[] = [];
  for (const group of objects(data, 'groups')) {
    blocks.push(heading(2, text(group, 'feature_title')));
    const path = nullableText(group, 'feature_path');
    if (path !== null) {
      blocks.push(paragraph(path));
    }
    for (const testCase of objects(group, 'cases')) {
      blocks.push(...mapCase(testCase, labels, language));
    }
  }
  return blocks;
}

function traceCounts(labels: JsonObject, counts: JsonObject): ReportTableBlock {
  return keyValues(
    [text(labels, 'requirements'), cell(counts, 'requirements')],
    [text(labels, 'covered'), cell(counts, 'covered_requirements')],
    [text(labels, 'uncovered_requirements'), cell(counts, 'uncovered_requirements')],
    [text(labels, 'cases'), cell(counts, 'cases')],
    [text(labels, 'unlinked_cases'), cell(counts, 'unlinked_cases')],
    [text(labels, 'stale_links'), cell(counts, 'stale_links')],
  );
}

function requirementRowBlocks(
  data: JsonObject,
  labels: JsonObject,
  language: ReportLanguage,
): ReportBlock[] {
  const rows = objects(data, 'requirement_rows').map((row) => [
    requirementText(child(row, 'requirement')),
    requirementVersion(child(row, 'requirement')),
    reportValue(language, 'status', cell(row, 'status')),
    joined(row, 'cases', codeText),
    joined(row, 'items', (item) => cell(item, 'title')),
    joined(row, 'stale_cases', codeText),
  ]);
  const columns = [
    text(labels, 'requirements'),
    ...headerRow(language, 'version_no', 'status'),
    text(labels, 'cases'),
    ...headerRow(language, 'checklist_items', 'stale_cases'),
  ];
  return [heading(2, text(labels, 'requirements')), table(columns, rows)];
}

function caseRowBlocks(
  data: JsonObject,
  labels: JsonObject,
  language: ReportLanguage,
): ReportBlock[] {
  const rows = objects(data, 'case_rows').map((row) => [
    caseText(child(row, 'case')),
    reportValue(language, 'status', cell(row, 'status')),
    joined(row, 'requirements', requirementRef),
    joined(row, 'stale_requirements', requirementRef),
  ]);
  const columns = [
    text(labels, 'cases'),
    ...headerRow(language, 'status'),
    text(labels, 'requirements'),
    ...headerRow(language, 'stale_requirements'),
  ];
  return [heading(2, text(labels, 'cases')), table(columns, rows)];
}

function uncoveredRowBlocks(
  data: JsonObject,
  labels: JsonObject,
  language: ReportLanguage,
): ReportBlock[] {
  const rows = objects(data, 'uncovered_requirements').map((row) => [
    requirementText(child(row, 'requirement')),
    requirementVersion(child(row, 'requirement')),
    reportValue(language, 'stale_flag', cell(row, 'has_stale_link')),
  ]);
  const columns = [
    text(labels, 'requirements'),
    ...headerRow(language, 'version_no', 'has_stale_link'),
  ];
  return [heading(2, text(labels, 'uncovered_requirements')), table(columns, rows)];
}

function unlinkedRowBlocks(data: JsonObject, labels: JsonObject): ReportBlock[] {
  const rows = objects(data, 'unlinked_cases').map((testCase) => [caseText(testCase)]);
  return [heading(2, text(labels, 'unlinked_cases')), table([text(labels, 'cases')], rows)];
}

function staleLinkBlocks(
  data: JsonObject,
  labels: JsonObject,
  language: ReportLanguage,
): ReportBlock[] {
  const rows = objects(data, 'stale_links').map((row) => [
    requirementRef(child(row, 'requirement')),
    cell(row, 'pinned_version_no'),
    cell(row, 'current_version_no'),
    optional(row, 'case', caseText),
    optional(row, 'item', (item) => cell(item, 'title')),
  ]);
  const columns = [
    text(labels, 'requirements'),
    text(labels, 'pinned_version'),
    text(labels, 'current_version'),
    text(labels, 'cases'),
    reportHeader(language, 'item'),
  ];
  return [
    heading(2, text(labels, 'stale_links')),
    paragraph(text(labels, 'stale_note')),
    table(columns, rows),
  ];
}

function mapTraceability(data: JsonObject, language: ReportLanguage): ReportBlock[] {
  const labels = child(data, 'labels');
  const counts = child(data, 'counts');
  return [
    traceCounts(labels, counts),
    ...requirementRowBlocks(data, labels, language),
    ...caseRowBlocks(data, labels, language),
    ...uncoveredRowBlocks(data, labels, language),
    ...unlinkedRowBlocks(data, labels),
    ...staleLinkBlocks(data, labels, language),
  ];
}

function releaseDecisionBlocks(decision: JsonObject): ReportBlock[] {
  const label = heading(2, text(decision, 'label'));
  const state = text(decision, 'state');
  if (state === 'recorded') {
    const reasons = strings(decision, 'reasons').map((reason) => [reason]);
    return [
      label,
      paragraph(text(decision, 'decision')),
      table([text(decision, 'reasons_label')], reasons),
    ];
  }
  if (state === 'absent' || state === 'not_applicable') {
    return [label, paragraph(text(decision, 'note'))];
  }
  throw new ReportMalformedError('release_decision.state');
}

// The counts run over every manual status, including not-executed, so the total reconciles with the rows.
function manualBlocks(manual: JsonObject, language: ReportLanguage): ReportBlock[] {
  const label = heading(2, text(manual, 'label'));
  const state = text(manual, 'state');
  if (state === 'none') {
    return [label, paragraph(text(manual, 'note'))];
  }
  if (state === 'recorded') {
    const rows: string[][] = [[reportHeader(language, 'total_cases'), cell(manual, 'total_cases')]];
    for (const count of objects(manual, 'counts')) {
      rows.push([cell(count, 'label'), cell(count, 'count')]);
    }
    return [label, table([], rows)];
  }
  throw new ReportMalformedError('manual.state');
}

function mapExecution(data: JsonObject, language: ReportLanguage): ReportBlock[] {
  return [
    ...releaseDecisionBlocks(child(data, 'release_decision')),
    ...manualBlocks(child(data, 'manual'), language),
  ];
}

const SECTION_BUILDERS: Record<
  ReportSectionId,
  (data: JsonObject, language: ReportLanguage) => ReportBlock[]
> = {
  test_plan: mapTestPlan,
  test_cases: mapTestCases,
  traceability: mapTraceability,
  execution: mapExecution,
};

// The id is checked before the title is read, so an unknown section never reaches its data.
function mapSection(section: JsonObject, language: ReportLanguage): ReportSection {
  const id = text(section, 'id');
  if (!Object.hasOwn(SECTION_BUILDERS, id)) {
    throw new ReportMalformedError('unknown_section');
  }
  const sectionId = id as ReportSectionId;
  const data = child(section, 'data');
  const title = text(data, 'title');
  return { id: sectionId, title, blocks: SECTION_BUILDERS[sectionId](data, language) };
}

function mapPayload(payload: unknown): ReportDocument {
  const root = asObject(payload, 'payload');
  if (int(root, 'schema_version') !== SCHEMA_VERSION) {
    throw new ReportMalformedError('schema_version');
  }
  const language = text(root, 'language');
  if (language !== 'en' && language !== 'vi') {
    throw new ReportMalformedError('language');
  }
  const sections = objects(root, 'sections').map((section) => mapSection(section, language));
  if (sections.length === 0 || new Set(sections.map(({ id }) => id)).size !== sections.length) {
    throw new ReportMalformedError('sections');
  }
  return { language, sections };
}

/** Maps a stored snapshot; null where the C# mapper would throw or a section id repeats. */
export function parseReportDocument(payload: unknown): ReportDocument | null {
  try {
    return mapPayload(payload);
  } catch (error) {
    if (error instanceof ReportMalformedError) {
      return null;
    }
    throw error;
  }
}
