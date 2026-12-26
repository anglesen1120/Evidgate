// The synthetic drafts the generation fixtures "generate".
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { ChecklistItemDto, ManualCaseDetailDto } from '@evidgate/sdk';

const MADE_AT = '2026-12-23T08:00:14Z';
const TITLE_CAP = 200;

/** A stable id per kind of generated record. */
export function fixtureId(kind: string, n: number): string {
  return `018f0000-0000-7000-8000-9e00${kind}${n.toString(16).padStart(6, '0')}`;
}

export function draftItem(
  n: number,
  node: string,
  title: string,
  position: number,
): ChecklistItemDto {
  return {
    item_id: fixtureId('02', n),
    node_id: node,
    title: title.slice(0, TITLE_CAP),
    description: null,
    priority: 'medium',
    state: 'draft',
    source: 'ai',
    position,
    version: 1,
  };
}

export function draftCase(n: number, item: ChecklistItemDto): ManualCaseDetailDto {
  return {
    case_id: fixtureId('03', n),
    code: `GEN-${String(n).padStart(3, '0')}`,
    checklist_item_id: item.item_id,
    node_id: item.node_id,
    title: item.title,
    description: null,
    precondition: 'A signed-in tester is on the screen under test.',
    steps: [
      { no: 1, action: 'Enter the input', expected: 'The input is shown', data: null },
      { no: 2, action: 'Confirm', expected: 'The outcome matches the requirement', data: null },
      { no: 3, action: 'Leave the screen', expected: '', data: null },
    ],
    priority: item.priority,
    state: 'draft',
    version: 1,
    created_at: MADE_AT,
    updated_at: MADE_AT,
  };
}
