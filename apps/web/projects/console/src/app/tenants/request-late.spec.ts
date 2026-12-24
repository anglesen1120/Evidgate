// What the form does with an answer that is late, or that does not say whether it filed.

import { provideLayoutTestStubs } from '@web/shared/testing/layout.testing';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { page, settle } from '../console.test-support';
import { inHours, keyOf, text } from '../plans/plans.test-support';
import {
  accessGrant,
  arrive,
  fill,
  filed,
  focused,
  ORG_A,
  ORG_B,
  organization,
  posted,
  send,
  serveMine,
  usageBody,
  usageUrl,
  value,
  waiting,
} from './tenants.test-support';

const listed = (): number => document.querySelectorAll('ops-tenant-requests li').length;

describe('an answer that arrives after the form started over', () => {
  provideLayoutTestStubs();
  afterEach(() => {
    vi.useRealTimers();
  });

  it.each([201, 500])(
    'keeps %i to my requests once another organization is open',
    async (status) => {
      const app = await arrive({ url: `/tenants/${ORG_A}` });
      await fill(app);
      send();
      const request = await posted(app);
      await app.router.navigateByUrl(`/tenants/${ORG_B}`);
      await serveMine(app, []);
      await settle(() => expect(value('tenants-request-org')).toBe(ORG_B));

      if (status === 201) request.flush(filed());
      else app.fail(request, status, 'internal_error');
      await serveMine(app, [waiting()]);

      await settle(() => expect(listed()).toBe(1));
      expect(text()).not.toContain('Request filed');
      expect(text()).not.toContain('The request was not confirmed');
      expect(value('tenants-request-org')).toBe(ORG_B);
      expect(value('tenants-request-reason')).toBe('');
    },
  );

  it('announces a request answered after the grant on screen ended', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const ending = accessGrant(1, ORG_A, ['usage:read'], { expires_at: inHours(0.01) });
    const app = await arrive({ url: `/tenants/${ORG_A}`, grants: [ending] });
    (await app.request('GET', usageUrl(ORG_A))).flush(usageBody());
    await fill(app);
    send();
    const request = await posted(app);

    await vi.advanceTimersByTimeAsync(40_000);
    await settle(() => expect(organization()).toContain('The support grant ended'));
    expect(value('tenants-request-reason')).toBe('');

    request.flush(filed());
    await serveMine(app, [waiting()]);

    await settle(() => expect(organization()).toContain('Waiting for the administrator'));
    expect(focused()).toBe('Request filed');
    // The form that started over is not touched.
    expect(value('tenants-request-reason')).toBe('');
  });

  it.each([
    [403, 'csrf_failed'],
    [403, 'forbidden'],
    [429, 'rate_limited'],
  ])(
    'keeps the key when a resend is refused %i %s before it is looked up',
    async (status, code) => {
      const app = await arrive();
      await fill(app);
      send();
      const first = await posted(app);
      app.fail(first, 500, 'internal_error');
      await serveMine(app, []);
      await settle(() => expect(text()).toContain('without changing it'));

      send();
      const second = await posted(app);
      app.fail(second, status, code);
      await serveMine(app, []);

      await settle(() => expect(text()).toContain('may or may not have been filed'));
      expect(text()).not.toContain('Nothing was filed');
      send();
      const third = await posted(app);
      expect([keyOf(second), keyOf(third)]).toEqual([keyOf(first), keyOf(first)]);
    },
  );

  it('takes a new key when the first send is refused before it is looked up', async () => {
    const app = await arrive();
    await fill(app);
    send();
    const first = await posted(app);
    app.fail(first, 403, 'csrf_failed');
    await serveMine(app, []);
    await settle(() => expect(text()).toContain('nothing was filed'));
    expect(page.link('Sign in again')).not.toBe('');

    send();
    expect(keyOf(await posted(app))).not.toBe(keyOf(first));
  });
});
