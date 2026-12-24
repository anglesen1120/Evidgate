// What the plans screen says and where focus lands once a support grant ends or a read is asked for.

import { provideLayoutTestStubs } from '@web/shared/testing/layout.testing';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { type ConsoleUnderTest, must, page, settle } from '../console.test-support';
import {
  assignment,
  ASSIGNMENT_ETAG,
  ASSIGNMENT_URL,
  byId,
  grant,
  inHours,
  keyOf,
  openOrg,
  ORG,
  pick,
  screen,
  send,
  sendUnanswered,
  text,
} from './plans.test-support';

const tenantsLink = () =>
  must(
    [...document.querySelectorAll('a')].find(
      (link) => link.textContent?.trim() === 'Open Tenants and support',
    ),
    'the Tenants and support link',
  ).getAttribute('href');

/** Presses the button as the keyboard would, with focus on it. */
function press(name: string): void {
  const button = page.button(name);
  button.focus();
  button.click();
}

async function answerRead(app: ConsoleUnderTest): Promise<void> {
  (await app.request('GET', ASSIGNMENT_URL)).flush(assignment(), {
    headers: { ETag: ASSIGNMENT_ETAG },
  });
  await settle(() => byId('assignment-review'));
}

describe('asking for a support grant from the plans screen', () => {
  provideLayoutTestStubs();

  it('links to Tenants and support, and still checks again, without a grant', async () => {
    await screen({ grants: [] });

    await settle(() => expect(tenantsLink()).toBe('/tenants'));
    expect(page.button('Check again')).toBeTruthy();
    expect(text()).toContain('Request a grant in Tenants and support');
    expect(text()).not.toContain('operator API');
  });

  it.each(['no_support_grant', 'forbidden'])(
    'links to the chosen organization when its read is refused %s',
    async (code) => {
      const app = await screen();
      await pick('assignment-org', ORG.slice(-12));

      app.fail(await app.request('GET', ASSIGNMENT_URL), 403, code);

      await settle(() => expect(tenantsLink()).toBe(`/tenants/${ORG}`));
    },
  );
});

describe('a change left unanswered when the support grant ends', () => {
  provideLayoutTestStubs();
  afterEach(() => {
    vi.useRealTimers();
  });

  const unknown = () => {
    expect(text()).toContain('The assignment was not confirmed');
    expect(text()).toContain(
      `Organization ${ORG} may or may not have been assigned example-starter · revision 2.`,
    );
    expect(text()).not.toContain('The plan was not assigned');
  };

  it('stays unknown when the resend is refused for the grant', async () => {
    const app = await screen();
    await openOrg(app);
    await sendUnanswered(app);

    app.fail(await send(app), 403, 'no_support_grant');

    await settle(() => expect(text()).toContain('The support grant ended'));
    await settle(unknown);
  });

  it('keeps the request key of a resend refused for an old sign-in', async () => {
    const app = await screen();
    await openOrg(app);
    const first = await sendUnanswered(app);
    app.fail(await send(app), 403, 'sign_in_required');
    await settle(() => expect(text()).toContain('Sign in again to continue'));
    page.button('Cancel').click();
    await settle(() => expect(text()).not.toContain('Sign in again to continue'));

    expect(keyOf(await send(app))).toBe(keyOf(first));
  });

  it('is still said when the grant expires with nothing in flight', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const app = await screen({ grants: [grant(ORG, { expires_at: inHours(1 / 12) })] });
    await openOrg(app);
    await sendUnanswered(app);

    await vi.advanceTimersByTimeAsync(5 * 60_000);

    await settle(() => expect(text()).toContain('The support grant ended'));
    unknown();
  });

  it('is still said when reading the assignment finds the grant gone', async () => {
    const app = await screen();
    await openOrg(app);
    await sendUnanswered(app);

    press('Read the assignment');
    app.fail(await app.request('GET', ASSIGNMENT_URL), 403, 'no_support_grant');

    await settle(() => expect(text()).toContain('The support grant ended'));
    unknown();
  });
});

describe('focus after "Read the assignment"', () => {
  provideLayoutTestStubs();

  const onTitle = () => expect(document.activeElement).toBe(byId('assignment-title'));

  it('lands on the card title when an unanswered change is read back', async () => {
    const app = await screen();
    await openOrg(app);
    await sendUnanswered(app);

    press('Read the assignment');
    await answerRead(app);

    await settle(onTitle);
  });

  it('lands on the card title after the read a sign-in had held back', async () => {
    const app = await screen();
    await pick('assignment-org', ORG.slice(-12));
    app.fail(await app.request('GET', ASSIGNMENT_URL), 403, 'sign_in_required');
    await settle(() => expect(text()).toContain('Sign in again to continue'));
    page.button('Cancel').click();
    await settle(() => expect(document.activeElement).toBe(byId('assignment-read')));

    press('Read the assignment');
    await answerRead(app);

    await settle(onTitle);
  });

  it('lands on the failure when the read fails, and on the title after trying again', async () => {
    const app = await screen();
    await openOrg(app);
    await sendUnanswered(app);

    press('Read the assignment');
    app.fail(await app.request('GET', ASSIGNMENT_URL), 500, 'internal_error');

    await settle(() =>
      expect(document.activeElement?.textContent?.trim()).toBe('This screen could not be loaded'),
    );
    press('Try again');
    await answerRead(app);
    await settle(onTitle);
  });
});
