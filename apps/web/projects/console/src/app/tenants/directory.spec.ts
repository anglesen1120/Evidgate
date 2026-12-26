import { provideLayoutTestStubs } from '@web/shared/testing/layout.testing';
import { describe, expect, it } from 'vitest';

import { must, page, settle } from '../console.test-support';
import { byId, text, type } from '../plans/plans.test-support';
import {
  arrive,
  DIRECTORY_URL,
  focused,
  ORG_A,
  ORG_B,
  row,
  serveMine,
  tenantReads,
} from './tenants.test-support';

const cells = (): string[][] =>
  [...document.querySelectorAll('ops-tenant-directory tbody tr')].map((line) => [
    (line.querySelector('th app-copyable-identifier')?.textContent ?? '').trim().slice(0, 36),
    (line.querySelector('code:not(th code)')?.textContent ?? '').trim(),
  ]);

const openForm = (value: string): void => {
  type('tenants-open-id', value);
  must(document.querySelector('ops-tenant-directory form'), 'the form').dispatchEvent(
    new Event('submit', { bubbles: true, cancelable: true }),
  );
};

describe('the organization directory', () => {
  provideLayoutTestStubs();

  it('lists each organization by id and status, and nothing else the server sent', async () => {
    await arrive({
      rows: [{ ...row(ORG_A), name: 'Example Org Name' }, row(ORG_B, 'suspended')],
    });

    await settle(() =>
      expect(cells()).toEqual([
        [ORG_A, 'active'],
        [ORG_B, 'suspended'],
      ]),
    );
    expect(text()).not.toContain('Example Org Name');
    const open = 'a[aria-label="Open organization ending …0000000000a1"]';
    expect(document.querySelector(open)).not.toBeNull();
  });

  it('marks only the workspaces their owners made by signing up', async () => {
    await arrive({ rows: [row(ORG_A, 'active', true), row(ORG_B)] });

    await settle(() => expect(cells()).toHaveLength(2));
    const marks = [...document.querySelectorAll('ops-tenant-directory tbody tr')].map((line) =>
      line.querySelector('th [data-self-signed-up]')?.textContent?.trim(),
    );
    expect(marks).toEqual(['Self sign-up', undefined]);
  });

  it.each([
    ['no', undefined],
    ['a non-boolean', 'true'],
  ])('refuses a directory row with %s sign-up origin', async (_, origin) => {
    const app = await arrive({ cursor: 'next' });
    await settle(() => page.button('Next page'));

    page.button('Next page').click();
    (await app.request('GET', `${DIRECTORY_URL}&cursor=next`)).flush({
      items: [{ id: ORG_A, status: 'active', self_signed_up: origin }],
      next_cursor: null,
    });

    await settle(() => page.button('Try again'));
    expect(cells()).toEqual([]);
  });

  it('says when there is no organization at all', async () => {
    await arrive({ rows: [] });

    await settle(() => expect(text()).toContain('There are no organizations yet.'));
    expect(text()).not.toContain('Paged by cursor');
    expect(text()).not.toContain('No organization selected');
  });

  it('still opens an organization by its id when the directory is empty', async () => {
    await arrive({ url: `/tenants/${ORG_A}`, rows: [] });

    await settle(() => expect(text()).toContain('No approved support grant covers'));
  });

  it('puts the focus on the panel once a retry leaves no button to hold it', async () => {
    const app = await arrive({ cursor: 'next' });
    await settle(() => page.button('Next page'));
    page.button('Next page').click();
    app.fail(
      await app.request('GET', `${DIRECTORY_URL}&cursor=next`),
      503,
      'temporarily_unavailable',
    );
    await settle(() => page.button('Try again'));

    page.button('Try again').focus();
    page.button('Try again').click();
    (await app.request('GET', `${DIRECTORY_URL}&cursor=next`)).flush({
      items: [row(ORG_B)],
      next_cursor: null,
    });

    await settle(() => expect(cells()).toEqual([[ORG_B, 'active']]));
    expect(focused()).toBe('Organization directory');
  });

  it('walks the pages by cursor, both ways, and keeps focus on the panel', async () => {
    const app = await arrive({ rows: [row(ORG_A)], cursor: 'page-2' });
    await settle(() => expect(cells()).toHaveLength(1));

    page.button('Next page').click();
    (await app.request('GET', `${DIRECTORY_URL}&cursor=page-2`)).flush({
      items: [row(ORG_B)],
      next_cursor: null,
    });
    await settle(() => expect(cells()).toEqual([[ORG_B, 'active']]));
    await settle(() => expect(focused()).toBe('Organization directory'));
    expect(page.button('Next page').disabled).toBe(true);

    page.button('Previous page').click();
    (await app.request('GET', DIRECTORY_URL)).flush({ items: [row(ORG_A)], next_cursor: 'page-2' });
    await settle(() => expect(cells()).toEqual([[ORG_A, 'active']]));
    await settle(() => expect(focused()).toBe('Organization directory'));
  });

  it('starts over after the server refused the cursor', async () => {
    const app = await arrive({ cursor: 'bad' });
    await settle(() => page.button('Next page'));

    page.button('Next page').click();
    app.fail(await app.request('GET', `${DIRECTORY_URL}&cursor=bad`), 422, 'request_invalid', [
      { path: 'cursor', reason: 'invalid' },
    ]);
    await settle(() => expect(text()).toContain('Organization directory'));
    await settle(() => page.button('Try again'));
    expect(cells()).toEqual([]);

    page.button('Try again').click();
    (await app.request('GET', DIRECTORY_URL)).flush({ items: [row(ORG_A)], next_cursor: null });
    await settle(() => expect(cells()).toHaveLength(1));
  });

  it('keeps the typed request when the directory cannot be read', async () => {
    const app = await arrive({ cursor: 'next' });
    await settle(() => byId('tenants-request-reason'));
    type('tenants-request-reason', 'Example ticket 42');

    page.button('Next page').click();
    app.fail(
      await app.request('GET', `${DIRECTORY_URL}&cursor=next`),
      503,
      'temporarily_unavailable',
    );
    await settle(() => page.button('Try again'));
    page.button('Try again').click();
    await app.request('GET', `${DIRECTORY_URL}&cursor=next`);

    expect(byId<HTMLTextAreaElement>('tenants-request-reason').value).toBe('Example ticket 42');
  });

  it('says that staff reads are switched off rather than showing an empty directory', async () => {
    const app = await arrive({ cursor: 'next' });
    await settle(() => page.button('Next page'));

    page.button('Next page').click();
    app.fail(await app.request('GET', `${DIRECTORY_URL}&cursor=next`), 403, 'operator_data_off');

    await settle(() => expect(text()).toContain('switched off on this deployment'));
    expect(text()).not.toContain('There are no organizations yet.');
  });

  it('refuses text that is not an organization id, and reads nothing', async () => {
    const app = await arrive();

    openForm('example org');

    await settle(() => expect(text()).toContain('This is not an organization id.'));
    expect(app.router.url).toBe('/tenants');
    expect(tenantReads(app)).toEqual([]);
  });

  it('opens a pasted id as a path segment only', async () => {
    const app = await arrive();

    openForm(`  ${ORG_B.toUpperCase()}  `);

    await settle(() => expect(app.router.url).toBe(`/tenants/${ORG_B}`));
    // The requests are read again before anything is judged for the new organization.
    await serveMine(app, []);
    await settle(() => expect(focused()).toBe('Organization …0000000000b2'));
    await settle(() =>
      expect(text()).toContain('No approved support grant covers organization …0000000000b2.'),
    );
    expect(tenantReads(app)).toEqual([]);
  });

  it('says that an address naming no organization is not one, and reads nothing', async () => {
    const app = await arrive({ url: '/tenants/not-an-id' });

    await settle(() => expect(text()).toContain('The address does not name an organization.'));
    expect(document.querySelector('ops-tenant-organization')).toBeNull();
    expect(tenantReads(app)).toEqual([]);
  });
});
