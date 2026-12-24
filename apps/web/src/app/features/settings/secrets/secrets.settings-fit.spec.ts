// Each test fails without the behaviour it names: the View footer actions, the lifecycle panel,
// the "Showing n of m" line, the reason beside a Rotate that is paused, the request id on refusals
// and the consent reset.
import { InteractivityChecker } from '@angular/cdk/a11y';
import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import type { IngestTokenView } from '@evidgate/sdk';
import type { ApiError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { RevealSlot } from '../../../shared/ui/reveal/one-time-reveal.slot';
import { ROTATION_CLOCK } from './rotation-reminder-chip.component';
import { SecretReferenceListComponent } from './secret-reference-list.component';
import { SECRETS_COPY } from './secrets.copy';
import { SecretsPage } from './secrets.page';
import { SecretsStore } from './secrets.store';
import {
  SECRET_DESKTOP_PROVIDER,
  base,
  consentToRotation,
  failure,
  FakeSecretsStore,
  renderSecretsPage,
  rotateButton,
} from './secrets-page.testing';

function reference(id: string, name: string, status: IngestTokenView['status']): IngestTokenView {
  return { ...base, id, name, prefix: `pre-${id}`, status, expires_at: null };
}

const squash = (text: string | null | undefined): string =>
  (text ?? '').replace(/\s+/g, ' ').trim();

describe('Secret reference list against mockup 29', () => {
  provideLayoutTestStubs();
  let fixture: ComponentFixture<SecretReferenceListComponent>;

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [SecretReferenceListComponent],
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([]),
        { provide: ROTATION_CLOCK, useValue: () => new Date('2026-11-01T00:00:00Z') },
        SECRET_DESKTOP_PROVIDER,
      ],
    });
    vi.spyOn(TestBed.inject(InteractivityChecker), 'isVisible').mockReturnValue(true);
    fixture = TestBed.createComponent(SecretReferenceListComponent);
  });

  afterEach(() => {
    fixture?.destroy();
    TestBed.resetTestingModule();
    vi.restoreAllMocks();
  });

  async function settle(): Promise<void> {
    fixture.detectChanges();
    await fixture.whenStable();
  }

  async function render(
    rows: readonly IngestTokenView[],
    inputs: { canWrite?: boolean; blocked?: boolean; auditOrgId?: string | null } = {},
  ): Promise<HTMLElement> {
    fixture.componentRef.setInput('rows', rows);
    fixture.componentRef.setInput('canWrite', inputs.canWrite ?? false);
    fixture.componentRef.setInput('blocked', inputs.blocked ?? false);
    fixture.componentRef.setInput('auditOrgId', inputs.auditOrgId ?? null);
    fixture.componentRef.setInput('scope', 'project-1');
    await settle();
    return fixture.nativeElement as HTMLElement;
  }

  async function openView(root: HTMLElement, id: string): Promise<HTMLElement> {
    root
      .querySelector<HTMLButtonElement>(`[data-view-record="secret"][data-record-id="${id}"]`)
      ?.click();
    await settle();
    await vi.waitFor(() => expect(document.querySelector('[role="dialog"]')).not.toBeNull());
    return document.querySelector<HTMLElement>('[role="dialog"]') as HTMLElement;
  }

  it('gives a writer with audit:read Rotate, Copy prefix and Audit events in the View footer, and each one works', async () => {
    const row = reference('s-1', 'Onboarding token', 'active');
    const root = await render([row], { canWrite: true, auditOrgId: 'org-1' });
    const rotated = vi.fn<(event: { reference: IngestTokenView; opener: HTMLElement }) => void>();
    fixture.componentInstance.rotate.subscribe(rotated);
    const writeText = vi.fn(() => Promise.resolve());
    Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { writeText } });

    const dialog = await openView(root, 's-1');
    const footer = dialog.querySelector('footer') as HTMLElement;
    const audit = footer.querySelector<HTMLAnchorElement>('a[data-secret-audit]');
    expect(squash(audit?.textContent)).toBe(SECRETS_COPY.auditEvents);
    expect(audit?.getAttribute('href')).toBe('/orgs/org-1/settings/audit?object_type=ingest_token');
    const copyPrefix = footer.querySelector<HTMLButtonElement>(
      `button[aria-label="Copy ${SECRETS_COPY.prefix}"]`,
    );
    expect(copyPrefix).not.toBeNull();
    const rotate = footer.querySelector<HTMLButtonElement>('[data-secret-view-rotate]');
    expect(squash(rotate?.textContent)).toBe(SECRETS_COPY.rotate);
    expect(rotate?.disabled).toBe(false);

    copyPrefix?.click();
    await settle();
    expect(writeText).toHaveBeenCalledExactlyOnceWith('pre-s-1');

    rotate?.click();
    await settle();
    expect(rotated).toHaveBeenCalledTimes(1);
    expect(rotated.mock.calls[0]?.[0].reference.id).toBe('s-1');
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    Reflect.deleteProperty(navigator, 'clipboard');
  });

  it.each([
    ['a reader without write or audit:read', false, null, 'active', false, false],
    ['a writer without audit:read', true, null, 'active', true, false],
    ['an audit reader without write', false, 'org-1', 'active', false, true],
    ['a writer on a revoked reference', true, 'org-1', 'revoked', false, true],
  ] as const)(
    'gives %s only the footer actions it may use',
    async (_who, canWrite, auditOrgId, status, hasRotate, hasAudit) => {
      const root = await render([reference('s-1', 'Onboarding token', status)], {
        canWrite,
        auditOrgId,
      });
      const dialog = await openView(root, 's-1');
      expect(dialog.querySelector('[data-secret-view-rotate]') !== null).toBe(hasRotate);
      expect(dialog.querySelector('[data-secret-audit]') !== null).toBe(hasAudit);
      // The prefix is metadata every reader already sees, so copying it needs no grant.
      expect(
        dialog.querySelector(`button[aria-label="Copy ${SECRETS_COPY.prefix}"]`),
      ).not.toBeNull();
    },
  );

  it('shows the three-step rotation lifecycle below the list, with rows and without', async () => {
    for (const rows of [[reference('s-1', 'Onboarding token', 'active')], []]) {
      const root = await render(rows);
      const panel = root.querySelector('[data-secrets-lifecycle]');
      expect(squash(panel?.querySelector('h3')?.textContent)).toBe(SECRETS_COPY.lifecycle);
      expect(
        Array.from(panel?.querySelectorAll('ol > li') ?? [], (li) => squash(li.textContent)),
      ).toEqual([
        SECRETS_COPY.lifecyclePrepare,
        SECRETS_COPY.lifecycleReplace,
        SECRETS_COPY.lifecycleCheck,
      ]);
    }
  });

  it('counts the matches on this page only while a search or status filter narrows the list', async () => {
    const root = await render([
      reference('s-1', 'Alpha token', 'active'),
      reference('s-2', 'Beta token', 'active'),
      reference('s-3', 'Gamma token', 'revoked'),
    ]);
    const count = () => root.querySelector('[data-secrets-match-count]');
    expect(count()).toBeNull();

    const search = root.querySelector<HTMLInputElement>(
      '#secret-reference-search',
    ) as HTMLInputElement;
    search.value = 'alp';
    search.dispatchEvent(new Event('input'));
    await settle();
    expect(squash(count()?.textContent)).toBe('Showing 1 of 3 on this page');

    search.value = 'no such reference';
    search.dispatchEvent(new Event('input'));
    await settle();
    expect(squash(count()?.textContent)).toBe('Showing 0 of 3 on this page');
    expect(root.querySelectorAll('[data-secret-reference]')).toHaveLength(0);

    const clear = Array.from(root.querySelectorAll<HTMLButtonElement>('td[colspan] button')).find(
      (button) => squash(button.textContent) === SECRETS_COPY.clear,
    );
    clear?.click();
    await settle();
    expect(count()).toBeNull();
    expect(root.querySelectorAll('[data-secret-reference]')).toHaveLength(3);

    const revoked = Array.from(
      root.querySelectorAll<HTMLButtonElement>('app-settings-filter-chips button'),
    ).find((button) => button.textContent?.includes('Revoked'));
    revoked?.click();
    await settle();
    expect(squash(count()?.textContent)).toBe('Showing 1 of 3 on this page');
  });

  it('says why Rotate is paused, beside the row and in the View dialog, and only where Rotate exists', async () => {
    const row = reference('s-1', 'Onboarding token', 'active');
    const root = await render([row], { canWrite: true, blocked: true });
    const wait = root.querySelector('#secret-rotate-wait');
    expect(squash(wait?.textContent)).toBe(SECRETS_COPY.rotateWait);
    const rotate = root.querySelector<HTMLButtonElement>('[data-rotate]');
    expect(rotate?.disabled).toBe(true);
    expect(rotate?.getAttribute('aria-describedby')).toBe('secret-rotate-wait');

    const dialog = await openView(root, 's-1');
    expect(squash(dialog.querySelector('#secret-view-wait')?.textContent)).toBe(
      SECRETS_COPY.rotateWait,
    );
    const viewRotate = dialog.querySelector<HTMLButtonElement>('[data-secret-view-rotate]');
    expect(viewRotate?.disabled).toBe(true);
    expect(viewRotate?.getAttribute('aria-describedby')).toBe('secret-view-wait');
  });

  it.each([
    ['nothing is paused', true, false],
    ['the user cannot rotate', false, true],
  ] as const)('shows no wait reason when %s', async (_why, canWrite, blocked) => {
    const root = await render([reference('s-1', 'Onboarding token', 'active')], {
      canWrite,
      blocked,
    });
    expect(root.querySelector('#secret-rotate-wait')).toBeNull();
    expect(
      root.querySelector('[data-rotate]')?.getAttribute('aria-describedby') ?? null,
    ).toBeNull();
    const dialog = await openView(root, 's-1');
    expect(dialog.querySelector('#secret-view-wait')).toBeNull();
    expect(
      dialog.querySelector('[data-secret-view-rotate]')?.hasAttribute('aria-describedby') ?? false,
    ).toBe(false);
  });
});

describe('Secrets page refusals and rotation consent against mockup 29', () => {
  let store: FakeSecretsStore;
  const canWrite = signal(true);

  beforeEach(() => {
    store = new FakeSecretsStore();
    canWrite.set(true);
    TestBed.configureTestingModule({
      providers: [
        SECRET_DESKTOP_PROVIDER,
        {
          provide: SessionStore,
          useValue: {
            projects: signal([{ id: 'p1', name: 'Storefront' }]),
            has: (code: string) => code === 'ingest_token:write' && canWrite(),
          },
        },
      ],
    });
    TestBed.overrideComponent(SecretsPage, {
      set: { providers: [{ provide: SecretsStore, useValue: store }, RevealSlot] },
    });
    vi.spyOn(TestBed.inject(InteractivityChecker), 'isVisible').mockReturnValue(true);
  });

  afterEach(() => {
    TestBed.resetTestingModule();
    vi.restoreAllMocks();
  });

  async function refuseRotation(error: ApiError) {
    store.rotate.mockImplementation(() => {
      store.rotateState.set({ phase: 'failed', tokenId: base.id, error });
      return Promise.resolve(null);
    });
    const page = await renderSecretsPage();
    rotateButton(page.root).click();
    await page.fixture.whenStable();
    await consentToRotation(page.fixture);
    document.querySelector<HTMLButtonElement>('[data-rotation-confirm-submit]')?.click();
    await page.fixture.whenStable();
    page.fixture.detectChanges();
    return page.root;
  }

  it.each([
    ['conflict', { ...failure }],
    ['unavailable', { ...failure, kind: 'unavailable' as const, status: 503, retryable: true }],
  ])('shows the request id of a %s rotation refusal once', async (_kind, error) => {
    const root = await refuseRotation(error);
    const shown = root.querySelectorAll('[data-request-id]');
    expect(shown).toHaveLength(1);
    expect(squash(shown[0]?.textContent)).toBe(`Request ID: ${failure.requestId}`);
    // Inside the alert, so it is announced with the refusal.
    expect(shown[0]?.closest('[role="alert"]')?.textContent).toContain(failure.code);
  });

  it('leaves the request id to the retry panel when a rotation is rate limited, so it is not shown twice', async () => {
    const root = await refuseRotation({
      ...failure,
      kind: 'rate_limited',
      status: 429,
      retryable: true,
      retryAfterSeconds: 30,
    });
    expect(root.querySelectorAll('[data-request-id]')).toHaveLength(0);
    const details = root.querySelectorAll('app-retry-after dl dd');
    expect(details[details.length - 1]?.textContent?.trim()).toBe(failure.requestId);
  });

  it('shows no request id line when the refusal carries none', async () => {
    const root = await refuseRotation({ ...failure, requestId: null });
    expect(root.querySelector('[role="alert"] code')?.textContent).toBe(failure.code);
    expect(root.querySelector('[data-request-id]')).toBeNull();
  });

  it.each([
    ['forbidden', 403],
    ['not_found', 404],
  ] as const)(
    'shows the request id of a refused %s list read inside the alert',
    async (kind, status) => {
      store.phase.set('error');
      store.rows.set([]);
      store.loadError.set({ ...failure, kind, status, message: 'Server read refusal verbatim.' });
      const { root } = await renderSecretsPage();
      const alert = Array.from(root.querySelectorAll('[role="alert"]')).find((element) =>
        element.textContent?.includes('Server read refusal verbatim.'),
      );
      expect(squash(alert?.querySelector('[data-request-id]')?.textContent)).toBe(
        `Request ID: ${failure.requestId}`,
      );
    },
  );

  it('pauses Rotate with the reason beside it while the server asks the page to wait', async () => {
    const { root, fixture } = await renderSecretsPage();
    store.rotateState.set({
      phase: 'failed',
      tokenId: base.id,
      error: {
        ...failure,
        kind: 'rate_limited',
        status: 429,
        retryable: true,
        retryAfterSeconds: 30,
      },
    });
    fixture.detectChanges();
    await fixture.whenStable();
    expect(squash(root.querySelector('#secret-rotate-wait')?.textContent)).toBe(
      SECRETS_COPY.rotateWait,
    );
    expect(rotateButton(root).disabled).toBe(true);
    expect(rotateButton(root).getAttribute('aria-describedby')).toBe('secret-rotate-wait');
  });

  it('asks for the downstream CI consent again every time the rotation dialog is reopened', async () => {
    const { root, fixture } = await renderSecretsPage();
    const checkbox = () =>
      document.querySelector<HTMLButtonElement>('[data-rotation-consent] button[role="checkbox"]');
    const submit = () =>
      document.querySelector<HTMLButtonElement>('[data-rotation-confirm-submit]');

    rotateButton(root).click();
    await fixture.whenStable();
    expect(checkbox()?.getAttribute('aria-checked')).toBe('false');
    await consentToRotation(fixture);
    expect(checkbox()?.getAttribute('aria-checked')).toBe('true');
    expect(submit()?.disabled).toBe(false);

    document.querySelector<HTMLButtonElement>('[data-rotation-cancel]')?.click();
    await fixture.whenStable();
    expect(document.querySelector('[role="alertdialog"]')).toBeNull();

    rotateButton(root).click();
    await fixture.whenStable();
    expect(checkbox()?.getAttribute('aria-checked')).toBe('false');
    expect(submit()?.disabled).toBe(true);
    expect(document.getElementById('rotation-consent-reason')).not.toBeNull();
    submit()?.click();
    await fixture.whenStable();
    expect(store.rotate).not.toHaveBeenCalled();
  });
});
