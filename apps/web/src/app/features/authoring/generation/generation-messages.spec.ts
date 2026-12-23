import type { GenerationDetailDto } from '@evidgate/sdk';
import {
  BLOCKING_TEXT,
  OUTCOME_TEXT,
  UNAVAILABLE_TEXT,
  UNKNOWN_OUTCOME_TEXT,
  blockingText,
  generationAnnouncement,
  isKnownOutcomeCode,
  outcomeText,
  runErrorText,
  stageAnnouncement,
  transitionKey,
} from './generation-messages';
import { authoringIntakeText } from '../authoring-intake-messages';
const LOCALES = ['vi', 'en'] as const;

describe('generation messages', () => {
  it('has a non-empty vi and en line for every outcome code the contract names', () => {
    for (const code of Object.keys(OUTCOME_TEXT)) {
      for (const locale of LOCALES) {
        expect(outcomeText(code, locale).trim().length, `${code}.${locale}`).toBeGreaterThan(0);
      }
    }
    expect(Object.keys(OUTCOME_TEXT)).toEqual(
      expect.arrayContaining([
        'ok',
        'timeout',
        'llm_schema_violation',
        'budget_exceeded',
        'error',
        'blocked_leak',
        'blocked_no_optin',
        'cache_hit',
        'blocked_kill_switch',
        'canceled',
      ]),
    );
  });

  it('shows an unknown code with the generic sentence and null as Unavailable', () => {
    for (const locale of LOCALES) {
      expect(outcomeText('a_new_code', locale)).toBe(UNKNOWN_OUTCOME_TEXT[locale]);
      expect(isKnownOutcomeCode('a_new_code')).toBe(false);
      expect(outcomeText(null, locale)).toBe(UNAVAILABLE_TEXT[locale]);
      expect(isKnownOutcomeCode(null)).toBe(false);
      expect(isKnownOutcomeCode('ok')).toBe(true);
    }
    expect(UNAVAILABLE_TEXT.en).toBe('Unavailable');
  });

  it('gives every run error code the server records its own sentence, and others the generic one', () => {
    const codes = [
      'llm_timeout',
      'llm_provider_error',
      'llm_call_failed',
      'llm_call_error',
      'llm_call_missing',
      'generation_interrupted',
      'input_unavailable',
      'input_too_large',
      'draft_write_failed',
      'stale_target',
      'unavailable',
      'llm_schema_violation',
      'healing_unavailable',
      'ai_credit_exhausted',
      'budget_exceeded',
      'ai_spend_cap_reached',
      'ai_model_not_supported',
    ];
    for (const locale of LOCALES) {
      const sentences = codes.map((code) => runErrorText(code, locale));
      expect(new Set(sentences).size).toBe(codes.length);
      expect(sentences).not.toContain(UNKNOWN_OUTCOME_TEXT[locale]);
      expect(runErrorText('constructor', locale)).toBe(UNKNOWN_OUTCOME_TEXT[locale]);
    }
  });

  it('gives every blocking kind its own non-empty vi and en sentence', () => {
    for (const kind of Object.keys(BLOCKING_TEXT) as (keyof typeof BLOCKING_TEXT)[]) {
      for (const locale of LOCALES) {
        expect(blockingText(kind, locale).trim().length, `${kind}.${locale}`).toBeGreaterThan(0);
      }
    }
  });

  it('says a refused text input with the intake catalogue sentence', () => {
    for (const locale of LOCALES) {
      expect(blockingText('secret_value_detected', locale)).toBe(
        authoringIntakeText('secret_value_detected', locale),
      );
      expect(blockingText('rate_limited', locale)).not.toBe(
        blockingText('credits_exhausted', locale),
      );
    }
  });

  it('builds a live announcement from state and stage, and terminal from state and outcome', () => {
    const live = detail({ state: 'running', stage: 'generate' });
    expect(generationAnnouncement(live, 'en')).toContain('running');
    expect(generationAnnouncement(live, 'vi')).toContain('Giai đoạn');
    const failed = detail({ state: 'failed', outcome: 'timeout' });
    expect(generationAnnouncement(failed, 'en')).toContain('timed out');
    expect(generationAnnouncement(failed, 'vi')).toContain('hết thời gian');
    expect(generationAnnouncement(detail({ state: 'succeeded', outcome: 'ok' }), 'en')).toContain(
      'successfully',
    );
    expect(stageAnnouncement('validate', 'en')).toContain('validating');
    expect(stageAnnouncement('mystery', 'en')).toBe('');
  });

  it('changes the transition key only when state, stage or terminal outcome changes', () => {
    const a = detail({ state: 'running', stage: 'generate' });
    const b = detail({ state: 'running', stage: 'validate' });
    expect(transitionKey(a)).not.toBe(transitionKey(b));
    expect(transitionKey(a)).toBe(transitionKey(detail({ state: 'running', stage: 'generate' })));
    expect(transitionKey(detail({ state: 'failed', outcome: 'timeout' }))).not.toBe(
      transitionKey(detail({ state: 'failed', outcome: 'error' })),
    );
  });
});

function detail(input: {
  state: GenerationDetailDto['state'];
  stage?: GenerationDetailDto['progress']['stage'];
  outcome?: GenerationDetailDto['outcome_code'];
}): GenerationDetailDto {
  return {
    generation_id: 'g1',
    version: 1,
    action: 'checklist',
    state: input.state,
    outcome_code: input.outcome ?? null,
    progress: { stage: input.stage ?? 'queued', eta_class: null },
    cache_hit: false,
    cost_micro: null,
    created_at: '2026-12-23T00:00:00Z',
    started_at: null,
    finished_at: null,
    ai_run_id: null,
    ai_settings_ref: {},
    role_profile_ref: {},
    prompt_version: 'p1',
    output_schema_version: '1',
    model: 'm1',
    model_tier: 'small',
    input_hash: 'h1',
    output_refs: [],
    accepted_refs: [],
  };
}
