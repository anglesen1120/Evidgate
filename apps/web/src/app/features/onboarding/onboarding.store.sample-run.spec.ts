// The sample step reports the run it follows; the wizard's marks must move with it while the
// visitor stays on the step.

import { PROJECT, runState, setupOnboardingStore } from './onboarding.store.test-support';

describe('OnboardingStore.recordSampleRun', () => {
  const run = (state: 'running' | 'complete' | 'incomplete') => ({
    ...runState('r-1', null),
    state,
  });

  async function atStepThree() {
    const setup = setupOnboardingStore();
    setup.data.projects = [PROJECT];
    await setup.store.load('o-1', PROJECT.id);
    return setup.store;
  }

  it.each(['complete', 'incomplete'] as const)(
    'opens Next on a %s run without leaving step 3',
    async (state) => {
      const store = await atStepThree();
      store.recordSampleRun('o-1', PROJECT.id, run('running'));
      expect(store.done()[3]).toBe(false);
      expect(store.canGoNext()).toBe(false);

      store.recordSampleRun('o-1', PROJECT.id, run(state));

      expect(store.done()[3]).toBe(true);
      expect(store.done()[4]).toBe(false);
      expect(store.canGoNext()).toBe(true);
      expect(store.viewStep()).toBe(3);
    },
  );

  it('takes the marks back when the followed run is canceled', async () => {
    const store = await atStepThree();
    store.recordSampleRun('o-1', PROJECT.id, run('running'));
    store.recordSampleRun('o-1', PROJECT.id, null);
    expect(store.progress()?.sampleRun).toBeNull();
    expect(store.done()[3]).toBe(false);
    expect(store.canGoNext()).toBe(false);
  });

  it('marks step 4 once the run carries an evidence revision', async () => {
    const store = await atStepThree();
    store.recordSampleRun('o-1', PROJECT.id, {
      ...run('complete'),
      current_evidence_revision_id: 'evidence-1',
    });
    expect(store.done()[4]).toBe(true);
    expect(store.viewStep()).toBe(3);
  });

  it('ignores a run that arrives for another project', async () => {
    const store = await atStepThree();
    store.recordSampleRun('o-1', 'p-other', run('complete'));
    store.recordSampleRun('o-other', PROJECT.id, run('complete'));
    expect(store.done()[3]).toBe(false);
  });
});
