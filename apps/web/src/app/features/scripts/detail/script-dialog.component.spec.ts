import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { SCRIPT_ACTION_COPY, SCRIPT_DIALOG_COPY } from '../view/script-copy';
import { RETIRE_REASONS } from '../view/script-labels';
import {
  SCRIPT_URL,
  dialog,
  inDialog,
  mountScripts,
  refusal,
  scriptDetail,
  scriptsData,
  settle,
  sourceOf,
  type ScriptsData,
} from '../view/script-view.testing';

function sourceButton(): HTMLButtonElement | null {
  return inDialog<HTMLButtonElement>('[data-source-toggle]');
}

function actionButton(
  action: 'approve' | 'check' | 'activate' | 'retire',
): HTMLButtonElement | null {
  return inDialog<HTMLButtonElement>(`[data-action="${action}"]`);
}

describe('ScriptDialogComponent', () => {
  provideLayoutTestStubs();
  let data: ScriptsData;

  beforeEach(() => {
    data = scriptsData();
    data.list.mockResolvedValue({ items: [], next_cursor: null });
    data.read.mockResolvedValue({
      script: scriptDetail('s-1', { content_hash: 'sha256:stored-detail' }),
      etag: '"etag-7"',
    });
    data.content.mockResolvedValue(
      sourceOf('s-1', 'await page.getByRole("button").click();', '"etag-7"', 'sha256:shown-source'),
    );
  });

  function openAt(permissions: readonly string[], query = '?script=s-1'): Promise<void> {
    return mountScripts(data, permissions, `${SCRIPT_URL}${query}`).then(() => undefined);
  }

  async function showSource(router: Awaited<ReturnType<typeof mountScripts>>): Promise<void> {
    sourceButton()?.click();
    await settle(router);
    expect(inDialog('[data-source-text]')?.textContent).toContain('getByRole');
  }

  it('leaves no write control without script:generate even after the source is shown', async () => {
    const router = await mountScripts(data, ['authoring:read'], `${SCRIPT_URL}?script=s-1`);
    expect(dialog()).not.toBeNull();
    await showSource(router);
    for (const action of ['approve', 'check', 'activate', 'retire'] as const) {
      expect(actionButton(action), action).toBeNull();
    }
    expect(dialog()?.querySelector('[data-action]')).toBeNull();
    expect(inDialog('[data-script-close]')).not.toBeNull();
  });

  it('keeps approve disabled until the source is shown, then sends the shown hash and ETag', async () => {
    const router = await mountScripts(
      data,
      ['authoring:read', 'script:generate'],
      `${SCRIPT_URL}?script=s-1`,
    );
    const approve = actionButton('approve');
    expect(approve).not.toBeNull();
    expect(approve?.disabled).toBe(true);
    expect(inDialog('#script-approve-hint')?.textContent).toContain(SCRIPT_ACTION_COPY.needSource);
    approve?.click();
    await settle(router);
    expect(data.approve).not.toHaveBeenCalled();

    await showSource(router);
    expect(actionButton('approve')?.disabled).toBe(false);
    actionButton('approve')?.click();
    await settle(router);
    const confirm = inDialog('[data-script-confirm]');
    expect(confirm?.textContent).toContain(SCRIPT_ACTION_COPY.approveText);
    expect(data.approve).not.toHaveBeenCalled();

    inDialog<HTMLButtonElement>('[data-confirm-submit]')?.click();
    await settle(router);
    expect(data.approve).toHaveBeenCalledTimes(1);
    expect(data.approve).toHaveBeenCalledWith(
      'p-1',
      's-1',
      'sha256:shown-source',
      '"etag-7"',
      expect.anything(),
    );
  });

  it('warns that an unavailable lint was not run before an approval', async () => {
    data.read.mockResolvedValue({
      script: scriptDetail('s-1', { lint_state: 'unavailable' }),
      etag: '"etag-7"',
    });
    const router = await mountScripts(
      data,
      ['authoring:read', 'script:generate'],
      `${SCRIPT_URL}?script=s-1`,
    );
    await showSource(router);
    actionButton('approve')?.click();
    await settle(router);
    expect(inDialog('[data-approve-no-lint]')?.textContent).toContain(
      SCRIPT_ACTION_COPY.approveNoLint,
    );
  });

  it('offers check, activate and approve for a draft but not retire', async () => {
    await openAt(['authoring:read', 'script:generate']);
    expect(actionButton('check')).not.toBeNull();
    expect(actionButton('activate')).not.toBeNull();
    expect(actionButton('approve')).not.toBeNull();
    expect(actionButton('retire')).toBeNull();
  });

  it('offers retire only for a flaky script and needs a chosen reason', async () => {
    data.read.mockResolvedValue({
      script: scriptDetail('s-1', { state: 'flaky' }),
      etag: '"etag-7"',
    });
    const router = await mountScripts(
      data,
      ['authoring:read', 'script:generate'],
      `${SCRIPT_URL}?script=s-1`,
    );
    expect(actionButton('retire')).not.toBeNull();
    actionButton('retire')?.click();
    await settle(router);
    expect(inDialog('[data-script-confirm]')?.textContent).toContain(
      SCRIPT_ACTION_COPY.retireTitle,
    );
    expect(inDialog<HTMLButtonElement>('[data-confirm-submit]')?.disabled).toBe(true);

    inDialog<HTMLButtonElement>('#script-retire-reason')?.click();
    await settle(router);
    const options = [...document.querySelectorAll<HTMLElement>('[role="option"]')];
    const withdrawn = options.find((option) =>
      option.textContent?.includes(RETIRE_REASONS.withdrawn),
    );
    expect(withdrawn).not.toBeUndefined();
    withdrawn?.click();
    await settle(router);
    expect(inDialog<HTMLButtonElement>('[data-confirm-submit]')?.disabled).toBe(false);
    inDialog<HTMLButtonElement>('[data-confirm-submit]')?.click();
    await settle(router);
    expect(data.retire).toHaveBeenCalledTimes(1);
    expect(data.retire).toHaveBeenCalledWith('p-1', 's-1', 'withdrawn', expect.anything());
  });

  it('offers no write on a retired script', async () => {
    data.read.mockResolvedValue({
      script: scriptDetail('s-1', { state: 'retired', revision: { state: 'approved' } }),
      etag: '"etag-7"',
    });
    await openAt(['authoring:read', 'script:generate']);
    expect(dialog()?.querySelector('[data-action]')).toBeNull();
    expect(inDialog('[data-script-close]')).not.toBeNull();
  });

  it('shows why the source cannot be read and retries it', async () => {
    data.content.mockRejectedValueOnce(
      refusal('unavailable', 503, { requestId: 'req-src', retryAfterSeconds: 0 }),
    );
    const router = await mountScripts(
      data,
      ['authoring:read', 'script:generate'],
      `${SCRIPT_URL}?script=s-1`,
    );
    sourceButton()?.click();
    await settle(router);
    expect(inDialog('[data-source-error]')?.textContent).toContain(SCRIPT_DIALOG_COPY.sourceFailed);
    expect(inDialog('[data-source-error]')?.textContent).toContain('req-src');
    expect(actionButton('approve')?.disabled).toBe(true);
  });
});
