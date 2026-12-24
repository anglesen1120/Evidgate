import { describe, expect, it } from 'vitest';
import { parseReportDocument } from './report-document';
import {
  DECISION_ID,
  HOSTILE_CASE,
  HOSTILE_KEY,
  HOSTILE_LABEL,
  HOSTILE_REQUIREMENT,
  OUTCOMES,
  SCOPE_NOTE,
  releasePayload,
} from './report-document.release.testing';
import {
  applyAt,
  at,
  basePayload,
  blocksOf,
  h2,
  p,
  parseOk,
  t,
  type Path,
} from './report-document.testing';

const AUTOMATED: Path = ['sections', 4, 'data'];
const COUNTED: Path = [...AUTOMATED, 'components', 0];
const UNCOUNTED: Path = [...AUTOMATED, 'components', 1];

describe('parseReportDocument release report members', () => {
  it('renders each component in order, one row per requirement group and case', () => {
    const blocks = blocksOf(parseOk(releasePayload()), 'automated_results');

    expect(blocks.slice(0, 3)).toEqual([
      p(SCOPE_NOTE),
      h2(HOSTILE_KEY),
      t(
        [],
        [
          ['Component', HOSTILE_KEY],
          ['Label', HOSTILE_LABEL],
          ['Digest', 'sha256:abc'],
          ['Run', 'run-1'],
          ['Evidence revision', '3'],
          ['Decision', 'FAIL'],
          ['Reasons', 'A required test failed (required_test_failed); scope_narrow'],
        ],
      ),
    ]);
    expect(blocks[3]).toEqual(
      t(
        [],
        [
          ['Total cases', '10'],
          ...OUTCOMES.map(([key, label]) => [label, key === 'passed' ? '2' : '1']),
        ],
      ),
    );
    expect(blocks[4]).toMatchObject({
      columns: ['Requirement', 'Case', 'Outcome'],
      rows: [
        ['REQ-1 Login works', 'Signs in', 'Passed'],
        ...OUTCOMES.slice(1).map(([key, label]) => ['REQ-1 Login works', `Case ${key}`, label]),
        [HOSTILE_REQUIREMENT, 'Signs in', 'Passed'],
        ['Not linked to a requirement', HOSTILE_CASE, 'Failed'],
      ],
    });
  });

  it('shows a component without a counted run as note and reasons, with no table', () => {
    const blocks = blocksOf(parseOk(releasePayload()), 'automated_results');

    expect(blocks.slice(5)).toEqual([
      h2('worker'),
      t(
        [],
        [
          ['Component', 'worker'],
          ['Run', 'No run was counted for this component'],
          ['Reasons', 'No run (no_run)'],
        ],
      ),
    ]);
  });

  it('marks only a passed outcome as success, and an unrecognised one as neutral', () => {
    const payload = releasePayload();
    applyAt(payload, at(...COUNTED, 'groups', 2, 'cases', 0, 'outcome'), 'constructor');
    const cases = blocksOf(parseOk(payload), 'automated_results')[4];

    expect(cases).toMatchObject({
      status: {
        column: 2,
        tones: [
          'success',
          'danger',
          'danger',
          'danger',
          'warning',
          'neutral',
          'warning',
          'neutral',
          'neutral',
          'success',
          'neutral',
        ],
      },
    });
  });

  it('adds only the scope notes and the decision id to the existing sections', () => {
    const release = parseOk(releasePayload());
    const earlier = parseOk(basePayload());

    const plan = blocksOf(release, 'test_plan');
    expect(plan[3]).toEqual(p(SCOPE_NOTE));
    expect([...plan.slice(0, 3), ...plan.slice(4)]).toEqual(blocksOf(earlier, 'test_plan'));
    const trace = blocksOf(release, 'traceability');
    expect(trace[0]).toEqual(p(SCOPE_NOTE));
    expect(trace.slice(1)).toEqual(blocksOf(earlier, 'traceability'));
    const execution = blocksOf(release, 'execution');
    expect(execution[2]).toEqual(t([], [['Decision ID', DECISION_ID]]));
    expect([...execution.slice(0, 2), ...execution.slice(3)]).toEqual(
      blocksOf(earlier, 'execution'),
    );
    expect(blocksOf(release, 'test_cases')).toEqual(blocksOf(earlier, 'test_cases'));
  });

  it('renders a payload without the new members as before', () => {
    const document = parseOk(basePayload());

    expect(document.sections.map((section) => section.id)).toEqual([
      'test_plan',
      'test_cases',
      'traceability',
      'execution',
    ]);
    expect(blocksOf(document, 'execution').slice(0, 3)).toEqual([
      h2('Release decision'),
      p('INCONCLUSIVE'),
      t(['Reasons'], [['manual_evidence_missing'], ['scope_narrow']]),
    ]);
    expect(blocksOf(document, 'test_plan')[3]).toEqual(h2('Requirements'));
  });

  it.each<[string, Path, unknown?]>([
    ['components is not a list', at(...AUTOMATED, 'components'), {}],
    ['labels are missing', at(...AUTOMATED, 'labels')],
    ['scope note is not text', at(...AUTOMATED, 'scope_note'), 7],
    ['component key is missing', at(...COUNTED, 'key')],
    ['run state is unknown', at(...UNCOUNTED, 'run', 'state'), 'maybe'],
    ['counted run has no id', at(...COUNTED, 'run', 'run_id')],
    ['uncounted run has no note', at(...UNCOUNTED, 'run', 'note')],
    ['reasons hold a non-string', at(...COUNTED, 'run', 'reasons'), [1]],
    ['counts are missing', at(...COUNTED, 'counts')],
    ['requirement is missing', at(...COUNTED, 'groups', 0, 'requirement')],
    ['not-linked group has no label', at(...COUNTED, 'groups', 2, 'label')],
    ['case name is not text', at(...COUNTED, 'groups', 0, 'cases', 0, 'name'), { html: 'x' }],
    ['case outcome is missing', at(...COUNTED, 'groups', 0, 'cases', 0, 'outcome')],
  ])('refuses the whole payload when %s', (_name, path, value) => {
    const payload = releasePayload();
    applyAt(payload, path, value);

    expect(parseReportDocument(payload)).toBeNull();
  });
});
