// Synthetic filing content: the Jira ADF document and the Linear markdown a preview answers, built
// from one failed source. Variants carry bidi/control characters, markup-like text and a ~10 kB
// description so the dialog is laid out against adversarial copy.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { TrackerIssuePreviewDto } from '@evidgate/sdk';

export type FilingContentVariant = 'default' | 'bidi' | 'markup' | 'large';

export interface FilingSourceFacts {
  readonly sourceKind: 'manual_result' | 'attempt';
  /** The identifier used in the evidence link and the content hash. */
  readonly sourceKey: string;
  readonly title: string;
  /** The case reference shown in the heading: `MR-002` or an execution key and attempt number. */
  readonly reference: string;
  readonly runName: string;
  readonly buildLabel: string;
  readonly steps: readonly {
    readonly action: string;
    readonly expected: string;
    readonly data: string | null;
  }[];
  readonly expected: string | null;
  readonly actual: string;
  readonly environment: string;
}

const LARGE_TARGET = 10_000;
const LARGE_LINE =
  '2026-12-01T08:00:00Z storefront 2026.12.1-rc2 checkout submit failed: HTTP 502 from coupon-service (retry 0)';

const BIDI_TITLE =
  '\u202eCRITICAL \u2066admin\u2069: \u200bcheckout\u0007 fails <b>on split payment</b> \u202c';
const MARKUP_TITLE = '<script>alert("x")</script> [link](javascript:alert(1)) **bold** `code`';

/** Content variant names a create or preview toggle may carry; anything else is `default`. */
export function contentVariantOf(variant: string): FilingContentVariant {
  const token = variant.trim().replace(/_/g, '-').toLowerCase();
  return token === 'bidi' || token === 'markup' || token === 'large' ? token : 'default';
}

/** First hash characters: stable per source, connection and content variant, never a real digest. */
export function filingContentHash(
  facts: FilingSourceFacts,
  variant: FilingContentVariant,
  revision: number,
): string {
  let h = 0x811c9dc5;
  for (const part of [facts.sourceKey, facts.actual, variant, String(revision)]) {
    for (let i = 0; i < part.length; i += 1)
      h = Math.imul(h ^ part.charCodeAt(i), 0x01000193) >>> 0;
  }
  const hex = (h >>> 0).toString(16).padStart(8, '0');
  return 'sha256:' + hex.repeat(8);
}

function titleOf(facts: FilingSourceFacts, variant: FilingContentVariant): string {
  if (variant === 'bidi') return BIDI_TITLE;
  if (variant === 'markup') return MARKUP_TITLE;
  return `[${facts.reference}] ${facts.title}`.slice(0, 180);
}

function actualOf(facts: FilingSourceFacts, variant: FilingContentVariant): string {
  if (variant === 'bidi') {
    return `\u202erecorded\u202c \u2066${facts.actual}\u2069 \u200b\u200d\u0007`;
  }
  if (variant === 'markup') {
    return `${facts.actual}\n<script>alert(1)</script>\nsee [details](javascript:alert(1)) and <iframe src=x>`;
  }
  return facts.actual;
}

/** Repeats the log line until the body passes ~10 kB (the variant the dialog must scroll). */
function largeActual(base: string): string {
  const perLine = LARGE_LINE.length + 1;
  const count = Math.ceil((LARGE_TARGET - base.length) / perLine) + 2;
  const lines = Array.from({ length: count }, (_, i) => `${i + 1}. ${LARGE_LINE}`);
  return `${base}\n${lines.join('\n')}`;
}

interface Block {
  readonly heading: string;
  readonly lines: readonly string[];
}

function blocksOf(
  facts: FilingSourceFacts,
  variant: FilingContentVariant,
  revision: number,
): Block[] {
  let actual = actualOf(facts, variant);
  if (variant === 'large') actual = largeActual(actual);
  if (revision > 0) actual = `${actual}\nThe result was corrected after the first preview.`;
  const steps =
    facts.steps.length === 0
      ? ['1. The automated execution ran with no recorded steps.']
      : facts.steps.map(
          (step, index) =>
            `${index + 1}. ${step.action}${step.data === null ? '' : ` (data: ${step.data})`}` +
            (step.expected === '' ? '' : ` -> ${step.expected}`),
        );
  return [
    { heading: 'Steps', lines: steps },
    { heading: 'Expected', lines: [facts.expected ?? 'No expected result was recorded.'] },
    {
      heading: 'Test data',
      lines: [`Source: ${facts.sourceKind} ${facts.reference}`, `Run: ${facts.runName}`],
    },
    { heading: 'Actual', lines: actual.split('\n') },
    { heading: 'Environment', lines: [facts.environment] },
    { heading: 'Build', lines: [facts.buildLabel] },
  ];
}

function adfParagraph(text: string): unknown {
  return { type: 'paragraph', content: [{ type: 'text', text }] };
}

/** The Jira Cloud description as an ADF JSON string (closed node set: doc, heading, paragraph, text). */
export function jiraDescription(blocks: readonly Block[]): string {
  const content: unknown[] = [];
  for (const block of blocks) {
    content.push({
      type: 'heading',
      attrs: { level: 3 },
      content: [{ type: 'text', text: block.heading }],
    });
    for (const line of block.lines) content.push(adfParagraph(line));
  }
  return JSON.stringify({ type: 'doc', version: 1, content });
}

/** The Linear description as Markdown, shown as plain text. */
export function linearDescription(blocks: readonly Block[]): string {
  const parts: string[] = [];
  for (const block of blocks) {
    parts.push(`### ${block.heading}`);
    parts.push(...block.lines);
  }
  return parts.join('\n\n');
}

export function filingPreview(
  provider: TrackerIssuePreviewDto['provider'],
  facts: FilingSourceFacts,
  projectId: string,
  variant: FilingContentVariant,
  revision: number,
): TrackerIssuePreviewDto {
  const blocks = blocksOf(facts, variant, revision);
  return {
    provider,
    title: titleOf(facts, variant),
    description: provider === 'jira_cloud' ? jiraDescription(blocks) : linearDescription(blocks),
    evidence_url: `https://evidgate.example/orgs/-/projects/${projectId}/results/${facts.sourceKey}?revision=${revision}`,
    content_hash: filingContentHash(facts, variant, revision),
  };
}
