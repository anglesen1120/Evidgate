import { By } from '@angular/platform-browser';

import { runState } from '../onboarding.store.test-support';
import { mountShell, SampleRunStub } from './onboarding-shell.spec-support';

describe('OnboardingShellComponent at step 3', () => {
  it('shows the sample run with the wizard scope and records the run it observes', async () => {
    const { fixture, root, store } = await mountShell();
    store.viewStep.set(3);
    await fixture.whenStable();
    expect(root.querySelector('[data-testid="sample-run-step"]')?.textContent).toContain(
      'org-1 project-1',
    );
    expect(root.querySelector('[data-testid="onboarding-step-pending"]')).toBeNull();

    const step = fixture.debugElement.query(By.directive(SampleRunStub))
      .componentInstance as SampleRunStub;
    const run = runState('run-1', 'evidence-1');
    step.runObserved.emit(run);
    expect(store.recordSampleRun).toHaveBeenCalledWith('org-1', 'project-1', run);
  });
});
