// The AI output kinds written from stored run results, and when this build may offer them.

/** The entry whose screens each kind reads from; a kind with no entry is always offered. */
const ENTRY_OF_KIND: Readonly<Record<string, string>> = {
  release_summary: 'releases',
  failure_triage: 'runs',
};

/** Hides the offer only: a stored value keeps its name wherever it is shown. */
export function isAiKindOffered(kind: string, entryActive: (id: string) => boolean): boolean {
  const entry = Object.hasOwn(ENTRY_OF_KIND, kind) ? ENTRY_OF_KIND[kind] : undefined;
  return entry === undefined || entryActive(entry);
}
