// The mail request form: one confirmation for every address, and each refusal.

import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { vi } from 'vitest';

import { MailSignInDataService } from '../../../core/data/mail-sign-in-data.service';
import { apiFailure } from '../link-page.test-support';
import { MailLinkFormComponent } from './mail-link-form.component';

const ADDRESS = 'sam@example.test';

class MailFormHarness extends ComponentHarness {
  static hostSelector = 'app-mail-link-form';
  readonly input = this.locatorForOptional('input[type="email"]');
  readonly submit = this.locatorForOptional('button.mail-submit');
  readonly back = this.locatorForOptional('button.mail-back');
  readonly retry = this.locatorForOptional('app-retry-after button');
  readonly heading = this.locatorFor('h2');
  private readonly liveRegion = this.locatorFor('app-live-status');

  async announced(): Promise<string> {
    return (await this.liveRegion()).text();
  }

  async text(): Promise<string> {
    return (await this.host()).text();
  }

  async send(address: string): Promise<void> {
    const input = await this.input();
    await input!.setInputValue(address);
    await input!.dispatchEvent('input');
    await (await this.submit())!.click();
  }
}

describe('MailLinkFormComponent', () => {
  afterEach(() => vi.restoreAllMocks());

  async function open() {
    const requestLink = vi.fn<(email: string) => Promise<void>>().mockResolvedValue(undefined);
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        { provide: MailSignInDataService, useValue: { requestLink } },
      ],
    });
    const fixture = TestBed.createComponent(MailLinkFormComponent);
    const form = await TestbedHarnessEnvironment.harnessForFixture(fixture, MailFormHarness);
    const root = fixture.nativeElement as HTMLElement;
    return { fixture, form, root, requestLink };
  }

  async function answering(failure: unknown) {
    const page = await open();
    page.requestLink.mockRejectedValueOnce(failure);
    await page.form.send(ADDRESS);
    return page;
  }

  it('posts nothing until the form is submitted', async () => {
    const { form, requestLink } = await open();
    expect(await form.submit()).not.toBeNull();
    expect(await form.announced()).toBe('');
    expect(requestLink).not.toHaveBeenCalled();
  });

  it.each(['', '   ', 'sam', 'sam@', '@example.test'])(
    'keeps %j in the field with a correction and posts nothing',
    async (address) => {
      const { form, requestLink } = await open();
      await form.send(address);
      expect(requestLink).not.toHaveBeenCalled();
      expect(await (await form.input())!.getAttribute('aria-invalid')).toBe('true');
      expect(await (await form.input())!.isFocused()).toBe(true);
      expect(await form.text()).toContain('Enter a valid email address.');
    },
  );

  it('posts once for a double press and holds the field while sending', async () => {
    const { fixture, form, root, requestLink } = await open();
    requestLink.mockReturnValue(new Promise(() => undefined));
    await (await form.input())!.setInputValue(`  ${ADDRESS}  `);
    await (await form.input())!.dispatchEvent('input');
    const button = root.querySelector<HTMLButtonElement>('button.mail-submit');
    button?.click();
    button?.click();
    await fixture.whenStable();
    expect(requestLink.mock.calls).toEqual([[ADDRESS]]);
    expect(await (await form.submit())!.getProperty('disabled')).toBe(true);
    expect(await (await form.submit())!.getAttribute('aria-busy')).toBe('true');
    expect(await (await form.input())!.getProperty('readOnly')).toBe(true);
    expect(await form.announced()).toBe('Sending…');
  });

  it('confirms without echoing the address, then returns to an empty form', async () => {
    const { fixture, form, root } = await open();
    await form.send(ADDRESS);
    await fixture.whenStable();
    expect(await (await form.heading()).text()).toBe('Check your inbox');
    expect(await (await form.heading()).isFocused()).toBe(true);
    expect(await form.announced()).toBe('Check your inbox');
    expect(root.innerHTML).not.toContain(ADDRESS);

    await (await form.back())!.click();
    await fixture.whenStable();
    expect(await (await form.input())!.getProperty('value')).toBe('');
    expect(await (await form.input())!.isFocused()).toBe(true);
    expect(await (await form.input())!.getAttribute('aria-invalid')).toBeNull();
    expect(await form.text()).not.toContain('Enter a valid email address.');
  });

  it('shows the server refusal of an address until it is edited', async () => {
    const { form } = await answering(apiFailure('validation', { status: 422 }));
    expect(await (await form.input())!.getAttribute('aria-invalid')).toBe('true');
    await (await form.input())!.setInputValue('pat@example.test');
    await (await form.input())!.dispatchEvent('input');
    expect(await (await form.input())!.getAttribute('aria-invalid')).not.toBe('true');
  });

  it('waits out a 429 before the request can be repeated', async () => {
    const { fixture, form, requestLink } = await answering(
      apiFailure('rate_limited', { retryAfterSeconds: 30 }),
    );
    await fixture.whenStable();
    expect(await form.submit()).toBeNull();
    expect(await (await form.retry())!.getProperty('disabled')).toBe(true);
    expect(await form.announced()).toBe('Too many requests. Wait, then try again.');
    expect(requestLink).toHaveBeenCalledOnce();
  });

  it.each([
    { kind: 'rate_limited', announced: 'Too many requests' },
    { kind: 'unavailable', announced: 'Email links are not available' },
  ] as const)('repeats the request after $kind', async ({ kind, announced }) => {
    const { form, requestLink } = await answering(apiFailure(kind));
    expect(await form.announced()).toContain(announced);
    await (await form.retry())!.click();
    expect(requestLink.mock.calls).toEqual([[ADDRESS], [ADDRESS]]);
    expect(await (await form.heading()).text()).toBe('Check your inbox');
  });

  it('keeps the address after another failure and can send it again', async () => {
    const { fixture, form, requestLink } = await answering(
      apiFailure('unexpected', { status: 500 }),
    );
    await fixture.whenStable();
    expect(await form.announced()).toBe('The request did not go through. Try again.');
    expect(await (await form.input())!.getProperty('value')).toBe(ADDRESS);
    expect(await (await form.submit())!.isFocused()).toBe(true);
    await (await form.submit())!.click();
    expect(requestLink).toHaveBeenCalledTimes(2);
  });

  it('cannot be used while the browser is leaving for a provider', async () => {
    const { fixture, form, requestLink } = await open();
    fixture.componentRef.setInput('disabled', true);
    expect(await (await form.submit())!.getProperty('disabled')).toBe(true);
    expect(await (await form.input())!.getProperty('disabled')).toBe(true);
    expect(requestLink).not.toHaveBeenCalled();
  });
});
