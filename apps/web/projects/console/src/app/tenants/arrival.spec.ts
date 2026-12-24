// Following the Plans screen's link to ask for the grant it lacks.

import { provideLayoutTestStubs } from '@web/shared/testing/layout.testing';
import { describe, expect, it } from 'vitest';

import { type ConsoleUnderTest, must, settle } from '../console.test-support';
import { ASSIGNMENT_URL, byId, ORG, pick, screen } from '../plans/plans.test-support';
import { DIRECTORY_URL, focused, ORG_A, row, serveMine } from './tenants.test-support';

const ticked = (): boolean[] =>
  [0, 1, 2].map((n) => byId(`tenants-scope-${n}`).getAttribute('aria-checked') === 'true');

const link = (name: string): HTMLAnchorElement =>
  must(
    [...document.querySelectorAll('a')].find((each) => each.textContent?.trim() === name),
    `link "${name}"`,
  );

async function follow(app: ConsoleUnderTest): Promise<void> {
  await settle(() => link('Open Tenants and support'));
  link('Open Tenants and support').click();
  (await app.request('GET', DIRECTORY_URL)).flush({ items: [row(ORG_A)], next_cursor: null });
  await serveMine(app, []);
}

describe('arriving from the Plans screen for a billing grant', () => {
  provideLayoutTestStubs();

  it('ticks billing:write, focuses the form, and keeps the scope on opening one', async () => {
    const app = await screen({ grants: [] });

    await follow(app);

    await settle(() => expect(focused()).toBe('Request support access'));
    expect(ticked()).toEqual([false, false, true]);
    expect(app.router.url).toBe('/tenants');

    await app.router.navigateByUrl(`/tenants/${ORG_A}`);
    await serveMine(app, []);
    await settle(() => expect(focused()).toBe('Organization …0000000000a1'));
    expect(ticked()).toEqual([false, false, true]);
  });

  it('focuses the organization whose grant is missing', async () => {
    const app = await screen();
    await pick('assignment-org', ORG.slice(-12));
    app.fail(await app.request('GET', ASSIGNMENT_URL), 403, 'no_support_grant');

    await follow(app);

    await settle(() => expect(focused()).toBe(`Organization …${ORG.slice(-12)}`));
    expect(ticked()).toEqual([false, false, true]);
    expect(app.router.url).toBe(`/tenants/${ORG}`);
  });
});
