// Fakes and a harness for the two mailed-link pages. The arrival store is the real one, filled from
// the real address bar, so a second link reaches the page the way it does in a browser.

import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection, signal, type Type } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { vi } from 'vitest';

import { IdentityDataService } from '../../core/data/identity-data.service';
import { MailSignInDataService } from '../../core/data/mail-sign-in-data.service';
import { ApiRequestError, type ApiError } from '../../core/http/api-error';
import { SessionStore } from '../../core/session/session.store';
import { LOCATION_REPLACE } from './auth-flow';
import { LINK_SECRETS, LinkSecretStore } from './link-secret';

export const SIGNED_IN_EMAIL = 'sam@example.test';

/** A synthetic link token, assembled so no scanner reads a literal secret. */
export function linkToken(name: string): string {
  return ['spec', 'link', name].join('-');
}

export function apiFailure(kind: ApiError['kind'], extra: Partial<ApiError> = {}): ApiRequestError {
  return new ApiRequestError({
    kind,
    status: 0,
    code: kind,
    message: 'synthetic failure',
    requestId: null,
    retryable: kind === 'rate_limited' || kind === 'unavailable',
    details: [],
    retryAfterSeconds: null,
    ...extra,
  });
}

export class LinkPageHarness extends ComponentHarness {
  static hostSelector = 'app-link-page-frame';

  private readonly headingElement = this.locatorFor('h1');
  private readonly liveRegion = this.locatorFor('app-live-status');
  readonly submit = this.locatorForOptional('button.submit');
  readonly continueButton = this.locatorForOptional('button.continue');
  readonly signOut = this.locatorForOptional('button.sign-out');
  readonly newLink = this.locatorForOptional('a.new-link');
  readonly toSignIn = this.locatorForOptional('a.to-sign-in');
  readonly retryPanel = this.locatorForOptional('app-retry-after');
  readonly retry = this.locatorForOptional('app-retry-after button');
  readonly locale = this.locatorForOptional('.locale-toggle');

  async heading(): Promise<string> {
    return (await this.headingElement()).text();
  }

  async headingFocused(): Promise<boolean> {
    return (await this.headingElement()).isFocused();
  }

  async announced(): Promise<string> {
    return (await this.liveRegion()).text();
  }

  async text(): Promise<string> {
    return (await this.host()).text();
  }

  async press(): Promise<void> {
    const button = await this.submit();
    if (button === null) throw new Error('the page offers no submit button');
    await button.click();
  }
}

export type CheckedSession = 'anonymous' | 'authenticated' | 'unavailable';

export interface LinkPageOptions {
  /** The address the page is opened on, fragment included. */
  readonly url: string;
  readonly session?: CheckedSession;
  readonly base?: string;
}

/** Undo the address changes of a spec; call from `afterEach`. */
export function restoreAddress(): void {
  window.history.replaceState(null, '', '/');
}

function linkPageFakes(initial: CheckedSession) {
  let checked = initial;
  const sessionState = signal<CheckedSession | 'unknown'>('unknown');
  const read = (): Promise<void> => {
    sessionState.set(checked);
    return Promise.resolve();
  };
  return {
    /** What the next session read answers. */
    becomes: (next: CheckedSession): void => void (checked = next),
    session: { sessionState, bootstrap: vi.fn(read), reload: vi.fn(read), reauth: vi.fn() },
    mail: {
      verifyLink: vi.fn<(token: string) => Promise<void>>().mockResolvedValue(undefined),
      stageInvite: vi.fn<(token: string) => Promise<void>>().mockResolvedValue(undefined),
      endServerSession: vi.fn<() => Promise<void>>().mockResolvedValue(undefined),
    },
    identity: { getMyProfile: vi.fn().mockResolvedValue({ email: SIGNED_IN_EMAIL }) },
    replace: vi.fn<(url: string) => void>(),
  };
}

export async function openLinkPage<Page>(page: Type<Page>, options: LinkPageOptions) {
  vi.spyOn(document, 'baseURI', 'get').mockReturnValue(options.base ?? 'https://evidgate.test/en/');
  const store = new LinkSecretStore();
  const arrive = (url: string): void => {
    window.history.replaceState(null, '', url);
    store.capture(window);
  };
  arrive(options.url);
  const fakes = linkPageFakes(options.session ?? 'anonymous');

  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      provideRouter([]),
      { provide: LINK_SECRETS, useValue: store },
      { provide: SessionStore, useValue: fakes.session },
      { provide: IdentityDataService, useValue: fakes.identity },
      { provide: MailSignInDataService, useValue: fakes.mail },
      { provide: LOCATION_REPLACE, useValue: fakes.replace },
    ],
  });
  const router = TestBed.inject(Router);
  const navigate = vi.spyOn(router, 'navigate').mockResolvedValue(true);
  const navigateByUrl = vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);
  const fixture = TestBed.createComponent(page);
  const view = await TestbedHarnessEnvironment.harnessForFixture(fixture, LinkPageHarness);
  const root = fixture.nativeElement as HTMLElement;
  return { ...fakes, fixture, view, root, arrive, navigate, navigateByUrl };
}
