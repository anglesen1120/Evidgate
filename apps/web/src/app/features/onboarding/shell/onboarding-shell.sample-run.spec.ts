import { By } from '@angular/platform-browser';

import { runState } from '../onboarding.store.test-support';
import { mountShell, ReportCompareStub, SampleRunStub } from './onboarding-shell.spec-support';

describe('OnboardingShellComponent at steps 3 and 4', () => {
  it('shows the sample run with the wizard scope and records the run it observes', async () => {
    const { fixture, root, store } = await mountShell();
    store.viewStep.set(3);
    await fixture.whenStable();
    expect(root.querySelector('[data-testid="sample-run-step"]')?.textContent).toContain(
      'org-1 project-1',
    );
    expect(root.querySelector('[data-testid="report-compare-step"]')).toBeNull();

    const step = fixture.debugElement.query(By.directive(SampleRunStub))
      .componentInstance as SampleRunStub;
    const run = runState('run-1', 'evidence-1');
    step.runObserved.emit(run);
    expect(store.recordSampleRun).toHaveBeenCalledWith('org-1', 'project-1', run);
  });

  it('passes the known sample run to step 4 and records the run it observes there', async () => {
    const { fixture, store } = await mountShell();
    store.viewStep.set(4);
    await fixture.whenStable();

    const step = fixture.debugElement.query(By.directive(ReportCompareStub))
      .componentInstance as ReportCompareStub;
    expect(step.sampleRun()).toBe(store.progress()?.sampleRun ?? null);
    const run = runState('run-1', 'evidence-1');
    step.runObserved.emit(run);
    expect(store.recordSampleRun).toHaveBeenCalledWith('org-1', 'project-1', run);
  });
});
