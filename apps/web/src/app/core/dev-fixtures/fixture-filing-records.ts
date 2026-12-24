// What a fixture filing answers on the wire, and the state and settlement a create variant starts
// its record in.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { TrackerIssueCreateResponse, TrackerIssueOperationDto } from '@evidgate/sdk';
import {
  CREATE_MODES,
  REFUSAL_REASONS,
  type FilingRecord,
  type FilingState,
} from './fixture-filing-state';

export function dtoOf(record: FilingRecord, state: FilingState): TrackerIssueOperationDto {
  return {
    id: record.id,
    connection_id: record.connectionId,
    state,
    refusal_reason: record.refusalReason,
    issue_key: record.issueKey,
    tracker_item_id: record.trackerItemId,
    reserved_at: record.reservedAt,
  };
}

export function createAnswer(
  record: FilingRecord,
  alreadyFiled: boolean,
): TrackerIssueCreateResponse {
  return { ...dtoOf(record, record.state), already_filed: alreadyFiled };
}

export function refusalReasonOf(variant: string): string | null {
  if (variant === 'refused') return 'provider_refused';
  if (!variant.startsWith('refused-')) return null;
  return REFUSAL_REASONS[variant.slice('refused-'.length)] ?? null;
}

/** The state and settlement a create variant starts the new record in. */
export function initialRecordState(variant: string): {
  state: FilingState;
  settleTo: FilingState | null;
  settleReadsLeft: number;
  readExpired: boolean;
  issues: boolean;
  item: boolean;
} {
  const refusal = refusalReasonOf(variant);
  const mode = refusal !== null ? 'refused' : (CREATE_MODES[variant] ?? 'created');
  switch (mode) {
    case 'refused':
      return {
        state: 'refused',
        settleTo: null,
        settleReadsLeft: 0,
        readExpired: false,
        issues: false,
        item: false,
      };
    case 'reserved':
      return {
        state: 'reserved',
        settleTo: 'created',
        settleReadsLeft: 2,
        readExpired: false,
        issues: false,
        item: false,
      };
    case 'reserved_stuck':
      return {
        state: 'reserved',
        settleTo: null,
        settleReadsLeft: 0,
        readExpired: false,
        issues: false,
        item: false,
      };
    case 'reserved_expired':
      return {
        state: 'reserved',
        settleTo: null,
        settleReadsLeft: 0,
        readExpired: true,
        issues: false,
        item: false,
      };
    case 'unknown':
      return {
        state: 'unknown',
        settleTo: 'created',
        settleReadsLeft: 0,
        readExpired: false,
        issues: false,
        item: false,
      };
    case 'unknown_stuck':
      return {
        state: 'unknown',
        settleTo: null,
        settleReadsLeft: 0,
        readExpired: false,
        issues: false,
        item: false,
      };
    case 'link_failed':
      return {
        state: 'link_failed',
        settleTo: 'linked',
        settleReadsLeft: 0,
        readExpired: false,
        issues: true,
        item: false,
      };
    case 'linked':
      return {
        state: 'linked',
        settleTo: null,
        settleReadsLeft: 0,
        readExpired: false,
        issues: true,
        item: true,
      };
    default:
      return {
        state: 'created',
        settleTo: null,
        settleReadsLeft: 0,
        readExpired: false,
        issues: true,
        item: true,
      };
  }
}
