// The run page's headings and tab labels. Read per page instance, so a catalog loaded after this
// module was imported still applies.

export function runDetailCopy() {
  return {
    title: $localize`:@@runs.detail.title:Run detail`,
    sections: $localize`:@@runs.detail.sections:Run sections`,
    back: $localize`:@@runs.detail.back:Back to runs`,
    evidence: $localize`:@@runs.evidence.title:Evidence`,
    decision: $localize`:@@runs.decision.title:Latest live decision`,
    decisionTab: $localize`:@@runs.detail.decision-tab-compact:Live decision`,
    files: $localize`:@@runs.detail.files:Files`,
  };
}

export function runDetailTabs(copy: ReturnType<typeof runDetailCopy>) {
  return [
    { id: 'attempts', label: $localize`:@@runs.detail.attempts.title:Attempts` },
    { id: 'evidence', label: copy.evidence },
    { id: 'decision', label: copy.decisionTab },
    { id: 'context', label: $localize`:@@runs.detail.context-tab:Context` },
  ] as const;
}
