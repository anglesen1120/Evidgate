// The preview description split: Jira's closed ADF node set becomes heading and paragraph blocks
// with the text kept exactly; anything else is shown as the raw string, so nothing sent is hidden.
import { adfBlocks, sourceBody, toFilingPreview } from './filing-model';

function adf(blocks: readonly unknown[]): string {
  return JSON.stringify({ type: 'doc', version: 1, content: blocks });
}

describe('filing model', () => {
  it('sends each source shape under the server names', () => {
    expect(sourceBody({ kind: 'manual_result', manualResultId: 'r1' })).toEqual({
      manual_result_id: 'r1',
    });
    expect(
      sourceBody({ kind: 'attempt', runId: 'run1', executionKey: 'e1', attemptNo: 2 }),
    ).toEqual({ run_id: 'run1', execution_key: 'e1', attempt_no: 2 });
  });

  it('keeps every heading and paragraph of the closed node set, whitespace included', () => {
    const description = adf([
      { type: 'heading', attrs: { level: 3 }, content: [{ type: 'text', text: 'Steps' }] },
      { type: 'paragraph', content: [{ type: 'text', text: 'Open the page' }] },
      { type: 'paragraph', content: [{ type: 'text', text: '   ' }] },
    ]);
    expect(adfBlocks(description)).toEqual([
      { kind: 'heading', text: 'Steps' },
      { kind: 'paragraph', text: 'Open the page' },
      { kind: 'paragraph', text: '   ' },
    ]);
  });

  it.each([
    ['text that is not JSON', 'not json'],
    ['content that is not a list', JSON.stringify({ type: 'doc', version: 1, content: 'x' })],
    ['an unknown node', adf([{ type: 'codeBlock', content: [] }])],
    [
      'a mark on a text node',
      adf([{ type: 'paragraph', content: [{ type: 'text', text: 'a', marks: [] }] }]),
    ],
    ['an extra attribute', adf([{ type: 'heading', attrs: { level: 3, id: 'x' }, content: [] }])],
  ])('answers no blocks for %s', (_name, description) => {
    expect(adfBlocks(description)).toBeNull();
  });

  it('builds the preview with the content hash and the connection id', () => {
    const preview = toFilingPreview('c1', {
      provider: 'linear',
      title: 'T',
      description: 'Body',
      evidence_url: 'https://evidgate.test/r',
      content_hash: 'h1',
    });
    expect(preview).toEqual({
      connectionId: 'c1',
      provider: 'linear',
      title: 'T',
      description: 'Body',
      blocks: null,
      evidenceUrl: 'https://evidgate.test/r',
      contentHash: 'h1',
    });
  });
});
