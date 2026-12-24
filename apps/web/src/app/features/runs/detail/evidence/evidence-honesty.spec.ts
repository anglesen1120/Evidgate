// Missing, expired and unparsed evidence must never read as a pass: not in words, not in an icon
// and not in a tone. The evidence region and the producer ledger are checked together.
import { provideZonelessChangeDetection, type Type } from '@angular/core';
import { type ComponentFixture, TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { provideRouter } from '@angular/router';
import { HlmIcon } from '@evidgate/ui/icon';
import type { EvidenceRevision } from '@evidgate/sdk';

import type { DecisionViewModel } from '../../../../shared/run/decision-view-model';
import { StatusPillComponent } from '../../../../shared/ui/chips/status-pill.component';
import { stubLayoutApis } from '../../../../shared/testing/layout.testing';
import type { ProducerSlot } from '../producers/producer-slots';
import { ProducerStatusTableComponent } from '../producers/producer-status-table.component';
import { EvidencePanelComponent } from './evidence-panel.component';

const PASS_WORD = /\bpass(?:ed|ing)?\b/iu;
const SUCCESS_ICON = /check/iu;

/** The wire may name a literal the client type does not know, so `missing` widens to strings. */
function revision(missing: string[]): EvidenceRevision {
  const served: EvidenceRevision = {
    revision_no: 3,
    created_at: '2026-05-01T10:00:00Z',
    completeness: 'incomplete',
    missing: [],
    evaluation_id: null,
  };
  return Object.assign(served, { missing });
}

/** A passing decision of a newer revision: a pin on an older one must not borrow it. */
const NEWER_PASS: DecisionViewModel = {
  kind: 'evaluated',
  decision: 'PASS',
  evaluationId: 'evaluation-4',
  evidenceRevision: 4,
  completeness: 'complete',
  outcome: 'all_passed',
  missing: [],
  reasons: [],
  policyHash: 'policy-hash-1',
  manifestHash: 'manifest-hash-1',
  evaluatorVersion: 'evaluator-1.4.0',
  mode: 'live',
};

function slot(producerId: string, facts: Partial<ProducerSlot>): ProducerSlot {
  return {
    producerId,
    identityState: null,
    finalizeStatus: null,
    lastSequence: null,
    count: null,
    expected: null,
    staleEpochEvents: null,
    afterCancelEvents: null,
    ...facts,
  };
}

const UNPROVEN_SLOTS: readonly ProducerSlot[] = [
  // Never reported.
  slot('shard-1', {}),
  // Reported short and left open.
  slot('shard-2', { identityState: 'unbound', finalizeStatus: 'open', count: 7, expected: 9 }),
  // Events from an expired epoch, and a state the client does not know.
  slot('shard-3', { finalizeStatus: 'unparsed_state', staleEpochEvents: 2, afterCancelEvents: 1 }),
];

describe('unproven evidence never reads as a pass', () => {
  beforeEach(() => {
    stubLayoutApis();
    TestBed.configureTestingModule({
      providers: [provideZonelessChangeDetection(), provideRouter([])],
    });
  });
  afterEach(() => {
    TestBed.resetTestingModule();
    vi.unstubAllGlobals();
  });

  async function render<T>(
    component: Type<T>,
    inputs: Record<string, unknown>,
  ): Promise<ComponentFixture<T>> {
    const fixture = TestBed.createComponent(component);
    for (const [name, value] of Object.entries(inputs)) fixture.componentRef.setInput(name, value);
    await fixture.whenStable();
    return fixture;
  }

  function expectNoPass(fixture: ComponentFixture<unknown>): void {
    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).not.toMatch(PASS_WORD);
    const labels = [...root.querySelectorAll('[aria-label], [title]')].map(
      (node) => `${node.getAttribute('aria-label')} ${node.getAttribute('title')}`,
    );
    expect(labels.join(' ')).not.toMatch(PASS_WORD);
    const icons = fixture.debugElement
      .queryAll(By.directive(HlmIcon))
      .map((icon) => (icon.componentInstance as HlmIcon).name());
    expect(icons.filter((name) => SUCCESS_ICON.test(name))).toEqual([]);
    const tones = fixture.debugElement
      .queryAll(By.directive(StatusPillComponent))
      .map((pill) => (pill.componentInstance as StatusPillComponent).tone());
    expect(tones).not.toContain('success');
  }

  it.each([
    ['missing', ['missing_shard', 'count_mismatch', 'missing_result']],
    ['expired', ['artifact_missing', 'stale_epoch']],
    ['unparsed', ['unknown_status', 'setup_error', 'not_a_code']],
    ['incomplete with no reason served', []],
  ])('keeps %s evidence off any pass, beside a newer passing decision', async (_state, missing) => {
    const pinned = revision(missing);
    const fixture = await render(EvidencePanelComponent, {
      decision: NEWER_PASS,
      pinnedRevision: 3,
      pinned,
      revisions: [pinned],
      revisionsStatus: 'ready',
      newerRevisionExists: true,
      latestRevisionNo: 4,
    });

    const region = (fixture.nativeElement as HTMLElement).querySelector('[data-evidence-missing]');
    expect(region?.textContent).toContain(missing[0] ?? 'Missing evidence reasons unavailable');
    expectNoPass(fixture);
  });

  it.each([
    ['nothing frozen', { revisions: [], revisionsStatus: 'ready', pinnedRevision: null }],
    ['a pin that is not served', { revisions: [], revisionsStatus: 'ready', pinnedRevision: 9 }],
    ['an unread list', { revisions: null, revisionsStatus: 'error', pinnedRevision: 3 }],
  ])('claims no verdict with %s', async (_state, inputs) => {
    const fixture = await render(EvidencePanelComponent, {
      decision: { kind: 'pending' },
      ...inputs,
    });

    expectNoPass(fixture);
  });

  it('keeps silent, open and unparsed producer slots off any pass', async () => {
    const fixture = await render(ProducerStatusTableComponent, {
      slots: UNPROVEN_SLOTS,
      status: 'ready',
      runAfterCancelEvents: 1,
    });

    expect((fixture.nativeElement as HTMLElement).textContent).toContain('unparsed_state');
    expectNoPass(fixture);
  });
});
