// Where the wizard leads out of itself, what it writes into its address, and what a failed load
// says while its retry has to wait.

import { mountShell, type MountedShell } from './onboarding-shell.spec-support';

function href({ root }: MountedShell, testid: string): string | null {
  return root.querySelector(`[data-testid="${testid}"]`)?.getAttribute('href') ?? null;
}

const BASE = '/orgs/org-1/projects/project-1';

describe('OnboardingShellComponent links out', () => {
  it('offers the overview while setup is unfinished', async () => {
    const shell = await mountShell();

    expect(href(shell, 'onboarding-project-overview')).toBe(`${BASE}/overview`);
    expect(href(shell, 'onboarding-open-runs')).toBeNull();
  });

  it('offers the project and only the open destinations once setup is finished', async () => {
    const shell = await mountShell({ entryActive: (id) => id !== 'catalog' });
    shell.store.viewStep.set(5);
    shell.store.currentStep.set('enabled');
    await shell.fixture.whenStable();

    expect(href(shell, 'onboarding-complete')).toBe(`${BASE}/overview`);
    expect(href(shell, 'onboarding-open-runs')).toBe(`${BASE}/runs`);
    expect(href(shell, 'onboarding-open-catalog')).toBeNull();
    expect(href(shell, 'onboarding-project-overview')).toBeNull();
  });

  it('offers no way out before a project exists', async () => {
    const shell = await mountShell();
    shell.store.project.set(null);
    await shell.fixture.whenStable();

    expect(href(shell, 'onboarding-project-overview')).toBeNull();
  });
});

describe('OnboardingShellComponent address', () => {
  it('names the viewed step only while it differs from the derived one', async () => {
    const shell = await mountShell();
    expect(window.location.search).toBe('?step=1');

    shell.store.viewStep.set(2);
    await shell.fixture.whenStable();

    expect(window.location.search).toBe('');
  });
});

describe('OnboardingShellComponent failed load', () => {
  const failure = {
    kind: 'rate_limited',
    status: 429,
    code: 'rate_limited',
    message: 'Too many requests',
    requestId: 'req-load-1',
    retryable: true,
    details: [],
    retryAfterSeconds: null,
  } as const;

  it.each([
    [30, true],
    [null, false],
  ])('with Retry-After %s shows the request id and holds the retry: %s', async (seconds, held) => {
    const shell = await mountShell();
    shell.store.error.set({ ...failure, retryAfterSeconds: seconds });
    shell.store.failure.set('unavailable');
    shell.store.status.set('error');
    await shell.fixture.whenStable();

    expect(shell.root.textContent).toContain('req-load-1');
    const retries = shell.root.querySelectorAll<HTMLButtonElement>(
      '[data-testid="onboarding-retry"]',
    );
    expect(retries).toHaveLength(1);
    expect(retries[0]?.disabled).toBe(held);
    const wait = shell.root.querySelector('#onboarding-retry-wait');
    expect(wait?.textContent?.includes('30') ?? false).toBe(held);
    expect(retries[0]?.getAttribute('aria-describedby')).toBe(
      held ? 'onboarding-retry-wait' : null,
    );
  });
});
