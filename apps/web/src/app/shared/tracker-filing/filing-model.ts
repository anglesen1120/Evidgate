// What the filing dialog shows and sends: the failed source in either of its two shapes, the
// connections that may file, and the preview split into display blocks (the Jira ADF node set is
// closed to doc/heading/paragraph/text; the Linear description is Markdown shown as plain text).
import type { TrackerIssuePreviewDto, TrackerIssueSourceDto } from '@evidgate/sdk';

export type FilingSource =
  | { readonly kind: 'manual_result'; readonly manualResultId: string }
  | {
      readonly kind: 'attempt';
      readonly runId: string;
      readonly executionKey: string;
      readonly attemptNo: number;
    };

export interface FilingConnection {
  readonly id: string;
  readonly provider: 'jira_cloud' | 'linear';
}

/** One display block of a preview description; `heading` is a section name, never markup. */
// Text is kept exactly as sent: what the viewer confirms is what the tracker receives.
export interface FilingBlock {
  readonly kind: 'heading' | 'paragraph';
  readonly text: string;
}

/** What a preview answered, on screen before anything is sent. */
export interface FilingPreview {
  readonly connectionId: string;
  readonly provider: 'jira_cloud' | 'linear';
  readonly title: string;
  readonly description: string;
  /** Null shows `description` itself: Linear Markdown, or ADF outside the closed node set. */
  readonly blocks: readonly FilingBlock[] | null;
  readonly evidenceUrl: string;
  readonly contentHash: string;
}

/** The six server states plus the refusal reason (a closed set the server owns). */
export type FilingState = 'reserved' | 'created' | 'linked' | 'link_failed' | 'unknown' | 'refused';

export type FilingOutcome = 'created' | 'already_filed' | 'filed_neutral';

export interface FilingAnswer {
  readonly state: FilingState;
  readonly refusalReason: string | null;
  readonly issueKey: string | null;
  readonly url: string | null;
  readonly alreadyFiled: boolean;
  readonly outcome: FilingOutcome | null;
  readonly operationId: string;
}

/** The body the preview and create routes take; the two source shapes are sent as the server names them. */
export function sourceBody(source: FilingSource): TrackerIssueSourceDto {
  return source.kind === 'manual_result'
    ? { manual_result_id: source.manualResultId }
    : { run_id: source.runId, execution_key: source.executionKey, attempt_no: source.attemptNo };
}

type AdfObject = Readonly<Record<string, unknown>>;

/** `value` as an object holding exactly `keys`; anything more would be sent but not shown. */
function exactly(value: unknown, ...keys: readonly string[]): AdfObject | null {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) return null;
  const object: AdfObject = { ...value };
  const found = Object.keys(object);
  return found.length === keys.length && keys.every((key) => found.includes(key)) ? object : null;
}

function textOf(content: unknown): string | null {
  if (!Array.isArray(content)) return null;
  let text = '';
  for (const raw of content) {
    const node = exactly(raw, 'type', 'text');
    const part = node?.['text'];
    if (node?.['type'] !== 'text' || typeof part !== 'string') return null;
    text += part;
  }
  return text;
}

function blockOf(raw: unknown): FilingBlock | null {
  const heading = exactly(raw, 'type', 'attrs', 'content');
  if (heading) {
    const level = exactly(heading['attrs'], 'level')?.['level'];
    const text = textOf(heading['content']);
    return heading['type'] === 'heading' && level === 3 && text !== null
      ? { kind: 'heading', text }
      : null;
  }
  const paragraph = exactly(raw, 'type', 'content');
  const text = textOf(paragraph?.['content']);
  return paragraph?.['type'] === 'paragraph' && text !== null ? { kind: 'paragraph', text } : null;
}

/** The closed ADF node set as display blocks; null for any other node, mark, key or bad JSON. */
export function adfBlocks(description: string): readonly FilingBlock[] | null {
  let parsed: unknown;
  try {
    parsed = JSON.parse(description);
  } catch {
    return null;
  }
  const doc = exactly(parsed, 'type', 'version', 'content');
  const content = doc?.['content'];
  if (doc?.['type'] !== 'doc' || doc['version'] !== 1 || !Array.isArray(content)) return null;
  const blocks: FilingBlock[] = [];
  for (const raw of content) {
    const block = blockOf(raw);
    if (!block) return null;
    blocks.push(block);
  }
  return blocks;
}

export function toFilingPreview(connectionId: string, dto: TrackerIssuePreviewDto): FilingPreview {
  return {
    connectionId,
    provider: dto.provider,
    title: dto.title,
    description: dto.description,
    blocks: dto.provider === 'jira_cloud' ? adfBlocks(dto.description) : null,
    evidenceUrl: dto.evidence_url,
    contentHash: dto.content_hash,
  };
}
