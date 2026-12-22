import {
  at,
  basePayload,
  blocksOf,
  CASES,
  expectMalformed,
  h3,
  parseOk,
  t,
  withChanges,
} from './report-document.testing';
import { parseReportDocument } from './report-document';

const CASE_BUGS = at(...CASES, 'groups', 0, 'cases', 0, 'open_bugs');
const LABEL = at(...CASES, 'labels', 'open_bugs');
const BUGS = [
  { key: 'PAY-1', title: 'Total rounds down', url: 'https://acme.atlassian.net/browse/PAY-1' },
  { key: 'WEB-2', title: null, url: null },
];

describe('report test cases: open bugs', () => {
  it('leaves a payload without the member exactly as before, with no label needed', () => {
    const blocks = blocksOf(parseOk(basePayload()), 'test_cases');
    expect(JSON.stringify(blocks)).not.toContain('URL');
  });

  it('adds the heading and table after the stale requirements of the case', () => {
    const before = blocksOf(parseOk(basePayload()), 'test_cases');
    const after = blocksOf(
      parseOk(
        withChanges([
          [LABEL, 'Open bugs'],
          [CASE_BUGS, BUGS],
        ]),
      ),
      'test_cases',
    );
    const added = [
      h3('Open bugs'),
      t(
        ['Reference', 'Title', 'URL'],
        [
          ['PAY-1', 'Total rounds down', 'https://acme.atlassian.net/browse/PAY-1'],
          ['WEB-2', 'WEB-2', ''],
        ],
      ),
    ];
    const start = after.findIndex(
      (block) => block.kind === 'heading' && block.text === 'Open bugs',
    );
    expect(after.slice(start, start + 2)).toEqual(added);
    expect([...after.slice(0, start), ...after.slice(start + 2)]).toEqual(before);
  });

  it('adds no block for an empty list', () => {
    const before = blocksOf(parseOk(basePayload()), 'test_cases');
    const after = blocksOf(
      parseOk(
        withChanges([
          [LABEL, 'Open bugs'],
          [CASE_BUGS, []],
        ]),
      ),
      'test_cases',
    );
    expect(after).toEqual(before);
  });

  it('refuses a member without its label or a bug without a key', () => {
    expectMalformed([['no label', CASE_BUGS, BUGS]]);
    const keyless = withChanges([
      [LABEL, 'Open bugs'],
      [CASE_BUGS, [{ title: 'x', url: null }]],
    ]);
    expect(parseReportDocument(keyless)).toBeNull();
  });
});
