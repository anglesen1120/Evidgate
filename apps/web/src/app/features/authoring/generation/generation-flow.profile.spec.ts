import { TestBed } from '@angular/core/testing';
import type { GenerationEstimateResponse, GenerationCreateResponse } from '@evidgate/sdk';

import { AuthoringGenerationDataService } from '../../../core/data/authoring-generation-data.service';
import { GenerationFlowStore } from './generation-flow.store';
import { catalogueOf, choiceOf, customProfile } from './generation-profile.testing';
import { apiFailure } from './generation-stages.testing';

const ESTIMATE: GenerationEstimateResponse = {
  model_tier: 'small',
  cache_hit: false,
  credit_cost_micro: 500,
  credits_available_micro: 1000,
  cap_blocked: false,
  opt_in: 'on',
  output_kind: 'checklist',
  output_schema_version: 'checklist.v1',
};
const RECEIPT: GenerationCreateResponse = {
  generation_id: 'g1',
  state: 'queued',
  model_tier: 'small',
  cache_hit: false,
  credit_cost_micro: 500,
};
const REF = { profile_id: 'profile-1', version_no: 2, source: 'custom' };
const INTAKE = { action: 'checklist', intake_id: 'i1', feature_node_id: 'node-1' };

describe('GenerationFlowStore role profile and run note', () => {
  const createIntake = vi.fn<AuthoringGenerationDataService['createIntake']>();
  const estimate = vi.fn<AuthoringGenerationDataService['estimate']>();
  const create = vi.fn<AuthoringGenerationDataService['create']>();
  let store: InstanceType<typeof GenerationFlowStore>;

  beforeEach(() => {
    vi.resetAllMocks();
    createIntake.mockResolvedValue({
      intake_id: 'i1',
      state: 'ready',
      caps: {} as never,
      version: 1,
    });
    estimate.mockResolvedValue(ESTIMATE);
    create.mockResolvedValue(RECEIPT);
    TestBed.configureTestingModule({
      providers: [
        GenerationFlowStore,
        { provide: AuthoringGenerationDataService, useValue: { createIntake, estimate, create } },
      ],
    });
    store = TestBed.inject(GenerationFlowStore);
    store.configure({ projectId: 'project-1', locale: 'en', canGenerate: true, narrow: false });
    store.setRequirement('Synthetic requirement');
    store.setFeatureNode('node-1');
  });

  it('sends neither role_profile_ref nor run_note for the platform default', async () => {
    store.setRunNote('Typed before the default was chosen');
    await store.prepare();
    expect(estimate.mock.calls[0]?.[1]).toEqual(INTAKE);
  });

  it('sends the shown ref and normalized note unchanged to estimate and create', async () => {
    store.setProfile(choiceOf());
    store.setRunNote('  Tie\u0302\u0301ng note  ');
    await store.prepare();
    store.confirm();
    await store.submit();
    const body = { ...INTAKE, role_profile_ref: REF, run_note: 'Tiếng note' };
    expect(estimate.mock.calls[0]?.[1]).toEqual(body);
    expect(create.mock.calls[0]?.[1]).toEqual(body);
  });

  it('omits run_note when it is blank', async () => {
    store.setProfile(choiceOf());
    store.setRunNote('   ');
    await store.prepare();
    expect(estimate.mock.calls[0]?.[1]).toEqual({ ...INTAKE, role_profile_ref: REF });
  });

  it('drops the estimate and confirmation when the profile or note changes, keeping the intake', async () => {
    await store.prepare();
    store.confirm();
    store.setProfile(choiceOf());
    expect(store.estimateForInput()).toBeNull();
    expect(store.confirmedSignature()).toBeNull();
    await store.prepare();
    expect(store.confirm()).toBe(true);
    store.setRunNote('Stress error states');
    expect(store.estimateForInput()).toBeNull();
    expect(store.canCreate()).toBe(false);
    await store.prepare();
    expect(createIntake).toHaveBeenCalledTimes(1);
    expect(estimate).toHaveBeenCalledTimes(3);
  });

  it('clears the note once the run is accepted and keeps it after a refusal', async () => {
    store.setProfile(choiceOf());
    store.setRunNote('Stress error states');
    await store.prepare();
    store.confirm();
    create.mockRejectedValueOnce(
      apiFailure({
        kind: 'validation',
        status: 422,
        code: 'request_invalid',
        retryable: false,
        details: [{ path: '/run_note', reason: 'redaction_blocked' }],
      }),
    );
    await store.submit();
    expect(store.runNote()).toBe('Stress error states');
    expect(store.blocking()).toMatchObject({ kind: 'note_redaction', field: 'run_note' });

    store.setRunNote('Stress empty states');
    await store.prepare();
    store.confirm();
    await store.submit();
    expect(store.runNote()).toBe('');
    expect(store.generationId()).toBe('g1');
  });

  it.each([
    [499, false],
    [500, false],
    [501, true],
  ])('counts %i code points after NFC and trim (too long: %s)', async (length, tooLong) => {
    // One astral character and one decomposed Vietnamese letter each count once.
    const note = `  😀e\u0302\u0301${'z'.repeat(length - 2)}  `;
    store.setProfile(choiceOf());
    store.setRunNote(note);
    expect(store.noteLength()).toBe(length);
    expect(store.noteTooLong()).toBe(tooLong);
    await store.prepare();
    expect(estimate).toHaveBeenCalledTimes(tooLong ? 0 : 1);
    expect(store.runNote()).toBe(note);
  });

  it('blocks a choice the output kind does not allow without substituting another', async () => {
    store.setProfile(choiceOf());
    store.setOutputKind('test_case');
    store.toggleItem('item-1');
    expect(store.profileIssue()).toBe('wrong_kind');
    await store.prepare();
    expect(estimate).not.toHaveBeenCalled();
    expect(store.profile()?.ref).toEqual(REF);
  });

  it.each([
    ['retired', [customProfile({ retired: true })]],
    ['gone', []],
  ] as const)('invalidates a %s profile after a catalogue refresh', async (issue, rows) => {
    store.setProfile(choiceOf());
    await store.prepare();
    store.setCatalogue(catalogueOf(rows));
    expect(store.profileIssue()).toBe(issue);
    expect(store.canConfirm()).toBe(false);
    expect(store.profile()?.ref).toEqual(REF);
  });

  it('keeps the pinned version when the head moves on', async () => {
    store.setProfile(choiceOf());
    store.setCatalogue(catalogueOf([customProfile({ version_no: 5 })]));
    expect(store.profileIssue()).toBeNull();
    await store.prepare();
    expect(estimate.mock.calls[0]?.[1]).toEqual({ ...INTAKE, role_profile_ref: REF });
  });
});
