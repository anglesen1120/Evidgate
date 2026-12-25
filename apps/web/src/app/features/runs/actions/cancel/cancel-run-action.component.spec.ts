import { ComponentHarness, TestKey } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { computed, provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { RunStateDto } from '@evidgate/sdk';
import ready from '../../../../../../../../fixtures/web-api/run-detail/input.json';
import { ApiRequestError } from '../../../../core/http/api-error';
import { SessionStore } from '../../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../../shared/testing/layout.testing';
import { NarrowMutationPolicy } from '../../../../shared/ui/narrow/narrow-mutation-policy';
import { RunDataService } from '../../data/run-data.service';
import { RunDetailStore } from '../../detail/run-detail.store';
import { CancelRunActionComponent } from './cancel-run-action.component';
import { cancelReasonError } from './cancel-run-state';

class CancelActionHarness extends ComponentHarness {
  static hostSelector = 'app-cancel-run-action';
  private readonly trigger = this.locatorFor('[data-run-cancel-trigger]');
  readonly visibleTrigger = this.locatorForOptional('[data-run-cancel-trigger]');
  readonly reason = this.locatorFor('#run-cancel-disabled-reason');
  readonly status = this.locatorForOptional('[data-run-cancel-status]');
  async open(): Promise<void> {
    const trigger = await this.trigger();
    await trigger.focus();
    await trigger.click();
  }
  async disabled(): Promise<boolean> {
    return (await this.trigger()).getProperty<boolean>('disabled');
  }
  async reasonFocused(): Promise<boolean> {
    return (await this.reason()).isFocused();
  }
  async focused(): Promise<boolean> {
    return (await this.trigger()).isFocused();
  }
}
class CancelDialogHarness extends ComponentHarness {
  static hostSelector = '[data-run-cancel-dialog]';
  private readonly reason = this.locatorFor('#run-cancel-reason');
  private readonly confirm = this.locatorFor('[data-run-cancel-confirm]');
  private readonly keep = this.locatorFor('[data-run-cancel-keep]');
  readonly desktopNotice = this.locatorForOptional('app-desktop-required-notice [role="note"]');
  async confirmDisabled(): Promise<boolean> {
    return (await this.confirm()).getProperty<boolean>('disabled');
  }
  async draft(): Promise<string> {
    return (await this.reason()).getProperty<string>('value');
  }
  async escape(): Promise<void> {
    await (await this.reason()).sendKeys(TestKey.ESCAPE);
  }
  async escapeFromKeep(): Promise<void> {
    await (await this.keep()).sendKeys(TestKey.ESCAPE);
  }
  async focusReason(): Promise<void> {
    await (await this.reason()).focus();
  }
  async reasonFocused(): Promise<boolean> {
    return (await this.reason()).isFocused();
  }
  async fill(value: string): Promise<void> {
    const input = await this.reason();
    await input.setInputValue(value);
    await input.dispatchEvent('input');
  }
  async submit(): Promise<void> {
    // A real press focuses the button first; the harness click alone does not.
    const confirm = await this.confirm();
    await confirm.focus();
    await confirm.click();
  }
  async close(): Promise<void> {
    await (await this.keep()).click();
  }
  async initialFocus(): Promise<boolean> {
    return (await this.keep()).isFocused();
  }
  async text(): Promise<string> {
    return (await this.host()).text();
  }
}

describe('CancelRunActionComponent', () => {
  provideLayoutTestStubs();
  afterEach(() => TestBed.resetTestingModule());
  async function setup(permission = true, state: RunStateDto['state'] = 'collecting') {
    const run = signal<RunStateDto | null>({ ...ready.body, state } as RunStateDto);
    const canMutate = signal(true);
    const canMutateFor = (action?: string) => action === 'cancel-run' || canMutate();
    const allowed = signal(permission);
    const cancelRun = vi.fn<RunDataService['cancelRun']>().mockResolvedValue(undefined);
    const refreshRun = vi.fn().mockResolvedValue(undefined);
    TestBed.configureTestingModule({
      imports: [CancelRunActionComponent],
      providers: [
        provideZonelessChangeDetection(),
        {
          provide: RunDataService,
          useValue: { cancelRun, newIdempotencyKey: () => 'intent-dialog' },
        },
        { provide: RunDetailStore, useValue: { run, refreshRun } },
        {
          provide: SessionStore,
          useValue: {
            has: () => allowed(),
            currentOrg: () => ({ id: 'org-1' }),
            currentProject: () => ({ id: 'project-1' }),
          },
        },
        {
          provide: NarrowMutationPolicy,
          useValue: {
            canMutate,
            narrow: computed(() => !canMutate()),
            canMutateFor,
            allowsMutation: canMutateFor,
          },
        },
      ],
    });
    const fixture = TestBed.createComponent(CancelRunActionComponent);
    fixture.detectChanges();
    const loader = TestbedHarnessEnvironment.documentRootLoader(fixture);
    const action = await TestbedHarnessEnvironment.harnessForFixture(fixture, CancelActionHarness);
    return { fixture, loader, action, cancelRun, run, refreshRun, canMutate, allowed };
  }

  it('exposes a disabled-with-reason permission state and opens only the authorized positive control', async () => {
    const h = await setup(false);
    expect(await h.action.disabled()).toBe(true);
    expect(await (await h.action.reason()).text()).toContain('run:cancel');
    await h.action.open();
    expect(await h.loader.hasHarness(CancelDialogHarness)).toBe(false);
    expect(h.cancelRun).not.toHaveBeenCalled();
    h.allowed.set(true);
    expect(await h.action.disabled()).toBe(false);
    await h.action.open();
    expect(await h.loader.hasHarness(CancelDialogHarness)).toBe(true);
    expect(h.cancelRun).not.toHaveBeenCalled();
  });

  it.each(['complete', 'incomplete', 'canceled'] as const)(
    'does not open a cancellation dialog for %s',
    async (state) => {
      const h = await setup(true, state);
      expect(await h.action.visibleTrigger()).toBeNull();
      expect(await (await h.action.reason()).text()).toContain('This run is already terminal');
      expect(await h.loader.hasHarness(CancelDialogHarness)).toBe(false);
      expect(h.cancelRun).not.toHaveBeenCalled();
    },
  );

  it('initially focuses Keep run and returns focus without a request when dismissed', async () => {
    const h = await setup();
    await h.action.open();
    const dialog = await h.loader.getHarness(CancelDialogHarness);
    expect(await dialog.initialFocus()).toBe(true);
    await dialog.close();
    expect(h.cancelRun).not.toHaveBeenCalled();
    expect(await h.action.focused()).toBe(true);
  });

  it('dismisses when permission is revoked and moves focus to the reason of the disabled trigger', async () => {
    const h = await setup();
    await h.action.open();
    h.allowed.set(false);
    expect(await h.loader.hasHarness(CancelDialogHarness)).toBe(false);
    expect(await h.action.disabled()).toBe(true);
    expect(await h.action.reasonFocused()).toBe(true);
    expect(h.cancelRun).not.toHaveBeenCalled();
  });

  it('records an optional unchanged reason only after confirmation and announces recorded, not stopped', async () => {
    const h = await setup();
    await h.action.open();
    const dialog = await h.loader.getHarness(CancelDialogHarness);
    await dialog.fill('  New build available  ');
    expect(h.cancelRun).not.toHaveBeenCalled();
    await dialog.submit();
    expect(h.cancelRun.mock.calls[0]?.slice(0, 3)).toEqual([
      ready.body.run_id,
      '  New build available  ',
      'intent-dialog',
    ]);
    const status = await h.action.status();
    expect(await status?.text()).toContain('202 · Cancel request recorded');
    expect(await status?.text()).toContain('does not mean execution has stopped');
    expect(await h.action.focused()).toBe(true);
  });

  it('focuses the status on close when the first refresh has already removed the opener', async () => {
    const h = await setup();
    h.refreshRun.mockImplementationOnce(() => {
      h.run.update((run) => run && { ...run, state: 'canceled' });
      return Promise.resolve();
    });
    await h.action.open();
    await (await h.loader.getHarness(CancelDialogHarness)).submit();
    expect(await h.loader.hasHarness(CancelDialogHarness)).toBe(false);
    expect(await h.action.visibleTrigger()).toBeNull();
    expect(await (await h.action.status())?.isFocused()).toBe(true);
  });

  it('hands focus from the restored opener to the status when a later refresh removes it', async () => {
    const h = await setup();
    await h.action.open();
    await (await h.loader.getHarness(CancelDialogHarness)).submit();
    expect(await h.action.focused()).toBe(true);
    h.run.update((run) => run && { ...run, state: 'canceled' });
    expect(await h.action.visibleTrigger()).toBeNull();
    expect(await (await h.action.status())?.isFocused()).toBe(true);
  });

  it('leaves focus on another control when a later refresh removes the opener', async () => {
    const h = await setup();
    await h.action.open();
    await (await h.loader.getHarness(CancelDialogHarness)).submit();
    expect(await h.action.focused()).toBe(true);
    const other = document.createElement('button');
    document.body.append(other);
    try {
      other.focus();
      h.run.update((run) => run && { ...run, state: 'canceled' });
      expect(await h.action.visibleTrigger()).toBeNull();
      expect(document.activeElement).toBe(other);
    } finally {
      other.remove();
    }
  });

  it('keeps the entered reason and typed refusal visible without another POST', async () => {
    const h = await setup();
    h.cancelRun.mockRejectedValue(
      new ApiRequestError({
        kind: 'validation',
        status: 422,
        code: 'request_invalid',
        message: 'Reason refused.',
        requestId: 'cancel-refused',
        retryable: false,
        retryAfterSeconds: null,
        details: [{ path: '/reason', reason: 'invalid_value' }],
      }),
    );
    await h.action.open();
    const dialog = await h.loader.getHarness(CancelDialogHarness);
    await dialog.fill('Keep this draft');
    await dialog.submit();
    expect(await dialog.text()).toContain('request_invalid');
    expect(await dialog.text()).toContain('Reason refused.');
    expect(h.cancelRun).toHaveBeenCalledTimes(1);
  });

  const refusal = new ApiRequestError({
    kind: 'conflict',
    status: 409,
    code: 'run_terminal',
    message: 'Run already finished.',
    requestId: 'cancel-late',
    retryable: false,
    retryAfterSeconds: null,
    details: [],
  });

  it('moves focus to Close after a refusal disables the confirm button, so Escape still closes', async () => {
    const h = await setup();
    h.cancelRun.mockRejectedValue(refusal);
    await h.action.open();
    const dialog = await h.loader.getHarness(CancelDialogHarness);
    await dialog.submit();
    expect(await dialog.confirmDisabled()).toBe(true);
    expect(await dialog.initialFocus()).toBe(true);
    await dialog.escapeFromKeep();
    expect(await h.loader.hasHarness(CancelDialogHarness)).toBe(false);
  });

  it('leaves focus on the control the person moved to while the refusal was pending', async () => {
    const h = await setup();
    let refuse: (error: Error) => void = () => undefined;
    h.cancelRun.mockReturnValue(
      new Promise<void>((_, reject) => {
        refuse = reject;
      }),
    );
    await h.action.open();
    const dialog = await h.loader.getHarness(CancelDialogHarness);
    await dialog.submit();
    await dialog.focusReason();
    refuse(refusal);
    expect(await dialog.text()).toContain('run_terminal');
    expect(await dialog.reasonFocused()).toBe(true);
  });

  it('validates the reason and submits the retained draft after narrowing', async () => {
    const h = await setup();
    await h.action.open();
    const dialog = await h.loader.getHarness(CancelDialogHarness);
    await dialog.fill('   ');
    await dialog.submit();
    expect(await dialog.text()).toContain('A reason cannot contain only spaces.');
    expect(h.cancelRun).not.toHaveBeenCalled();
    await dialog.fill('Reason');
    h.canMutate.set(false);
    expect(await dialog.confirmDisabled()).toBe(false);
    expect(await dialog.desktopNotice()).toBeNull();
    expect(await dialog.draft()).toBe('Reason');
    await dialog.submit();
    expect(h.cancelRun).toHaveBeenCalledTimes(1);
  });

  it.each(['close', 'escape'] as const)(
    'keeps %s dismissal and focus return available after narrowing an open dialog',
    async (dismiss) => {
      const h = await setup();
      await h.action.open();
      const dialog = await h.loader.getHarness(CancelDialogHarness);
      await dialog.fill('Retain the draft while inspecting');
      h.canMutate.set(false);
      expect(await dialog.draft()).toBe('Retain the draft while inspecting');
      expect(await dialog.desktopNotice()).toBeNull();
      await dialog[dismiss]();
      expect(await h.loader.hasHarness(CancelDialogHarness)).toBe(false);
      expect(await h.action.focused()).toBe(true);
      expect(h.cancelRun).not.toHaveBeenCalled();
    },
  );
});

describe('cancel reason validation', () => {
  it('counts Unicode code points, accepts omitted/1,000 characters and refuses 1,001', () => {
    expect(cancelReasonError('')).toBeNull();
    expect(cancelReasonError('😀'.repeat(1000))).toBeNull();
    expect(cancelReasonError('😀'.repeat(1001))).toBe('too-long');
    expect(cancelReasonError(' \t\n')).toBe('blank');
  });
});
