// Copy of the script dialog's page files section. The kind labels and the words about a gated or
// withheld file are the run-files ones.
import type { ScriptFileProblem } from '../data/script-files.store';

export const SCRIPT_FILES_COPY = {
  heading: $localize`:@@scripts.files.heading:What the generator saw`,
  help: $localize`:@@scripts.files.help:The outline of each page where steps were bound, and a screenshot where one was taken. The words in them come from the tested application and are shown as plain text. Each file you open is recorded in the audit log.`,
  loading: $localize`:@@scripts.files.loading:Loading the page files`,
  empty: $localize`:@@scripts.files.empty:No page files for this script`,
  emptyText: $localize`:@@scripts.files.empty-text:No page outline or screenshot was stored while this script was generated.`,
  showOutline: $localize`:@@scripts.files.show-outline:Show outline`,
  hideOutline: $localize`:@@scripts.files.hide-outline:Hide outline`,
  showScreenshot: $localize`:@@scripts.files.show-screenshot:Show screenshot`,
  hideScreenshot: $localize`:@@scripts.files.hide-screenshot:Hide screenshot`,
  shown: $localize`:@@scripts.files.shown:The file is shown below its buttons.`,
  unchecked: $localize`:@@scripts.files.unchecked:Waiting for the secret scan. It can be opened once the scan passes.`,
  checkAgain: $localize`:@@scripts.files.check-again:Check again`,
  stillWaiting: $localize`:@@scripts.files.still-waiting:Still waiting for the secret scan`,
  removed: $localize`:@@scripts.files.removed:Not available: this file was removed or is waiting to be removed.`,
  outlineKind: $localize`:@@scripts.files.kind-outline:Page outline`,
  truncated: $localize`:@@scripts.files.truncated:This outline was cut short: the page has more than was stored.`,
  noElements: $localize`:@@scripts.files.no-elements:The outline lists no elements.`,
} as const;

interface ProblemCopy {
  readonly title: string;
  readonly description: string;
}

export const SCRIPT_FILE_PROBLEMS: Readonly<
  Record<Exclude<ScriptFileProblem, 'download-failed'>, ProblemCopy>
> = {
  unreadable: {
    title: $localize`:@@scripts.files.unreadable:This file could not be shown here`,
    description: $localize`:@@scripts.files.unreadable-text:The browser could not read it from storage. Try again, or download it.`,
  },
  'too-large': {
    title: $localize`:@@scripts.files.too-large:Too large to show here`,
    description: $localize`:@@scripts.files.too-large-text:Download the file to open it.`,
  },
  invalid: {
    title: $localize`:@@scripts.files.invalid:This file cannot be shown`,
    description: $localize`:@@scripts.files.invalid-text:Its content is not what this screen can read. You can still download it.`,
  },
};

/** The heading of one page's files: the steps that were bound on it. */
export function stepsLabel(stepNos: readonly number[]): string {
  const steps = stepNos.join(', ');
  return stepNos.length === 1
    ? $localize`:@@scripts.files.step:Step ${steps}:steps:`
    : $localize`:@@scripts.files.steps:Steps ${steps}:steps:`;
}

export function outlineRegionLabel(steps: string): string {
  return $localize`:@@scripts.files.outline-label:Page outline, ${steps}:steps:`;
}

export function screenshotAlt(steps: string): string {
  return $localize`:@@scripts.files.screenshot-alt:Screenshot of the page, ${steps}:steps:`;
}
