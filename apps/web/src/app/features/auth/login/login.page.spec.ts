import { ComponentHarness, manualChangeDetection } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { APP_BASE_HREF } from '@angular/common';
import { provideZonelessChangeDetection, signal, type WritableSignal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter, Router } from '@angular/router';
import { vi, type Mock } from 'vitest';

import { LoginProvidersDataService } from '../../../core/data/login-providers-data.service';
import { SessionStore } from '../../../core/session/session.store';
import { AuthFlow, LOCATION_NAVIGATE, type LoginProvider, type LoginReason } from '../auth-flow';
import { LoginPage } from './login.page';
import { LOGIN_EXTENSION_LOADER } from './login-extension';

class LoginPageHarness extends ComponentHarness {
  static hostSelector = 'app-login-page';
  readonly providers = this.locatorForAll('.login-providers button');
  readonly primaryProvider = this.locatorFor('.primary-provider');
  readonly notice = this.locatorFor('[role="status"]');
  readonly destructive = this.locatorForOptional('.spartan-alert-variant-destructive');
  readonly reserve = this.locatorForOptional('.login-provider-reserve');
}

/** A server with Google alone: the list most cases do not care about. */
const GOOGLE_ONLY = {
  provide: LoginProvidersDataService,
  useValue: { list: (): Promise<LoginProvider[]> => Promise.resolve(['google']) },
};

describe('LoginPage', () => {
  let fixture: ComponentFixture<LoginPage>;
  let root: HTMLElement;
  const navigate = vi.fn<(url: string) => void>();
  const router = { navigated: false };
  let flow: {
    returnUrl: WritableSignal<string>;
    reason: WritableSignal<LoginReason>;
    redirecting: WritableSignal<boolean>;
    start: Mock<(provider: LoginProvider) => void>;
  };

  const buttons = () =>
    Array.from(root.querySelectorAll<HTMLButtonElement>('.login-providers button'));
  const notice = () => root.querySelector<HTMLElement>('[role="status"]')!;
  const heading = () => root.querySelector<HTMLElement>('#login-heading')!;

  beforeEach(async () => {
    router.navigated = false;
    navigate.mockReset();
    vi.spyOn(document, 'baseURI', 'get').mockReturnValue('https://evidgate.test/en/');
    flow = {
      returnUrl: signal('/private-target?secret=never-render'),
      reason: signal<LoginReason>('none'),
      redirecting: signal(false),
      start: vi.fn<(provider: LoginProvider) => void>(),
    };
    // The page declares `providers: [AuthFlow]` (the real flow), which shadows a TestBed provider:
    // the fake is installed on the component itself so these cases stay about the template.
    TestBed.overrideComponent(LoginPage, {
      set: { providers: [{ provide: AuthFlow, useValue: flow }] },
    });
    await TestBed.configureTestingModule({
      imports: [LoginPage],
      providers: [
        provideZonelessChangeDetection(),
        { provide: LOGIN_EXTENSION_LOADER, useValue: () => Promise.resolve(null) },
        { provide: AuthFlow, useValue: flow },
        { provide: Router, useValue: router },
        { provide: LOCATION_NAVIGATE, useValue: navigate },
        GOOGLE_ONLY,
      ],
    }).compileComponents();
    fixture = TestBed.createComponent(LoginPage);
    fixture.detectChanges();
    root = fixture.nativeElement as HTMLElement;
  });

  afterEach(() => {
    document.documentElement.removeAttribute('data-theme');
    localStorage.removeItem('evidgate-theme');
    vi.restoreAllMocks();
  });

  it('groups identity, provider choices and private return context in a single card', () => {
    expect(heading().getAttribute('data-title-size')).toBe('page');
    expect(root.querySelector('#provider-heading')?.getAttribute('data-title-size')).toBe(
      'subsection',
    );
    const card = root.querySelector('main > article[data-slot="card"]');
    expect(root.querySelector('.login-topbar .login-brand')?.textContent).toContain('Evidgate');
    expect(card?.getAttribute('aria-labelledby')).toBe('login-heading');
    expect(card?.querySelector('.login-intro h1')).toBe(heading());
    expect(card?.querySelector('.login-providers .primary-provider')).toBe(buttons()[0]);
    expect(card?.querySelector('.login-destination')?.textContent).toContain(
      fixture.componentInstance.savedDestination,
    );
    expect(card?.querySelector('footer')?.textContent).toContain(
      fixture.componentInstance.credentialNote,
    );
    flow.returnUrl.set('/');
    fixture.detectChanges();
    expect(root.querySelector('.login-destination')?.textContent).toContain(
      fixture.componentInstance.defaultDestination,
    );
    expect(root.querySelector('.login-destination')?.textContent).not.toContain(
      fixture.componentInstance.savedDestination,
    );
  });

  it('changes theme through the shared service without starting authentication', () => {
    const theme = root.querySelector<HTMLButtonElement>('.theme-toggle');
    const before = theme?.getAttribute('aria-pressed');
    theme?.click();
    fixture.detectChanges();
    expect(theme?.getAttribute('aria-pressed')).not.toBe(before);
    expect(flow.start).not.toHaveBeenCalled();
  });

  it('switches localized bundles while preserving validated return context and notice', () => {
    flow.reason.set('expired');
    root.querySelector<HTMLButtonElement>('.locale-toggle')?.click();
    expect(navigate).toHaveBeenCalledOnce();
    const destination = new URL(navigate.mock.calls[0]?.[0] ?? '', document.baseURI);
    expect(destination.pathname).toBe('/vi/login');
    expect(destination.searchParams.get('returnUrl')).toBe(flow.returnUrl());
    expect(destination.searchParams.get('reason')).toBe('expired');
    expect(flow.start).not.toHaveBeenCalled();
    expect(root.innerHTML).not.toContain('never-render');
  });

  it('does not change locale while provider navigation is pending', () => {
    flow.redirecting.set(true);
    fixture.detectChanges();
    const locale = root.querySelector<HTMLButtonElement>('.locale-toggle');
    expect(locale?.disabled).toBe(true);
    locale?.click();
    expect(navigate).not.toHaveBeenCalled();
  });

  it('includes the visible language label in the accessible name', () => {
    const locale = root.querySelector<HTMLButtonElement>('.locale-toggle');
    const visibleLabel = locale?.textContent?.replace(/\s+/g, ' ').trim();
    expect(visibleLabel).toBe('EN / VI');
    expect(locale?.getAttribute('aria-label')).toMatch(/^EN \/ VI:/);
  });

  it.each(['/', '/garden/', '/preview/', '/enrichment/'])(
    'hides language switching for the unlocalized base %s',
    (path) => {
      vi.spyOn(document, 'baseURI', 'get').mockReturnValue(`https://evidgate.test${path}`);
      const unlocalized = TestBed.createComponent(LoginPage);
      unlocalized.detectChanges();
      expect((unlocalized.nativeElement as HTMLElement).querySelector('.locale-toggle')).toBeNull();
      unlocalized.componentInstance.switchLocale();
      expect(navigate).not.toHaveBeenCalled();
      unlocalized.destroy();
    },
  );

  it('preserves the deployment prefix when switching a localized bundle', () => {
    vi.spyOn(document, 'baseURI', 'get').mockReturnValue('https://evidgate.test/review/en/');
    const nested = TestBed.createComponent(LoginPage);
    nested.detectChanges();
    (nested.nativeElement as HTMLElement)
      .querySelector<HTMLButtonElement>('.locale-toggle')
      ?.click();
    expect(navigate).toHaveBeenCalledOnce();
    expect(new URL(navigate.mock.calls[0]?.[0] ?? '', document.baseURI).pathname).toBe(
      '/review/vi/login',
    );
    nested.destroy();
  });

  it('default: renders one named main, one h1 and provider-only sign-in', () => {
    expect(root.querySelectorAll('main')).toHaveLength(1);
    expect(root.querySelectorAll('h1')).toHaveLength(1);
    expect(root.querySelector('main')?.getAttribute('aria-labelledby')).toBe('login-heading');
    expect(root.querySelector('h1')?.textContent).toBe(fixture.componentInstance.heading);
    expect(buttons().map((button) => button.textContent?.trim())).toEqual([
      fixture.componentInstance.google,
    ]);
    expect(buttons().every((button) => button.type === 'button' && !button.disabled)).toBe(true);
    expect(root.querySelector('input, form, a')).toBeNull();
    expect(root.textContent).not.toMatch(/github/i);
    expect(root.textContent).not.toContain('private-target');
    expect(root.innerHTML).not.toContain('never-render');
    expect(notice().textContent?.trim()).toBe('');
    expect(flow.start).not.toHaveBeenCalled();
  });

  it('hover: does not start sign-in or alter the notice merely on pointer entry', () => {
    buttons()[0]?.dispatchEvent(new MouseEvent('mouseover', { bubbles: true }));
    expect(flow.start).not.toHaveBeenCalled();
    expect(notice().textContent?.trim()).toBe('');
  });

  it('focus-visible: keeps the native provider button focusable without signing in', () => {
    const google = buttons()[0]!;
    google.focus();
    expect(document.activeElement).toBe(google);
    expect(google.tabIndex).toBe(0);
    expect(root.querySelector('section')?.hasAttribute('tabindex')).toBe(false);
    expect(flow.start).not.toHaveBeenCalled();
  });

  it('entry (F-LOGIN-01): leaves the browser’s own focus start alone on a page load', () => {
    // Preferences precede provider actions; the heading remains outside sequential focus order.
    expect(document.activeElement).toBe(document.body);
    expect(heading().getAttribute('tabindex')).toBe('-1');
    expect(heading().tabIndex).toBe(-1);
    expect(heading().textContent?.trim()).toBe(fixture.componentInstance.heading);
  });

  it('entry (F-LOGIN-01): focuses the heading when the visit came from inside the app', async () => {
    // No shell renders around this page, so its own handoff is the only one a client-side entry
    // gets: the callback's failed/unavailable redirect and the store's expiry redirect land here.
    router.navigated = true;
    const revisit = TestBed.createComponent(LoginPage);
    revisit.detectChanges();
    await revisit.whenStable();

    const landed = (revisit.nativeElement as HTMLElement).querySelector('#login-heading')!;
    expect(document.activeElement).toBe(landed);
    expect(landed.getAttribute('tabindex')).toBe('-1');
    expect(landed.textContent?.trim()).toBe(fixture.componentInstance.heading);
  });

  it('redirecting (F-LOGIN-02): moves focus off the disabling provider onto the heading', async () => {
    const google = buttons()[0]!;
    google.focus();
    expect(document.activeElement).toBe(google);

    flow.redirecting.set(true);
    fixture.detectChanges();
    await fixture.whenStable();

    // The provider is unfocusable now, so leaving focus on the button would leave the page with
    // no focus and no ring at all while it is still on screen.
    expect(buttons().every((button) => button.disabled)).toBe(true);
    expect(document.activeElement).toBe(heading());
    expect(document.activeElement).not.toBe(google);
  });

  it('active: delegates the provider activation to AuthFlow and nothing else', async () => {
    const login = await TestbedHarnessEnvironment.harnessForFixture(fixture, LoginPageHarness);
    for (const provider of await login.providers()) await provider.click();
    expect(flow.start.mock.calls).toEqual([['google']]);
    expect(flow.reason()).toBe('none');
    expect(flow.returnUrl()).toBe('/private-target?secret=never-render');
    expect(notice().textContent?.trim()).toBe('');
  });

  it('disabled: blocks the provider button while the browser is redirecting', () => {
    flow.redirecting.set(true);
    fixture.detectChanges();
    for (const button of buttons()) {
      expect(button.disabled).toBe(true);
      button.click();
    }
    expect(flow.start).not.toHaveBeenCalled();
  });

  it('loading: announces redirection outside the busy controls and replaces a stale failure', () => {
    flow.reason.set('failed');
    fixture.detectChanges();
    const liveRegion = notice();
    flow.redirecting.set(true);
    fixture.detectChanges();
    expect(notice()).toBe(liveRegion);
    expect(notice().textContent?.trim()).toBe(fixture.componentInstance.redirecting);
    expect(notice().getAttribute('aria-live')).toBe('polite');
    expect(notice().getAttribute('aria-atomic')).toBe('true');
    const busy = root.querySelector('[aria-busy="true"]')!;
    expect(busy.contains(notice())).toBe(false);
    expect(notice().querySelector('.spartan-alert-variant-destructive')).toBeNull();
    expect(root.textContent).not.toContain(fixture.componentInstance.failed);
  });

  it('empty: has no artificial empty collection state and retains the sign-in choice', () => {
    expect(buttons()).toHaveLength(1);
    expect(root.querySelector('[class*="empty"], [role="progressbar"]')).toBeNull();
    expect(notice().textContent?.trim()).toBe('');
  });

  it.each(['failed', 'unavailable'] as const)(
    'error (%s): announces the problem and retries through the same provider button',
    (reason) => {
      flow.reason.set(reason);
      fixture.detectChanges();
      expect(notice().textContent?.trim()).toBe(fixture.componentInstance[reason]);
      expect(notice().querySelector('.spartan-alert-variant-destructive')).not.toBeNull();
      expect(notice().getAttribute('aria-live')).toBe('polite');
      expect(buttons().every((button) => !button.disabled)).toBe(true);
      buttons()[0]?.click();
      expect(flow.start.mock.calls).toEqual([['google']]);
    },
  );

  it('success: confirms tab-only sign-out without claiming the server session ended', () => {
    flow.reason.set('signed-out');
    fixture.detectChanges();
    const copy = fixture.componentInstance;
    expect(notice().textContent).toContain(copy.signedOut);
    expect(notice().textContent).toContain(copy.signedOutDetail);
    expect(notice().querySelector('[hlmAlert]')).not.toBeNull();
    expect(buttons().every((button) => !button.disabled)).toBe(true);
    expect(notice().textContent).not.toMatch(/session has ended|signed out everywhere/i);
  });

  it('expired: explains that reauthentication is needed and keeps the provider available', () => {
    flow.reason.set('expired');
    fixture.detectChanges();
    expect(notice().textContent?.trim()).toBe(fixture.componentInstance.expired);
    expect(notice().querySelector('.spartan-alert-variant-destructive')).toBeNull();
    expect(notice().getAttribute('aria-live')).toBe('polite');
    expect(buttons().every((button) => !button.disabled)).toBe(true);
  });

  it.each(['expired', 'signed-out', 'unavailable', 'failed'] as const)(
    'presents %s with a decorative icon and visible text inside one polite announcement',
    (reason) => {
      flow.reason.set(reason);
      fixture.detectChanges();
      expect(notice().querySelector('hlm-icon[aria-hidden="true"] svg')).not.toBeNull();
      expect(notice().textContent?.trim()).toBeTruthy();
      expect(notice().querySelector('[role="status"], [role="alert"]')).toBeNull();
    },
  );

  it('clears a previous notice and busy state when AuthFlow returns to idle', () => {
    flow.reason.set('unavailable');
    flow.redirecting.set(true);
    fixture.detectChanges();
    flow.reason.set('none');
    flow.redirecting.set(false);
    fixture.detectChanges();
    expect(notice().textContent?.trim()).toBe('');
    expect(root.querySelector('[aria-busy="true"]')).toBeNull();
    expect(buttons().every((button) => !button.disabled)).toBe(true);
  });
});

describe('LoginPage provider list', () => {
  const start = vi.fn<(provider: LoginProvider) => void>();

  async function mount(list: () => Promise<LoginProvider[]>, reason: LoginReason = 'none') {
    start.mockReset();
    const flow = {
      returnUrl: signal('/'),
      reason: signal(reason),
      redirecting: signal(false),
      start,
    };
    TestBed.overrideComponent(LoginPage, {
      set: { providers: [{ provide: AuthFlow, useValue: flow }] },
    });
    await TestBed.configureTestingModule({
      imports: [LoginPage],
      providers: [
        provideZonelessChangeDetection(),
        { provide: LOGIN_EXTENSION_LOADER, useValue: () => Promise.resolve(null) },
        { provide: Router, useValue: { navigated: false } },
        { provide: LOCATION_NAVIGATE, useValue: vi.fn() },
        { provide: LoginProvidersDataService, useValue: { list } },
      ],
    }).compileComponents();
    const fixture = TestBed.createComponent(LoginPage);
    fixture.detectChanges();
    const login = await TestbedHarnessEnvironment.harnessForFixture(fixture, LoginPageHarness);
    return { fixture, flow, login, copy: fixture.componentInstance };
  }

  const labels = async (login: LoginPageHarness) =>
    Promise.all((await login.providers()).map((provider) => provider.text()));

  // Manual change detection: a harness otherwise waits for the unanswered list to settle.
  it('offers Google before the list answers, with the second row held free', async () => {
    await manualChangeDetection(async () => {
      const { login, copy } = await mount(() => new Promise(() => undefined));
      expect(await labels(login)).toEqual([copy.google]);
      expect(await login.reserve()).not.toBeNull();
      expect(await (await login.notice()).text()).toBe('');
    });
  });

  it('adds Microsoft after the Google button, which keeps its focus', async () => {
    // The executor form: `Promise.withResolvers` is outside this project's ES2022 lib.
    let answer!: (providers: LoginProvider[]) => void;
    await manualChangeDetection(async () => {
      const page = await mount(() => new Promise((resolve) => (answer = resolve)));
      const host = page.fixture.nativeElement as HTMLElement;
      document.body.append(host);
      const google = await page.login.primaryProvider();
      await google.focus();

      answer(['google', 'entra']);
      await page.fixture.whenStable();

      expect(await labels(page.login)).toEqual([page.copy.google, page.copy.microsoft]);
      expect(await google.isFocused()).toBe(true);
      expect(await page.login.reserve()).toBeNull();
      host.remove();
    });
  });

  it('starts the Microsoft flow and disables both providers while leaving', async () => {
    const { fixture, flow, login } = await mount(() => Promise.resolve(['google', 'entra']));
    await (await login.providers())[1]!.click();
    expect(start.mock.calls).toEqual([['entra']]);

    flow.redirecting.set(true);
    fixture.detectChanges();
    for (const provider of await login.providers()) {
      expect(await provider.getProperty('disabled')).toBe(true);
    }
  });

  it('keeps Google alone, without an error, when the list cannot be read', async () => {
    const { login, copy } = await mount(() => Promise.reject(new Error('timeout')));
    expect(await labels(login)).toEqual([copy.google]);
    expect(await (await login.notice()).text()).toBe('');
  });

  it('hides Google when the server does not list it', async () => {
    const { login, copy } = await mount(() => Promise.resolve(['entra']));
    expect(await labels(login)).toEqual([copy.microsoft]);
    expect(await login.reserve()).toBeNull();
  });

  it.each(['none', 'failed', 'expired'] as const)(
    'reports sign-in unavailable for an empty list (reason: %s)',
    async (reason) => {
      const { login, copy } = await mount(() => Promise.resolve([]), reason);
      expect(await login.providers()).toEqual([]);
      expect(await (await login.notice()).text()).toBe(copy.noProvider);
      expect(await login.destructive()).not.toBeNull();
    },
  );
});

describe('Shell_ReturnTo_AllowListOnly', () => {
  it.each([
    { input: '/%2Fevil.example', expected: '/' },
    { input: '/orgs/o1/projects/p1/runs?x=1', expected: '/orgs/o1/projects/p1/runs?x=1' },
  ])('sends the validated target $expected in the callback', async ({ input, expected }) => {
    const navigate = vi.fn<(url: string) => void>();
    await TestBed.configureTestingModule({
      imports: [LoginPage],
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([]),
        { provide: APP_BASE_HREF, useValue: '/en/' },
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { queryParamMap: convertToParamMap({ returnUrl: input }) } },
        },
        { provide: SessionStore, useValue: { signedOut: signal(false), reauth: vi.fn() } },
        { provide: LOCATION_NAVIGATE, useValue: navigate },
        { provide: LOGIN_EXTENSION_LOADER, useValue: () => Promise.resolve(null) },
        GOOGLE_ONLY,
      ],
    }).compileComponents();
    const fixture = TestBed.createComponent(LoginPage);
    const login = await TestbedHarnessEnvironment.harnessForFixture(fixture, LoginPageHarness);
    await (await login.primaryProvider()).click();
    expect(navigate).toHaveBeenCalledOnce();
    const start = new URL(navigate.mock.calls[0]?.[0] ?? '', document.baseURI);
    expect(start.pathname).toBe('/v1/auth/oidc/google/start');
    expect(start.searchParams.get('returnUrl')).toBe(
      `/en/auth/callback?returnUrl=${encodeURIComponent(expected)}`,
    );
  });
});
