import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import { releaseViewOf, type ReleaseView } from '../data/release-model';
import { ReleaseEvidenceContextComponent } from './release-evidence-context.component';
import type { DecisionAvailability } from './release-view-facts';
import { evaluated, missing, releaseDecision, releaseDetail } from './release-view.testing';

class ContextHarness extends ComponentHarness {
  static hostSelector = 'app-release-evidence-context';
  readonly text = async () => (await this.host()).text();
}

async function content(view: ReleaseView, availability: DecisionAvailability = 'ready') {
  TestBed.configureTestingModule({ providers: [provideRouter([])] });
  const fixture = TestBed.createComponent(ReleaseEvidenceContextComponent);
  fixture.componentRef.setInput('view', view);
  fixture.componentRef.setInput('availability', availability);
  fixture.detectChanges();
  return (await TestbedHarnessEnvironment.harnessForFixture(fixture, ContextHarness)).text();
}

describe('ReleaseEvidenceContextComponent', () => {
  it('lists only components needing attention and the pinned policy revision', async () => {
    const view = releaseViewOf(
      releaseDetail(),
      releaseDecision({
        completeness: 'incomplete',
        components: [evaluated('web'), missing('api')],
      }),
    );
    const text = await content(view);
    expect(text).toContain('api — Missing');
    expect(text).toContain('No eligible run is bound.');
    expect(text).not.toContain('web —');
    expect(text).toContain('pr-12');
    expect(text).toContain('A later policy change does not rewrite this stored evaluation.');
  });

  it('pins no policy while pending', async () => {
    const view = releaseViewOf(
      releaseDetail(),
      releaseDecision({
        status: 'pending',
        decision: null,
        id: null,
        completeness: null,
        components: null,
        created_at: null,
        policy_revision_id: null,
      }),
    );
    const text = await content(view);
    expect(text).toContain('No stored evaluation yet.');
    expect(text).not.toContain('Pinned policy');
  });

  it('says reasons are hidden, not absent, when the decision read is refused', async () => {
    const text = await content(releaseViewOf(releaseDetail(), null), 'hidden');
    expect(text).toContain('The stored decision is hidden');
    expect(text).not.toContain('No component carries a stored reason.');
  });
});
