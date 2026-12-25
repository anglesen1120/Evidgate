import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { SCRIPT_OUTCOME_COPY } from '../view/script-copy';
import {
  SCRIPT_ID,
  SCRIPT_URL,
  inDialog,
  mountScripts,
  refusal,
  scriptDetail,
  scriptsData,
  settle,
  sourceOf,
  transition,
  type ScriptsData,
} from '../view/script-view.testing';

const PERMISSIONS = ['authoring:read', 'script:generate'] as const;

describe('ScriptOutcomeComponent', () => {
  provideLayoutTestStubs();
  let data: ScriptsData;

  beforeEach(() => {
    data = scriptsData();
    data.list.mockResolvedValue({ items: [], next_cursor: null });
    data.read.mockResolvedValue({ script: scriptDetail(SCRIPT_ID), etag: '"7"' });
    data.content.mockResolvedValue(
      sourceOf(SCRIPT_ID, 'const shown = true;', '"7"', 'sha256:shown'),
    );
  });

  async function showSource(router: Awaited<ReturnType<typeof mountScripts>>): Promise<void> {
    inDialog<HTMLButtonElement>('[data-source-toggle]')?.click();
    await settle(router);
    expect(inDialog('[data-source-text]')).not.toBeNull();
  }

  async function approveFromShown(router: Awaited<ReturnType<typeof mountScripts>>): Promise<void> {
    await showSource(router);
    inDialog<HTMLButtonElement>('[data-action="approve"]')?.click();
    await settle(router);
    inDialog<HTMLButtonElement>('[data-confirm-submit]')?.click();
    await settle(router);
  }

  function outcomeText(): string {
    return inDialog('[data-outcome]')?.textContent ?? '';
  }

  function expectReadKept(): void {
    expect(inDialog('[data-script-facts]')).not.toBeNull();
    expect(inDialog('[data-source-text]')?.textContent).toContain('const shown = true;');
    expect(inDialog('[data-action="approve"]')).not.toBeNull();
  }

  it.each([
    ['script_retired', 'The script is retired.'],
    ['unbound_steps', 'A step has no locator.'],
    ['lint_failed', 'The locator lint rejected the script.'],
    ['case_not_approved', 'The manual case version is not approved.'],
  ])('shows the %s approval refusal and keeps the script and source', async (reason, sentence) => {
    data.approve.mockRejectedValueOnce(transition(reason, { requestId: `req-${reason}` }));
    const router = await mountScripts(data, PERMISSIONS, `${SCRIPT_URL}?script=${SCRIPT_ID}`);
    await approveFromShown(router);

    expect(inDialog('[data-outcome]')?.getAttribute('data-outcome')).toBe('refused');
    expect(outcomeText()).toContain(sentence);
    expect(outcomeText()).toContain(`req-${reason}`);
    expect(outcomeText()).toContain(SCRIPT_OUTCOME_COPY.refused);
    expect(data.approve).toHaveBeenCalledTimes(1);
    expectReadKept();
  });

  it('shows an idempotency conflict as its own refusal and keeps the read', async () => {
    data.approve.mockRejectedValueOnce(
      refusal('idempotency_conflict', 409, {
        code: 'idempotency_conflict',
        requestId: 'req-idem',
      }),
    );
    const router = await mountScripts(data, PERMISSIONS, `${SCRIPT_URL}?script=${SCRIPT_ID}`);
    await approveFromShown(router);

    expect(outcomeText()).toContain(SCRIPT_OUTCOME_COPY.conflictingKey);
    expect(outcomeText()).not.toContain('The script is retired.');
    expect(data.approve).toHaveBeenCalledTimes(1);
    expectReadKept();
  });

  it.each([
    ['approval_missing', 'There is no approved revision.'],
    ['unbound_steps', 'A step has no locator.'],
    ['no_counted_runs', 'No run is counted yet.'],
    ['green_runs_missing', 'Not enough green first-attempt runs on one build.'],
  ])('shows the activation refusal %s with its counts', async (reason, sentence) => {
    data.activate.mockRejectedValueOnce(
      refusal('conflict', 409, {
        code: 'stability_insufficient',
        details: [{ path: '/stability', reason, limit: 3, actual: 1 }],
      }),
    );
    const router = await mountScripts(data, PERMISSIONS, `${SCRIPT_URL}?script=${SCRIPT_ID}`);
    inDialog<HTMLButtonElement>('[data-action="activate"]')?.click();
    await settle(router);

    expect(inDialog('[data-outcome]')?.getAttribute('data-outcome')).toBe('refused');
    expect(outcomeText()).toContain(sentence);
    expect(outcomeText()).toContain('Needed: 3, found: 1.');
    expect(inDialog('[data-script-facts]')).not.toBeNull();
  });

  it('shows a 412 as stale and keeps the read without resending', async () => {
    data.approve.mockRejectedValueOnce(
      refusal('precondition_failed', 412, { code: 'precondition_failed', requestId: 'req-412' }),
    );
    const router = await mountScripts(data, PERMISSIONS, `${SCRIPT_URL}?script=${SCRIPT_ID}`);
    await approveFromShown(router);

    expect(inDialog('[data-outcome]')?.getAttribute('data-outcome')).toBe('stale');
    expect(outcomeText()).toContain(SCRIPT_OUTCOME_COPY.staleTitle);
    expect(outcomeText()).toContain('req-412');
    expect(data.approve).toHaveBeenCalledTimes(1);
    expectReadKept();
  });

  it('shows a 422 hash_mismatch as stale rather than a new try', async () => {
    data.approve.mockRejectedValueOnce(
      refusal('validation', 422, {
        code: 'hash_mismatch',
        details: [{ path: '/content_hash', reason: 'hash_mismatch' }],
      }),
    );
    const router = await mountScripts(data, PERMISSIONS, `${SCRIPT_URL}?script=${SCRIPT_ID}`);
    await approveFromShown(router);

    expect(inDialog('[data-outcome]')?.getAttribute('data-outcome')).toBe('stale');
    expect(outcomeText()).toContain(SCRIPT_OUTCOME_COPY.staleTitle);
    expect(data.approve).toHaveBeenCalledTimes(1);
    expectReadKept();
  });

  it.each([
    ['network', 0],
    ['timeout', 0],
  ] as const)(
    'shows a %s failure as an unknown outcome and keeps the read',
    async (kind, status) => {
      data.approve.mockRejectedValueOnce(
        refusal(kind, status, { requestId: 'req-net', retryable: true }),
      );
      const router = await mountScripts(data, PERMISSIONS, `${SCRIPT_URL}?script=${SCRIPT_ID}`);
      await approveFromShown(router);

      expect(inDialog('[data-outcome]')?.getAttribute('data-outcome')).toBe('unknown');
      expect(outcomeText()).toContain(SCRIPT_OUTCOME_COPY.unknownTitle);
      expect(outcomeText()).not.toContain(SCRIPT_OUTCOME_COPY.approved);
      expect(data.approve).toHaveBeenCalledTimes(1);
      expectReadKept();
    },
  );

  it('shows a successful approval and asks for no reload', async () => {
    data.approve.mockResolvedValueOnce({ state: 'draft', changed: true });
    const router = await mountScripts(data, PERMISSIONS, `${SCRIPT_URL}?script=${SCRIPT_ID}`);
    await approveFromShown(router);

    expect(inDialog('[data-outcome]')?.getAttribute('data-outcome')).toBe('done');
    expect(outcomeText()).toContain(SCRIPT_OUTCOME_COPY.approved);
    expect(outcomeText()).toContain(SCRIPT_OUTCOME_COPY.approvedText);
  });
});
