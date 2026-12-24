// Shared constants and helpers of the tracker filing fixture specs.
import { TestBed } from '@angular/core/testing';
import { expect } from 'vitest';
import type { TrackerIssueSourceDto } from '@evidgate/sdk';
import { TrackerFilingDataService, TrackerFilingError } from '../data/tracker-filing-data.service';
import { filingRefusalOf } from '../data/tracker-filing-refusal';
import { TrackerDataService, trackerRefusalOf } from '../data/tracker-data.service';
import { rejectionOf, setupFixtureBackend } from './fixture-backend.test-support';
import { isRecord, VALIDATOR } from './fixture-contract.support';
import { RUN_OPEN, syntheticId } from './fixture-manual-run-seed';

export const JIRA_ID = '018f0000-0000-7000-8000-0000000013f1';
export const LINEAR_ID = '018f0000-0000-7000-8000-0000000013f2';
export const FAILED_MANUAL_ID = syntheticId('018f0000-0000-7000-8500', `${RUN_OPEN}:2:2`, 2);
export const PASSED_MANUAL_ID = syntheticId('018f0000-0000-7000-8500', `${RUN_OPEN}:1:1`, 1);
export const FAILED_ATTEMPT_KEY =
  '79676a0227f9834503d06de2e7496b272892dcec0345d8e0a2cea2aec337a80f';
export const TIMED_OUT_KEY = '6cf156d804fd9740e2a4675fc0ecff913428fa33a8d2a459662fbb3ca5232e55';
export const PASSED_ONLY_KEY = 'd65dcbae30b90e0687ddb424b73f6a4c85d8453c193bcf23ed651f416c301938';

export interface FilingBody {
  readonly connectionId: string;
  readonly source: TrackerIssueSourceDto;
}

export const manualSource = { manual_result_id: FAILED_MANUAL_ID };
export const jiraBody: FilingBody = { connectionId: JIRA_ID, source: manualSource };

export function expectValid(operation: string, body: unknown, status = 200): void {
  expect(VALIDATOR.validateResponse(operation, status, body).errors).toEqual([]);
}

export async function filingRefusal(promise: Promise<unknown>) {
  const error = await rejectionOf(promise);
  if (!(error instanceof TrackerFilingError)) {
    throw new Error('expected a TrackerFilingError');
  }
  const refusal = filingRefusalOf(error);
  if (refusal === null) throw new Error('expected a filing refusal');
  return refusal;
}

export async function filingError(promise: Promise<unknown>): Promise<TrackerFilingError> {
  const error = await rejectionOf(promise);
  if (!(error instanceof TrackerFilingError)) {
    throw new Error('expected a TrackerFilingError');
  }
  return error;
}

export async function refusalKind(promise: Promise<unknown>): Promise<string> {
  const error = await rejectionOf(promise);
  const refusal = trackerRefusalOf(error);
  if (refusal === null) throw new Error('expected a tracker refusal');
  return refusal.kind;
}

export interface AdfNode {
  readonly type: string;
  readonly level: number | null;
  readonly text: string | null;
}

function firstText(content: unknown): string | null {
  if (Array.isArray(content)) {
    for (const item of content) {
      const found = firstText(item);
      if (found !== null) return found;
    }
    return null;
  }
  if (!isRecord(content)) return null;
  if (typeof content['text'] === 'string') return content['text'];
  return firstText(content['content']);
}

export function adfNodes(description: string): AdfNode[] {
  const parsed: unknown = JSON.parse(description);
  const nodes: AdfNode[] = [];
  const walk = (value: unknown): void => {
    if (Array.isArray(value)) {
      for (const item of value) walk(item);
      return;
    }
    if (!isRecord(value)) return;
    const type = value['type'];
    if (typeof type !== 'string') return;
    const attrs = isRecord(value['attrs']) ? value['attrs'] : null;
    const level = attrs !== null && typeof attrs['level'] === 'number' ? attrs['level'] : null;
    const text =
      typeof value['text'] === 'string'
        ? value['text']
        : type === 'heading'
          ? firstText(value['content'])
          : null;
    nodes.push({ type, level, text });
    walk(value['content']);
  };
  walk(parsed);
  return nodes;
}

export function setup() {
  const harness = setupFixtureBackend();
  return {
    ...harness,
    tracker: TestBed.inject(TrackerDataService),
    filing: TestBed.inject(TrackerFilingDataService),
  };
}

export async function previewOf(
  filing: TrackerFilingDataService,
  connectionId: string,
  project = 'p1',
): Promise<{ body: FilingBody; hash: string }> {
  const body: FilingBody = { connectionId, source: manualSource };
  const preview = await filing.preview(project, body);
  return { body, hash: preview.content_hash };
}
