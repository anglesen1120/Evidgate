// Snapshot payload builders shared by the report document parser specs.

import { expect } from 'vitest';
import type { ReportBlock } from './report-blocks';
import { parseReportDocument, type ReportDocument, type ReportSectionId } from './report-document';

export type Json = Record<string, unknown>;
export type Path = readonly (string | number)[];
export type Malformed = readonly [name: string, path: Path, value?: unknown];

export const SCOPE_ID = 'scope-1';
export const REQ_LINKED = { id: 'req-1', ref: 'REQ-1', title: 'Login works', version_no: 2 };
export const REQ_STALE = { id: 'req-2', ref: null, title: 'Legacy login', version_no: 1 };
export const CASE_LINKED = { id: 'case-1', code: 'TC-1', title: 'Signs in' };
export const CASE_UNLINKED = { id: 'case-2', code: 'TC-2', title: 'Unlinked case' };
export const ITEM_REF = { id: 'item-1', title: 'Checklist item' };
export const HOSTILE =
  '=SUM(1+1)\n+1\n-1\n@A1\n\t=1\n\r=1\n<b>x</b><script>&amp;\u0001\u000b Tiếng Việt 😀';
export const PLAN: Path = ['sections', 0, 'data'];
export const CASES: Path = ['sections', 1, 'data'];
export const TRACE: Path = ['sections', 2, 'data'];
export const EXEC: Path = ['sections', 3, 'data'];

function testPlanData(): Json {
  return {
    title: 'Test plan',
    scope: {
      label: 'Scope',
      kind: 'release',
      kind_label: 'Release',
      selected: [{ id: SCOPE_ID, title: 'Release 1.0' }],
    },
    requirements: {
      label: 'Requirements',
      items: [
        { ...REQ_LINKED, kind: 'user_story' },
        { ...REQ_STALE, kind: 'spec_section' },
      ],
    },
    priorities: {
      label: 'Priorities',
      items: [
        { priority: 'high', checklist_items: 2, cases: 3 },
        { priority: 'low', checklist_items: 0, cases: 1 },
      ],
    },
    strategy: { label: 'Strategy', text: 'Run smoke tests', empty_note: null },
    environment: { label: 'Environment', text: null, empty_note: 'Not provided' },
  };
}

function testCasesData(): Json {
  return {
    title: 'Test cases',
    labels: {
      precondition: 'Precondition',
      step: 'Step',
      action: 'Action',
      data: 'Data',
      expected: 'Expected',
      linked_requirements: 'Linked requirements',
      stale_requirements: 'Stale requirements',
    },
    groups: [
      {
        feature_id: 'feature-1',
        feature_title: 'Login',
        feature_path: 'Auth / Login',
        cases: [
          {
            ...CASE_LINKED,
            description: 'Valid user signs in',
            precondition: 'Account exists',
            priority: 'high',
            state: 'approved',
            version_no: 1,
            steps: [
              { no: 1, action: 'Open login', data: 'n/a', expected: 'Form shown' },
              { no: null, action: 'Submit', data: null, expected: 'Dashboard shown' },
            ],
            requirements: [REQ_LINKED],
            stale_requirements: [
              { id: REQ_STALE.id, ref: 'REQ-OLD', title: 'Stale login', version_no: 1 },
            ],
          },
        ],
      },
    ],
  };
}

function traceabilityData(): Json {
  return {
    title: 'Traceability',
    counts: {
      requirements: 2,
      covered_requirements: 1,
      uncovered_requirements: 1,
      cases: 2,
      unlinked_cases: 1,
      stale_links: 2,
    },
    labels: {
      covered: 'Covered',
      uncovered_requirements: 'Uncovered requirements',
      unlinked_cases: 'Unlinked cases',
      stale_links: 'Stale links',
      stale_note: 'A stale link pins an earlier version.',
      pinned_version: 'Pinned version',
      current_version: 'Current version',
      requirements: 'Requirements',
      cases: 'Cases',
    },
    requirement_rows: [
      {
        requirement: REQ_LINKED,
        status: 'covered',
        cases: [CASE_LINKED],
        items: [ITEM_REF],
        stale_cases: [],
      },
      {
        requirement: REQ_STALE,
        status: 'uncovered',
        cases: [],
        items: [],
        stale_cases: [CASE_LINKED],
      },
    ],
    case_rows: [
      {
        case: CASE_LINKED,
        status: 'linked',
        requirements: [REQ_LINKED],
        stale_requirements: [REQ_STALE],
      },
      { case: CASE_UNLINKED, status: 'unlinked', requirements: [], stale_requirements: [] },
    ],
    uncovered_requirements: [{ requirement: REQ_STALE, has_stale_link: true }],
    unlinked_cases: [CASE_UNLINKED],
    stale_links: [
      {
        requirement: REQ_STALE,
        pinned_version_no: 1,
        current_version_no: 2,
        case: CASE_LINKED,
        item: null,
      },
      {
        requirement: REQ_LINKED,
        pinned_version_no: 1,
        current_version_no: 2,
        case: null,
        item: ITEM_REF,
      },
    ],
  };
}

function executionData(): Json {
  return {
    title: 'Execution',
    release_decision: {
      label: 'Release decision',
      state: 'recorded',
      decision: 'INCONCLUSIVE',
      reasons_label: 'Reasons',
      reasons: ['manual_evidence_missing', 'scope_narrow'],
    },
    manual: {
      label: 'Manual results',
      state: 'recorded',
      total_cases: 3,
      counts: [
        { key: 'passed', label: 'Passed', count: 1 },
        { key: 'failed', label: 'Failed', count: 0 },
        { key: 'not_executed', label: 'Not executed', count: 2 },
      ],
    },
  };
}

export function basePayload(): Json {
  return structuredClone({
    schema_version: 1,
    language: 'en',
    scope: { kind: 'release', selected_ids: [SCOPE_ID] },
    request: { strategy: 'ignored by the renderer', environment: 'ignored too' },
    sections: [
      { id: 'test_plan', data: testPlanData() },
      { id: 'test_cases', data: testCasesData() },
      { id: 'traceability', data: traceabilityData() },
      { id: 'execution', data: executionData() },
    ],
  });
}

export function parseOk(payload: Json): ReportDocument {
  const document = parseReportDocument(payload);
  expect(document, 'payload should be renderable').not.toBeNull();
  if (document === null) {
    throw new Error('expected a renderable payload');
  }
  return document;
}

export function blocksOf(document: ReportDocument, id: ReportSectionId): ReportBlock[] {
  const section = document.sections.find((candidate) => candidate.id === id);
  if (!section) {
    throw new Error(`missing section ${id}`);
  }
  return section.blocks;
}

function navigate(payload: Json, path: Path): unknown {
  let node: unknown = payload;
  for (const key of path) {
    if (typeof node !== 'object' || node === null) {
      throw new Error(`missing ${String(key)}`);
    }
    node = Array.isArray(node) ? node[Number(key)] : (node as Json)[String(key)];
  }
  return node;
}

export function applyAt(payload: Json, path: Path, value?: unknown): void {
  const parent = navigate(payload, path.slice(0, -1));
  const key = path[path.length - 1];
  if (typeof parent !== 'object' || parent === null || key === undefined) {
    throw new Error('bad path');
  }
  if (value === undefined) {
    if (Array.isArray(parent)) {
      parent.splice(Number(key), 1);
    } else {
      delete (parent as Json)[String(key)];
    }
  } else if (Array.isArray(parent)) {
    parent[Number(key)] = value;
  } else {
    (parent as Json)[String(key)] = value;
  }
}

export function withChanges(changes: readonly (readonly [Path, unknown])[]): Json {
  const payload = basePayload();
  for (const [path, value] of changes) {
    applyAt(payload, path, value);
  }
  return payload;
}

export function expectMalformed(cases: readonly Malformed[]): void {
  for (const [name, path, value] of cases) {
    const payload = basePayload();
    applyAt(payload, path, value);
    expect(parseReportDocument(payload), name).toBeNull();
  }
}

export const at = (...parts: (string | number)[]): Path => parts;
export const h2 = (text: string): ReportBlock => ({ kind: 'heading', level: 2, text });
export const h3 = (text: string): ReportBlock => ({ kind: 'heading', level: 3, text });
export const p = (text: string): ReportBlock => ({ kind: 'paragraph', text });
export const t = (columns: string[], rows: string[][]): ReportBlock => ({
  kind: 'table',
  columns,
  rows,
});
