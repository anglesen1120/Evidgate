import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';

import type { DecisionViewModel } from '../../../shared/run/decision-view-model';
import { NewerEvidenceNoticeComponent } from './newer-evidence-notice.component';

class NoticeHarness extends ComponentHarness {
  static hostSelector = 'app-newer-evidence-notice';
  readonly text = async () => (await this.host()).text();
}

const EVALUATED: Extract<DecisionViewModel, { kind: 'evaluated' }> = {
  kind: 'evaluated',
  decision: 'PASS',
  evaluationId: 'e-1',
  evidenceRevision: 2,
  completeness: 'complete',
  outcome: 'all_passed',
  missing: [],
  reasons: [],
  policyHash: 'sha256:p',
  manifestHash: 'sha256:m',
  evaluatorVersion: '1',
  mode: 'live',
};

describe('NewerEvidenceNoticeComponent', () => {
  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideZonelessChangeDetection()] });
  });

  async function textFor(decision: DecisionViewModel | null): Promise<string> {
    const fixture = TestBed.createComponent(NewerEvidenceNoticeComponent);
    fixture.componentRef.setInput('decision', decision);
    return (await TestbedHarnessEnvironment.harnessForFixture(fixture, NoticeHarness)).text();
  }

  it('names the unevaluated revision and the one the decision covers', async () => {
    const text = await textFor({ ...EVALUATED, newerEvidenceRevision: 3 });
    expect(text).toContain(
      'Newer evidence revision 3 is not evaluated yet; this decision covers revision 2.',
    );
  });

  it.each([
    ['a decision on the newest revision', EVALUATED],
    ['a pending decision', { kind: 'pending' } as const],
    ['no decision read', null],
  ])('says nothing for %s', async (_name, decision) => {
    expect(await textFor(decision)).toBe('');
  });
});
