// The test cases a review accepted from generation, shared by the scenarios that must see them:
// the case list, the manual-run create and summary. Every row is the approved case the generation
// fixture published, with the requirement and feature it came from.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type {
  ManualCaseDetailDto,
  ManualCaseListItemDto,
  ManualRunCaseContent,
} from '@evidgate/sdk';

export interface GeneratedPoolCase {
  readonly project: string;
  readonly detail: ManualCaseDetailDto;
  readonly requirement: {
    readonly id: string;
    readonly title: string;
    readonly externalRef: string | null;
    readonly versionNo: number;
  } | null;
  readonly feature: { readonly id: string; readonly title: string } | null;
}

export class GeneratedCaseRegistry {
  private readonly rows = new Map<string, GeneratedPoolCase>();

  add(row: GeneratedPoolCase): void {
    this.rows.set(row.detail.case_id, row);
  }

  get(caseId: string): GeneratedPoolCase | undefined {
    return this.rows.get(caseId);
  }

  inProject(project: string): GeneratedPoolCase[] {
    return [...this.rows.values()].filter((row) => row.project === project);
  }

  /** The cases accepted for the requirements named, in the order they were accepted. */
  forRequirements(ids: readonly string[]): GeneratedPoolCase[] {
    return [...this.rows.values()].filter(
      (row) => row.requirement !== null && ids.includes(row.requirement.id),
    );
  }
}

/** The list row of an accepted case, as the case list serves it. */
export function listItemOf(row: GeneratedPoolCase): ManualCaseListItemDto {
  const { detail } = row;
  return {
    case_id: detail.case_id,
    code: detail.code,
    checklist_item_id: detail.checklist_item_id,
    node_id: detail.node_id,
    title: detail.title,
    priority: detail.priority,
    state: detail.state,
    version: detail.version,
    linked_live_count: row.requirement === null ? 0 : 1,
    linked_case_ids: [],
  };
}

/** The case content a manual run pins when it takes the case. */
export function contentOfGenerated(row: GeneratedPoolCase): ManualRunCaseContent {
  const { detail } = row;
  return {
    checklist_item_id: detail.checklist_item_id,
    code: detail.code,
    title: detail.title,
    description: detail.description,
    precondition: detail.precondition,
    steps: {
      steps: detail.steps.map(({ data, ...step }) => (data ? { ...step, data } : step)),
    },
    priority: detail.priority,
    state: detail.state,
  };
}
