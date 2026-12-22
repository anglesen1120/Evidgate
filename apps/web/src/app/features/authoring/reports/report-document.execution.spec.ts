import { describe, expect, it } from 'vitest';
import {
  basePayload,
  parseOk,
  blocksOf,
  withChanges,
  at,
  h2,
  p,
  t,
  EXEC,
} from './report-document.testing';

describe('parseReportDocument execution states', () => {
  it('renders a manual section with no results as its note, not as zero counts', () => {
    const payload = withChanges([
      [
        at(...EXEC, 'manual'),
        { label: 'Manual results', state: 'none', note: 'No manual execution recorded' },
      ],
    ]);
    const blocks = blocksOf(parseOk(payload), 'execution');
    expect(blocks.slice(3)).toEqual([h2('Manual results'), p('No manual execution recorded')]);
    expect(
      blocks.some((block) => block.kind === 'table' && block.rows.some((row) => row.includes('0'))),
    ).toBe(false);
  });

  it('renders an absent release decision as its note and never as PASS', () => {
    const payload = withChanges([
      [
        at(...EXEC, 'release_decision'),
        { label: 'Release decision', state: 'absent', note: 'No release decision recorded' },
      ],
    ]);
    const blocks = blocksOf(parseOk(payload), 'execution');
    expect(blocks.slice(0, 2)).toEqual([h2('Release decision'), p('No release decision recorded')]);
    expect(blocks[2]).toEqual(h2('Manual results'));
    expect(JSON.stringify(blocks)).not.toContain('PASS');
  });

  it('renders a not-applicable release decision as its note', () => {
    const payload = withChanges([
      [
        at(...EXEC, 'release_decision'),
        {
          label: 'Release decision',
          state: 'not_applicable',
          note: 'A manual scope has no release decision',
        },
      ],
    ]);
    const blocks = blocksOf(parseOk(payload), 'execution');
    expect(blocks[1]).toEqual(p('A manual scope has no release decision'));
    expect(blocks[2]).toEqual(h2('Manual results'));
  });

  it('keeps the recorded manual counts as a header-less table', () => {
    const blocks = blocksOf(parseOk(basePayload()), 'execution');
    expect(blocks[4]).toEqual(
      t(
        [],
        [
          ['Total cases', '3'],
          ['Passed', '1'],
          ['Failed', '0'],
          ['Not executed', '2'],
        ],
      ),
    );
  });
});
