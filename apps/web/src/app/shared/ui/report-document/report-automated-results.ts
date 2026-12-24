// Pure port of ReportDocumentMapper.Automated.cs: per release component its identity and, when a run
// was counted, the outcome counts and one case table.
import type { StatusTone } from '../chips/status-pill.component';
import {
  heading,
  keyValues,
  requirementText,
  scopeNote,
  table,
  type ReportBlock,
  type ReportTableBlock,
} from './report-blocks';
import {
  ReportMalformedError,
  cell,
  child,
  nullableText,
  objects,
  property,
  strings,
  text,
  type JsonObject,
} from './report-payload';

// Only `passed` reads as success; a word this table does not know stays neutral.
const OUTCOME_TONES: Readonly<Record<string, StatusTone>> = {
  passed: 'success',
  failed: 'danger',
  timed_out: 'danger',
  error: 'danger',
  blocked: 'warning',
  flaky: 'warning',
};

function identityRows(component: JsonObject, labels: JsonObject): [string, string][] {
  const rows: [string, string][] = [[text(labels, 'component'), text(component, 'key')]];
  for (const name of ['label', 'digest']) {
    const value = nullableText(component, name);
    if (value !== null) rows.push([text(labels, name), value]);
  }
  return rows;
}

function runRows(run: JsonObject, state: 'counted' | 'none', labels: JsonObject) {
  const rows: [string, string][] =
    state === 'none'
      ? [[text(labels, 'run'), text(run, 'note')]]
      : [
          [text(labels, 'run'), text(run, 'run_id')],
          [text(labels, 'revision'), cell(run, 'evidence_revision')],
          [text(labels, 'decision'), cell(run, 'decision')],
        ];
  const reasons = strings(run, 'reasons');
  if (reasons.length > 0) rows.push([text(labels, 'reasons'), reasons.join('; ')]);
  return rows;
}

function countsTable(component: JsonObject, labels: JsonObject): ReportTableBlock {
  return keyValues(
    [text(labels, 'total_cases'), cell(component, 'total_cases')],
    ...objects(component, 'counts').map((count): [string, string] => [
      text(count, 'label'),
      cell(count, 'count'),
    ]),
  );
}

// A case covering two requirements is listed under both, as the snapshot groups it.
function caseTable(component: JsonObject, labels: JsonObject): ReportTableBlock {
  const rows: string[][] = [];
  const tones: StatusTone[] = [];
  for (const group of objects(component, 'groups')) {
    const requirement =
      property(group, 'requirement') === null
        ? text(group, 'label')
        : requirementText(child(group, 'requirement'));
    for (const testCase of objects(group, 'cases')) {
      rows.push([requirement, text(testCase, 'name'), text(testCase, 'outcome_label')]);
      const outcome = text(testCase, 'outcome');
      tones.push((Object.hasOwn(OUTCOME_TONES, outcome) && OUTCOME_TONES[outcome]) || 'neutral');
    }
  }
  const columns = [text(labels, 'requirement'), text(labels, 'case'), text(labels, 'outcome')];
  return table(columns, rows, { column: 2, tones });
}

function componentBlocks(component: JsonObject, labels: JsonObject): ReportBlock[] {
  const run = child(component, 'run');
  const state = text(run, 'state');
  if (state !== 'counted' && state !== 'none') {
    throw new ReportMalformedError('run.state');
  }
  const identity: ReportBlock[] = [
    heading(2, text(component, 'key')),
    keyValues(...identityRows(component, labels), ...runRows(run, state, labels)),
  ];
  return state === 'none'
    ? identity
    : [...identity, countsTable(component, labels), caseTable(component, labels)];
}

export function mapAutomatedResults(data: JsonObject): ReportBlock[] {
  const labels = child(data, 'labels');
  return [
    ...scopeNote(data),
    ...objects(data, 'components').flatMap((component) => componentBlocks(component, labels)),
  ];
}
