export const REPORT_PICKER_COPY = {
  nodesLabel: $localize`:@@authoring.reports.picker.nodes-label:Feature nodes to report`,
  requirementsLabel: $localize`:@@authoring.reports.picker.requirements-label:Requirements to report`,
  childrenNote: $localize`:@@authoring.reports.picker.children-note:Only the requirements you tick are included. Children are not added automatically.`,
  clear: $localize`:@@authoring.reports.picker.clear:Clear selection`,
  filter: $localize`:@@authoring.reports.picker.filter:Filter loaded requirements`,
  loadMore: $localize`:@@authoring.reports.picker.load-more:Load more`,
  retry: $localize`:@@authoring.reports.picker.retry:Retry`,
  inherited: $localize`:@@authoring.reports.picker.inherited:Included with parent`,
  loadFailed: $localize`:@@authoring.reports.picker.load-failed:This list could not be loaded.`,
  loading: $localize`:@@authoring.reports.picker.loading:Loading items`,
  emptyNodes: $localize`:@@authoring.reports.picker.empty-nodes:No feature nodes yet`,
  emptyRequirements: $localize`:@@authoring.reports.picker.empty-requirements:No requirements yet`,
  noMatch: $localize`:@@authoring.reports.picker.no-match:No loaded requirement matches the filter.`,
  goAuthoring: $localize`:@@authoring.reports.picker.go-authoring:Open test authoring`,
  goRequirements: $localize`:@@authoring.reports.picker.go-requirements:Open requirements`,
  cappedNodes: $localize`:@@authoring.reports.picker.capped-nodes:Not all rows are listed. Narrow the choice by selecting a parent.`,
  cappedRequirements: $localize`:@@authoring.reports.picker.capped-requirements:Not all rows are listed. Use the filter to narrow the list.`,
};
export const selectedCount = (count: number): string =>
  $localize`:@@authoring.reports.picker.selected-count:${count}:count: selected (max 1000)`;
export const expandLabel = (title: string): string =>
  $localize`:@@authoring.reports.picker.expand:Expand ${title}:title:`;
export const collapseLabel = (title: string): string =>
  $localize`:@@authoring.reports.picker.collapse:Collapse ${title}:title:`;
