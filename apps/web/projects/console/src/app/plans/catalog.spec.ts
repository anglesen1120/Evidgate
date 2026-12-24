import { provideLayoutTestStubs } from '@web/shared/testing/layout.testing';
import { describe, expect, it } from 'vitest';

import { ConsoleUnderTest, page, SESSION_URL, sessionBody, settle } from '../console.test-support';
import {
  byId,
  GRANTS_URL,
  historyUrl,
  pick,
  plan,
  planId,
  PLANS_URL,
  planUrl,
  screen,
  STARTER,
  TEAM,
  text,
  type,
  UNASSIGNED,
} from './plans.test-support';

const form = () => byId('plan-field-label').closest('form');
const send = () => form()?.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
const field = (name: 'code' | 'label' | 'results' | 'ai-credit') =>
  byId<HTMLInputElement>(`plan-field-${name}`);

describe('the plan catalog', () => {
  provideLayoutTestStubs();

  it('lists every page of plans and never shows a missing limit as zero', async () => {
    const app = ConsoleUnderTest.start('/plans');
    (await app.request('GET', SESSION_URL)).flush(sessionBody());
    (await app.request('GET', PLANS_URL)).flush({ items: [STARTER], next_cursor: 'next' });
    (await app.request('GET', `${PLANS_URL}&cursor=next`)).flush({
      items: [plan(3, 'example-zed', 1, 7, null)],
      next_cursor: null,
    });
    (await app.request('GET', GRANTS_URL)).flush({ items: [], next_cursor: null });

    await settle(() => expect(page.rows()).toBe(2));
    const [first, second] = [...document.querySelectorAll('tbody[hlmTBody] tr')].map((row) =>
      row.textContent?.replace(/\s+/g, ' '),
    );
    expect(first).toContain('example-starter');
    expect(first).toContain('1,000');
    expect(first).toContain('500,000');
    expect(second).toContain('example-zed');
    expect(second).toContain('not available');
  });

  it('says so when no plan exists and starts the form on a new one', async () => {
    await screen({ plans: [] });

    expect(text()).toContain('No plan has been published.');
    expect(field('code')).toBeTruthy();
  });

  it('publishes a revision over the one it read and shows the new limits', async () => {
    const app = await screen();
    expect(field('label').value).toBe('Example example-starter');
    type('plan-field-results', '2000');

    send();

    const put = await app.request('PUT', planUrl('example-starter'));
    expect(put.request.headers.get('If-Match')).toBe(`"${planId(1)}"`);
    expect(put.request.body).toEqual({
      label: 'Example example-starter',
      limits: [
        { metric: 'results', unit: 'result', period: 'month', limit: 2000 },
        { metric: 'ai_credit', unit: 'micro_credit', period: 'month', limit: 500_000 },
      ],
    });
    put.flush(plan(4, 'example-starter', 3, 2_000, 500_000));
    await settle(() => expect(text()).toContain('Revision published'));
    expect(text()).toContain('example-starter revision 3 is in the catalog');
    expect(text()).toContain('2,000');
  });

  it('publishes a new plan over no revision, and only with a code that is free and well formed', async () => {
    const app = await screen();
    await pick('plan-choice', 'New plan');
    await settle(() => field('code'));
    type('plan-field-code', 'Bad Code');
    type('plan-field-label', 'Example pilot');
    type('plan-field-results', '1.5');
    type('plan-field-ai-credit', '100');

    send();

    await settle(() => expect(field('code').getAttribute('aria-invalid')).toBe('true'));
    expect(field('results').getAttribute('aria-invalid')).toBe('true');
    type('plan-field-code', 'example-team');
    await settle(() => expect(text()).toContain('This code is already in the catalog.'));
    send();
    await app.expectNoPublish();

    type('plan-field-code', 'example-pilot');
    type('plan-field-results', '50');
    await settle(() => expect(field('results').getAttribute('aria-invalid')).toBeNull());
    send();
    const put = await app.request('PUT', planUrl('example-pilot'));
    expect(put.request.headers.get('If-Match')).toBe(UNASSIGNED);
    put.flush(plan(5, 'example-pilot', 1, 50, 100, 'Example pilot'));
    await settle(() => expect(text()).toContain('New plan published'));
    expect(page.rows()).toBe(3);
  });

  async function stale(): Promise<ConsoleUnderTest> {
    const app = await screen();
    type('plan-field-results', '1500');
    send();
    app.fail(await app.request('PUT', planUrl('example-starter')), 412, 'precondition_failed');
    (await app.request('GET', PLANS_URL)).flush({
      items: [plan(6, 'example-starter', 3, 3_000, 600_000), TEAM],
      next_cursor: null,
    });
    await settle(() => expect(text()).toContain('Someone else published a newer revision'));
    return app;
  }

  it('compares a stale draft with the newer revision and publishes nothing until a choice', async () => {
    const app = await stale();
    const compared = [...document.querySelectorAll('ops-plan-notices tbody tr')].map((row) =>
      row.textContent?.replace(/\s+/g, ' '),
    );
    expect(compared[1]).toContain('1,500');
    expect(compared[1]).toContain('3,000');
    expect(field('results').value).toBe('1500');

    send();
    await app.expectNoPublish();

    page.button('Use the current values').click();
    await settle(() => expect(field('results').value).toBe('3000'));
    expect(text()).toContain('The form shows the current values');
  });

  it('publishes kept values over the newer revision', async () => {
    const app = await stale();
    page.button('Keep my values and review').click();
    await settle(() => expect(text()).toContain('Your values are still in the form'));

    send();

    const put = await app.request('PUT', planUrl('example-starter'));
    expect(put.request.headers.get('If-Match')).toBe(`"${planId(6)}"`);
    expect(put.request.body).toMatchObject({ limits: [{ limit: 1500 }, { limit: 500_000 }] });
  });

  it('puts a refused value under the field the server pointed at', async () => {
    const app = await screen();
    send();
    app.fail(await app.request('PUT', planUrl('example-starter')), 422, 'invalid_plan_label', [
      { path: '/label', reason: 'label must be printable' },
    ]);
    await settle(() => expect(field('label').getAttribute('aria-invalid')).toBe('true'));
    expect(text()).toContain('The server refused this name.');
    expect(field('results').getAttribute('aria-invalid')).toBeNull();
    await settle(() => expect(document.activeElement).toBe(field('label')));

    type('plan-field-label', 'Example renamed');
    await settle(() => expect(field('label').getAttribute('aria-invalid')).toBeNull());
    send();
    app.fail(await app.request('PUT', planUrl('example-starter')), 422, 'plan_limit_missing', [
      { path: '/limits', reason: 'a limit is missing' },
    ]);
    await settle(() => expect(field('results').getAttribute('aria-invalid')).toBe('true'));
    expect(field('ai-credit').getAttribute('aria-invalid')).toBe('true');
    expect(text()).toContain('did not say which one');
  });

  it('says an account that may not publish saved nothing', async () => {
    const app = await screen();
    send();
    app.fail(await app.request('PUT', planUrl('example-starter')), 403, 'forbidden');

    await settle(() =>
      expect(text()).toContain('This account may not publish plans. Nothing was saved.'),
    );
  });

  it('asks for a new sign-in when the server does, without sending again', async () => {
    const app = await screen();
    send();
    app.fail(await app.request('PUT', planUrl('example-starter')), 403, 'sign_in_required');

    await settle(() => expect(text()).toContain('Sign in again to continue'));
    await app.expectNoPublish();
  });

  it('reads the catalog again after an unanswered publish, keeping what was typed', async () => {
    const app = await screen();
    type('plan-field-results', '1234');
    send();
    app.fail(await app.request('PUT', planUrl('example-starter')), 500, 'internal_error');
    await settle(() => expect(text()).toContain('The server did not confirm the publish'));

    page.button('Read the current values').click();

    (await app.request('GET', PLANS_URL)).flush({ items: [STARTER, TEAM], next_cursor: null });
    await settle(() => expect(text()).not.toContain('did not confirm'));
    expect(field('results').value).toBe('1234');
  });

  const heading = () => document.activeElement?.textContent?.trim();
  const publishButton = () => page.button('Publish revision');
  const FOREIGN = plan(6, 'example-starter', 3, 3_000, 600_000);

  /** A publish of 1500 results that ended as `status` says, with its banner up. */
  async function ended(status: 412 | 500): Promise<ConsoleUnderTest> {
    const app = await screen();
    type('plan-field-results', '1500');
    send();
    const put = await app.request('PUT', planUrl('example-starter'));
    app.fail(put, status, status === 412 ? 'precondition_failed' : 'internal_error');
    return app;
  }

  async function readAgain(app: ConsoleUnderTest, current: object): Promise<void> {
    (await settle(() => page.button('Read the current values'))).click();
    (await app.request('GET', PLANS_URL)).flush({ items: [current, TEAM], next_cursor: null });
  }

  it('compares a revision found by a later read of a refused publish before it can be replaced', async () => {
    const app = await ended(412);
    app.fail(await app.request('GET', PLANS_URL), 503, 'dependency_unavailable');
    await settle(() => expect(text()).toContain('so nothing was saved'));

    await readAgain(app, FOREIGN);

    await settle(() => expect(heading()).toBe('Someone else published a newer revision'));
    expect(text()).toContain('Your change was not saved.');
    expect(field('results').value).toBe('1500');
    expect(publishButton().getAttribute('aria-disabled')).toBe('true');
    send();
    await app.expectNoPublish();

    page.button('Keep my values and review').click();
    await settle(() => expect(text()).toContain('Your values are still in the form'));
    send();
    const put = await app.request('PUT', planUrl('example-starter'));
    expect(put.request.headers.get('If-Match')).toBe(`"${planId(6)}"`);
  });

  it('compares after an unanswered publish without claiming that nothing was saved', async () => {
    const app = await ended(500);

    await readAgain(app, FOREIGN);

    await settle(() => expect(heading()).toBe('The server holds a newer revision'));
    expect(text()).toContain('Yours (in the form)');
    expect(text()).not.toContain('not saved');
    send();
    await app.expectNoPublish();
  });

  it('says the server already holds the values an unanswered publish sent', async () => {
    const app = await ended(500);

    await readAgain(app, plan(6, 'example-starter', 3, 1_500, 500_000));

    await settle(() => expect(heading()).toBe('The server already holds these values'));
    expect(text()).toContain('Revision 3 already has them');
    expect(document.querySelector('ops-plan-notices table')).toBeNull();
  });

  it('keeps an unanswered publish unknown, and readable again, when the read fails', async () => {
    const app = await ended(500);
    const button = await settle(() => page.button('Read the current values'));
    button.focus();
    button.click();

    app.fail(await app.request('GET', PLANS_URL), 503, 'dependency_unavailable');

    await settle(() => expect(text()).toContain('still unknown whether your publish was saved'));
    expect(document.activeElement).toBe(button);
    expect(text()).toContain('The publish is not confirmed');
    expect(text()).not.toMatch(/nothing was (saved|changed)/i);
    await readAgain(app, STARTER);
    await settle(() => expect(text()).not.toContain('still unknown'));
  });

  it('holds the form still while the plans are read again', async () => {
    const app = await ended(500);
    (await settle(() => page.button('Read the current values'))).click();
    const read = await app.request('GET', PLANS_URL);

    await settle(() => expect(field('results').readOnly).toBe(true));
    expect(byId<HTMLButtonElement>('plan-choice').disabled).toBe(true);
    send();
    await app.expectNoPublish();

    read.flush({ items: [STARTER, TEAM], next_cursor: null });
    await settle(() => expect(field('results').readOnly).toBe(false));
  });

  it('moves the focus to the form title when a read finds the plan unchanged', async () => {
    const app = await ended(500);
    await settle(() => expect(heading()).toBe('The publish is not confirmed'));
    page.button('Read the current values').focus();

    await readAgain(app, STARTER);

    await settle(() => expect(heading()).toBe('Publish a plan revision'));
  });

  it('brings a refused publish into view by focusing its heading', async () => {
    const app = await screen();
    send();
    app.fail(await app.request('PUT', planUrl('example-starter')), 403, 'forbidden');

    await settle(() => expect(heading()).toBe('The plan was not published'));
  });

  it('shows a dash, not zero, for a limit field emptied during a comparison', async () => {
    await stale();

    type('plan-field-results', '');

    await settle(() => {
      const row = document.querySelectorAll('ops-plan-notices tbody tr')[1];
      expect(row?.querySelector('td')?.textContent?.replace(/\s+/g, ' ').trim()).toMatch(/: —$/);
    });
  });

  it('drops an older page that arrives after a publish reloaded the history', async () => {
    const app = await screen();
    page.labelled('History of example-starter').click();
    (await app.request('GET', historyUrl('example-starter'))).flush({
      items: [STARTER],
      next_cursor: 'older',
    });
    await settle(() => expect(text()).toContain('Showing 1 revision'));
    page.button('Load older').click();
    const overtaken = await app.request('GET', historyUrl('example-starter', 'older'));

    send();
    const published = plan(4, 'example-starter', 3, 1_000, 500_000);
    (await app.request('PUT', planUrl('example-starter'))).flush(published);
    (await app.request('GET', historyUrl('example-starter'))).flush({
      items: [published, STARTER],
      next_cursor: 'older-now',
    });
    await settle(() => expect(text()).toContain('Showing 2 revisions'));
    overtaken.flush({ items: [plan(5, 'example-starter', 1, 1, 1)], next_cursor: null });
    await new Promise((resolve) => setTimeout(resolve, 20));

    expect(text()).toContain('Showing 2 revisions');
    page.button('Load older').click();
    await app.request('GET', historyUrl('example-starter', 'older-now'));
  });

  it('counts revisions only once they have been read', async () => {
    const app = await screen();
    page.labelled('History of example-team').click();
    const first = await app.request('GET', historyUrl('example-team'));
    await settle(() => expect(text()).toContain('Loading…'));
    expect(text()).not.toContain('Showing');

    app.fail(first, 503, 'dependency_unavailable');

    await settle(() => expect(text()).toContain('The revision history could not be loaded.'));
    expect(text()).not.toContain('Showing');
    expect(text()).not.toContain('Loading…');
  });

  it('shows every revision of a plan, older ones on request', async () => {
    const app = await screen();
    page.labelled('History of example-team').click();
    (await app.request('GET', historyUrl('example-team'))).flush({
      items: [TEAM, plan(7, 'example-team', 2, 8_000, 4_000_000)],
      next_cursor: 'older',
    });
    await settle(() => expect(text()).toContain('Showing 2 revisions'));
    await settle(() =>
      expect(document.activeElement?.textContent).toContain('Revision history of example-team'),
    );

    page.button('Load older').click();
    (await app.request('GET', historyUrl('example-team', 'older'))).flush({
      items: [plan(8, 'example-team', 1, 5_000, 1_000_000)],
      next_cursor: null,
    });

    await settle(() => expect(text()).toContain('Showing 3 revisions'));
    expect(text()).toContain('5,000');
    page.button('Close history').click();
    await settle(() => expect(text()).not.toContain('Revision history of'));
    await settle(() =>
      expect(document.activeElement?.getAttribute('aria-label')).toBe('History of example-team'),
    );
  });

  it('offers a retry when the catalog cannot be read', async () => {
    const app = ConsoleUnderTest.start('/plans');
    (await app.request('GET', SESSION_URL)).flush(sessionBody());
    app.fail(await app.request('GET', PLANS_URL), 503, 'dependency_unavailable');
    await settle(() => expect(text()).toContain('This screen could not be loaded'));

    page.button('Try again').click();

    (await app.request('GET', PLANS_URL)).flush({ items: [TEAM], next_cursor: null });
    (await app.request('GET', GRANTS_URL)).flush({ items: [], next_cursor: null });
    await settle(() => expect(text()).toContain('example-team'));
  });
});
