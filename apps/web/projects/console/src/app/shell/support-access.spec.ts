import { provideLayoutTestStubs } from '@web/shared/testing/layout.testing';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { type ConsoleUnderTest, settle } from '../console.test-support';
import {
  ASSIGNMENT_URL,
  grant,
  inHours,
  openOrg,
  ORG,
  pick,
  screen,
} from '../plans/plans.test-support';

const topBar = () => document.querySelector('header')?.textContent?.replace(/\s+/g, ' ') ?? '';
const badge = () => document.querySelector('header [data-support-access]');
const BADGE = `Support access: organization …${ORG.slice(-12)} until `;

describe('the support-access badge in the top bar', () => {
  provideLayoutTestStubs();
  afterEach(() => {
    vi.useRealTimers();
  });

  it('shows only while one organization is chosen, and leaves with the screen', async () => {
    const app: ConsoleUnderTest = await screen();
    await settle(() => expect(topBar()).toContain('Operator'));
    expect(badge()).toBeNull();

    await openOrg(app);

    expect(topBar()).toContain(BADGE);
    expect(badge()?.textContent).toMatch(/\d{2}:\d{2}.* UTC$/);

    await app.router.navigateByUrl('/settings');

    await settle(() => expect(badge()).toBeNull());
  });

  it('goes when the server says the grant is gone', async () => {
    const app = await screen();
    await pick('assignment-org', ORG.slice(-12));
    await settle(() => expect(topBar()).toContain(BADGE));

    app.fail(await app.request('GET', ASSIGNMENT_URL), 403, 'no_support_grant');

    await settle(() => expect(badge()).toBeNull());
  });

  it('goes when the grant expires on screen', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const app = await screen({ grants: [grant(ORG, { expires_at: inHours(1 / 12) })] });
    await openOrg(app);
    expect(badge()).not.toBeNull();

    await vi.advanceTimersByTimeAsync(5 * 60_000);

    await settle(() => expect(badge()).toBeNull());
  });
});
