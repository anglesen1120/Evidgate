export const REQUIREMENT_COVERAGE_COPY = {
  title: $localize`:@@authoring.requirements.coverage.title:Coverage`,
  intro: $localize`:@@authoring.requirements.coverage.intro:Traceability counts for this requirement. Counts are server totals and do not state whether the requirement is covered.`,
  linkedCases: $localize`:@@authoring.requirements.coverage.linked-cases:Linked manual cases`,
  approvedCases: $localize`:@@authoring.requirements.coverage.approved-cases:Approved manual cases`,
  pinnedTargets: $localize`:@@authoring.requirements.coverage.pinned-targets:Pinned targets`,
  staleLinks: $localize`:@@authoring.requirements.coverage.stale-links:Stale pins`,
  countsNote: $localize`:@@authoring.requirements.coverage.counts-note:Server totals across all links. The case table in Links may show one page only.`,
  staleNotice: $localize`:@@authoring.requirements.coverage.stale-notice:Last loaded; refresh failed.`,
  empty: $localize`:@@authoring.requirements.coverage.empty:No tests linked to this requirement.`,
  resultsTitle: $localize`:@@authoring.requirements.coverage.results-title:Results not available`,
  resultsBody: $localize`:@@authoring.requirements.coverage.results-body:A manual-result source is not available for this view.`,
  itemOnlyOne: $localize`:@@authoring.requirements.coverage.item-only-one:1 linked item; no reachable manual cases.`,
  itemOnlyMany: (count: number) =>
    $localize`:@@authoring.requirements.coverage.item-only-many:${count}:count: linked items; no reachable manual cases.`,
  unknownTitle: $localize`:@@authoring.requirements.coverage.unknown-title:Unknown result state`,
  unknownBody: $localize`:@@authoring.requirements.coverage.unknown-body:This response has a result shape this view does not support. Counts are hidden until the view loads again.`,
  retry: $localize`:@@authoring.requirements.coverage.retry:Retry`,
};
