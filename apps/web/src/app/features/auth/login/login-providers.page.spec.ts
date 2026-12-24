import { ComponentHarness, manualChangeDetection } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import type { ListLoginProvidersResponse } from '@evidgate/sdk';
import { vi } from 'vitest';

import { LoginProvidersDataService } from '../../../core/data/login-providers-data.service';
import { MailSignInDataService } from '../../../core/data/mail-sign-in-data.service';
import { AuthFlow, LOCATION_NAVIGATE, type LoginProvider, type LoginReason } from '../auth-flow';
import { LoginPage } from './login.page';
import { LOGIN_EXTENSION_LOADER } from './login-extension';

class LoginPageHarness extends ComponentHarness {
  static hostSelector = 'app-login-page';
  readonly providers = this.locatorForAll('.login-providers button');
  readonly primaryProvider = this.locatorFor('.primary-provider');
  readonly notice = this.locatorFor('[role="status"]');
  readonly destructive = this.locatorForOptional('.spartan-alert-variant-destructive');
  readonly mailForm = this.locatorForOptional('app-mail-link-form');
}

const listed = (
  providers: LoginProvider[],
  magicLink = false,
): Promise<ListLoginProvidersResponse> => Promise.resolve({ providers, magic_link: magicLink });

describe('LoginPage provider list', () => {
  const start = vi.fn<(provider: LoginProvider) => void>();

  async function mount(
    list: () => Promise<ListLoginProvidersResponse>,
    reason: LoginReason = 'none',
  ) {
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
        { provide: MailSignInDataService, useValue: {} },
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
  it('offers Google and no mail form before the list answers', async () => {
    await manualChangeDetection(async () => {
      const { login, copy } = await mount(() => new Promise(() => undefined));
      expect(await labels(login)).toEqual([copy.google]);
      expect(await login.mailForm()).toBeNull();
      expect(await (await login.notice()).text()).toBe('');
    });
  });

  it('adds Microsoft after the Google button, which keeps its focus', async () => {
    // The executor form: `Promise.withResolvers` is outside this project's ES2022 lib.
    let answer!: (list: ListLoginProvidersResponse) => void;
    await manualChangeDetection(async () => {
      const page = await mount(() => new Promise((resolve) => (answer = resolve)));
      const host = page.fixture.nativeElement as HTMLElement;
      document.body.append(host);
      const google = await page.login.primaryProvider();
      await google.focus();

      answer({ providers: ['google', 'entra'], magic_link: false });
      await page.fixture.whenStable();

      expect(await labels(page.login)).toEqual([page.copy.google, page.copy.microsoft]);
      expect(await google.isFocused()).toBe(true);
      host.remove();
    });
  });

  it('starts the Microsoft flow and disables both providers while leaving', async () => {
    const { fixture, flow, login } = await mount(() => listed(['google', 'entra']));
    await (await login.providers())[1]!.click();
    expect(start.mock.calls).toEqual([['entra']]);

    flow.redirecting.set(true);
    fixture.detectChanges();
    for (const provider of await login.providers()) {
      expect(await provider.getProperty('disabled')).toBe(true);
    }
  });

  it('keeps Google alone, without an error or a mail form, when the list cannot be read', async () => {
    const { login, copy } = await mount(() => Promise.reject(new Error('timeout')));
    expect(await labels(login)).toEqual([copy.google]);
    expect(await (await login.notice()).text()).toBe('');
    expect(await login.mailForm()).toBeNull();
  });

  it('hides Google when the server does not list it', async () => {
    const { login, copy } = await mount(() => listed(['entra']));
    expect(await labels(login)).toEqual([copy.microsoft]);
  });

  it.each([
    { magicLink: true, shown: true },
    { magicLink: false, shown: false },
  ])('shows the mail form: $shown when magic_link is $magicLink', async ({ magicLink, shown }) => {
    const { login } = await mount(() => listed(['google'], magicLink));
    expect((await login.mailForm()) !== null).toBe(shown);
  });

  it('offers the mail form alone, without an unavailable notice, for an empty list', async () => {
    const { login } = await mount(() => listed([], true));
    expect(await login.mailForm()).not.toBeNull();
    expect(await (await login.notice()).text()).toBe('');
  });

  it('asks for the invited address and offers no mail form after an invite', async () => {
    const { login, copy } = await mount(() => listed(['google'], true), 'invite');
    expect(await (await login.notice()).text()).toContain(copy.invite);
    expect(await (await login.notice()).text()).toContain(copy.inviteDetail);
    expect(await login.destructive()).toBeNull();
    expect(await login.mailForm()).toBeNull();
    expect(await labels(login)).toEqual([copy.google]);
  });

  it.each(['none', 'failed', 'expired'] as const)(
    'reports sign-in unavailable for an empty list without mail (reason: %s)',
    async (reason) => {
      const { login, copy } = await mount(() => listed([]), reason);
      expect(await login.providers()).toEqual([]);
      expect(await (await login.notice()).text()).toBe(copy.noProvider);
      expect(await login.destructive()).not.toBeNull();
    },
  );
});
