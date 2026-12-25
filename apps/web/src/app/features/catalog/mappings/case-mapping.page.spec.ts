import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { computed, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import type { CaseDto, CaseImportMappingDto } from '@evidgate/sdk';
import { vi } from 'vitest';

import { CaseImportMappingsDataService } from '../../../core/data/case-import-mappings-data.service';
import { CaseListDataService } from '../../../core/data/case-list-data.service';
import { ApiRequestError, type ApiError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { CaseMappingPageHarness } from './case-mapping.harness';
import { CaseMappingPage } from './case-mapping.page';

const CASE_A = caseRow('case-a', 'Checkout confirms order');
const CASE_B = caseRow('case-b', 'Address form accepts a postcode');
const PENDING = mapping('m-1', 'Checkout totals include tax', { proposed_case_id: CASE_A.id });
const OTHER = mapping('m-2', 'Invoice export keeps the currency');

function caseRow(id: string, name: string): CaseDto {
  return {
    id,
    org_id: 'o-1',
    project_id: 'p-1',
    annotation_id: `annotation-${id}`,
    name,
    framework: 'playwright',
    status: 'active',
    labels: [],
    first_seen_commit: 'abc',
    created_at: '2026-10-20T08:00:00Z',
    updated_at: '2026-10-20T08:00:00Z',
    version: 1,
    requirement_ref: null,
  };
}

function mapping(
  id: string,
  name: string,
  overrides: Partial<CaseImportMappingDto> = {},
): CaseImportMappingDto {
  return {
    id,
    project_id: 'p-1',
    producer_id: 'playwright',
    suite_key: 'checkout.spec.ts',
    name,
    state: 'unmapped',
    case_id: null,
    proposed_case_id: null,
    dismissed: false,
    first_seen_run_id: null,
    resolved_at: null,
    created_at: '2026-10-21T08:00:00Z',
    ...overrides,
  };
}

function failure(
  kind: ApiError['kind'],
  status: number,
  details: ApiError['details'] = [],
): ApiRequestError {
  return new ApiRequestError({
    kind,
    status,
    code: kind,
    message: 'refused',
    requestId: null,
    retryable: kind === 'network' || kind === 'unavailable',
    details,
    retryAfterSeconds: null,
  });
}

function setup(options: { readonly canWrite?: boolean; readonly narrow?: boolean } = {}) {
  const list = vi.fn<CaseImportMappingsDataService['list']>(() =>
    Promise.resolve({ items: [PENDING, OTHER], next_cursor: null }),
  );
  const resolve = vi.fn<CaseImportMappingsDataService['resolve']>(() =>
    Promise.resolve({ ...PENDING, state: 'mapped', case_id: CASE_A.id }),
  );
  const cases = vi.fn<CaseListDataService['list']>(() =>
    Promise.resolve({ items: [CASE_A, CASE_B], next_cursor: null }),
  );
  const canMutate = signal(options.narrow !== true);
  TestBed.configureTestingModule({
    providers: [
      provideRouter([{ path: 'projects/:projectId/mappings', component: CaseMappingPage }]),
      { provide: CaseImportMappingsDataService, useValue: { list, resolve } },
      {
        provide: CaseListDataService,
        useValue: {
          list: cases,
          get: (id: string) =>
            Promise.resolve({ row: id === CASE_B.id ? CASE_B : CASE_A, etag: '"1"' }),
        },
      },
      { provide: SessionStore, useValue: { has: () => options.canWrite !== false } },
      {
        provide: NarrowMutationPolicy,
        useValue: {
          canMutate,
          narrow: computed(() => !canMutate()),
          allowsMutation: () => canMutate(),
        },
      },
    ],
  });
  return { list, resolve, cases };
}

async function open(url = '/projects/p-1/mappings') {
  const router = await RouterTestingHarness.create(url);
  const page = await TestbedHarnessEnvironment.loader(router.fixture).getHarness(
    CaseMappingPageHarness,
  );
  return { router, page };
}

describe('CaseMappingPage', () => {
  provideLayoutTestStubs();

  it('reads the unmapped queue unless the address names another state', async () => {
    const { list } = setup();
    const { router, page } = await open();
    expect(list).toHaveBeenLastCalledWith(
      'p-1',
      { state: 'unmapped', limit: 20 },
      expect.anything(),
    );
    expect(await page.identities()).toHaveLength(2);

    await router.navigateByUrl('/projects/p-1/mappings?state=conflicted');
    await router.fixture.whenStable();

    expect(list).toHaveBeenLastCalledWith(
      'p-1',
      { state: 'conflicted', limit: 20 },
      expect.anything(),
    );
  });

  it('marks the linked row, and says when the link is not on this page', async () => {
    setup();
    const { router, page } = await open('/projects/p-1/mappings?id=m-2');
    expect(await (await page.highlighted())?.getAttribute('data-mapping-id')).toBe('m-2');
    expect(await page.highlightMissing()).toBeNull();

    await router.navigateByUrl('/projects/p-1/mappings?id=m-404');
    await router.fixture.whenStable();

    expect(await page.highlighted()).toBeNull();
    expect(await page.highlightMissing()).not.toBeNull();
  });

  it('sends the preselected proposal only on a press, then reads the queue again', async () => {
    const { list, resolve } = setup();
    const { page } = await open();
    await page.open();
    expect(await (await page.selected())?.text()).toContain(CASE_A.name);
    expect(resolve).not.toHaveBeenCalled();
    const reads = list.mock.calls.length;

    await (await page.bind())?.click();

    expect(resolve).toHaveBeenCalledExactlyOnceWith(
      PENDING.id,
      { case_id: CASE_A.id },
      expect.anything(),
    );
    expect(await page.dialog()).toBeNull();
    expect(await (await page.notice())?.text()).toContain(CASE_A.name);
    expect(list.mock.calls.length).toBe(reads + 1);
  });

  it('asks once more before dismissing', async () => {
    const { resolve } = setup();
    const { page } = await open();
    await page.open(1);

    await (await page.dismiss())?.click();
    expect(resolve).not.toHaveBeenCalled();
    await (await page.confirmDismiss()).click();

    expect(resolve).toHaveBeenCalledExactlyOnceWith(
      OTHER.id,
      { action: 'dismiss' },
      expect.anything(),
    );
  });

  it('keeps one Idempotency-Key when an unanswered decision is sent again', async () => {
    const { resolve } = setup();
    resolve.mockRejectedValueOnce(failure('network', 0));
    const { page } = await open();
    await page.open();

    await (await page.bind())?.click();
    expect(await page.refusal()).not.toBeNull();
    await (await page.bind())?.click();

    expect(resolve).toHaveBeenCalledTimes(2);
    expect(resolve.mock.calls[1]?.[2]).toEqual(resolve.mock.calls[0]?.[2]);
  });

  it('shows a conflict and stops deciding a row the reload no longer lists', async () => {
    const { list, resolve } = setup();
    resolve.mockRejectedValueOnce(failure('conflict', 409));
    const { page } = await open();
    await page.open();
    list.mockResolvedValue({ items: [OTHER], next_cursor: null });

    await (await page.bind())?.click();

    expect(await (await page.refusal())?.text()).toContain('already');
    expect(await page.stale()).not.toBeNull();
    expect(await (await page.bind())?.getProperty('disabled')).toBe(true);
  });

  it('ignores a second press while the first decision is pending', async () => {
    const { resolve } = setup();
    let finish: (value: CaseImportMappingDto) => void = () => undefined;
    resolve.mockReturnValueOnce(new Promise((done) => (finish = done)));
    const { page } = await open();
    await page.open();
    const bind = await page.bind();

    await bind?.click();
    await bind?.click();
    expect(resolve).toHaveBeenCalledTimes(1);
    // In the footer it cannot scroll out of sight under the dialog body.
    expect(await (await page.footerStatus())?.text()).toContain('Sending');
    finish({ ...PENDING, state: 'mapped', case_id: CASE_A.id });
  });

  it('disables both decisions, with the reason, without case:write', async () => {
    const { resolve } = setup({ canWrite: false });
    const { page } = await open();
    await page.open();

    expect(await page.reason()).not.toBeNull();
    expect(await (await page.bind())?.getProperty('disabled')).toBe(true);
    expect(await (await page.dismiss())?.getProperty('disabled')).toBe(true);
    expect(resolve).not.toHaveBeenCalled();
  });

  it('stops offering a decision, with the reason, once the server says forbidden', async () => {
    const { resolve } = setup();
    resolve.mockRejectedValueOnce(failure('forbidden', 403));
    const { page } = await open();
    await page.open();

    await (await page.bind())?.click();

    expect(await page.reason()).not.toBeNull();
    expect(await (await page.bind())?.getProperty('disabled')).toBe(true);
    expect(await (await page.dismiss())?.getProperty('disabled')).toBe(true);
    for (const control of [await page.bind(), await page.dismiss()]) {
      expect(await control?.getAttribute('aria-describedby')).toBe('mapping-refusal-reason');
    }
    expect(await (await page.refusalReason())?.text()).toContain('not allowed to decide');
  });

  it.each([
    ['is empty', () => Promise.resolve({ items: [], next_cursor: null })],
    ['cannot be read', () => Promise.reject(failure('unavailable', 503))],
  ])('counts no cases when the case list %s', async (_name, answer) => {
    const { cases } = setup();
    cases.mockImplementation(answer);
    const { page } = await open();
    await page.open();

    expect(await (await page.caseCount()).text()).toBe('');
  });

  it('explains the missing controls on a narrow screen only when a row could be decided', async () => {
    const { list } = setup({ narrow: true });
    list.mockResolvedValue({
      items: [mapping('m-3', 'Bound', { state: 'mapped', case_id: CASE_A.id })],
      next_cursor: null,
    });
    const { page } = await open();
    expect(await page.narrowNotice()).toBeNull();
  });

  it('offers no decision control on a narrow screen', async () => {
    setup({ narrow: true });
    const { page } = await open();
    expect(await page.narrowNotice()).not.toBeNull();
    await page.open();

    expect(await page.dialog()).not.toBeNull();
    expect(await page.bind()).toBeNull();
    expect(await page.dismiss()).toBeNull();
  });

  it('retries a failed read and shows the empty state of the filter', async () => {
    const { list } = setup();
    list.mockRejectedValueOnce(failure('unavailable', 503));
    list.mockResolvedValue({ items: [], next_cursor: null });
    const { page } = await open();
    expect(await page.error()).not.toBeNull();

    await (await page.errorRetry()).click();

    expect(await (await page.empty())?.text()).toContain('No unmapped identities');
  });

  it('does not call a later page emptied by a decision the end of the queue', async () => {
    const { list } = setup();
    list.mockResolvedValueOnce({ items: [OTHER], next_cursor: 'next-1' });
    list.mockResolvedValueOnce({ items: [PENDING], next_cursor: null });
    const { page } = await open();
    await (await page.next()).click();
    await page.open();
    list.mockResolvedValue({ items: [], next_cursor: null });

    await (await page.bind())?.click();

    expect(await (await page.empty())?.text()).toContain('No identities on this page');
  });

  it('treats a server error as unconfirmed and resends under the same key', async () => {
    const { resolve } = setup();
    resolve.mockRejectedValue(failure('unexpected', 500));
    const { page } = await open();
    await page.open();

    await (await page.bind())?.click();
    expect(await (await page.refusal())?.text()).toContain('may or may not be recorded');
    await (await page.bind())?.click();

    expect(resolve.mock.calls[1]?.[2]).toEqual(resolve.mock.calls[0]?.[2]);
  });

  it('preselects the suggestion again after the server says the case is gone', async () => {
    const { resolve } = setup();
    resolve.mockRejectedValueOnce(
      failure('validation', 422, [{ path: 'case_id', reason: 'case_not_found' }]),
    );
    const { page } = await open();
    await page.open();

    await (await page.bind())?.click();

    expect(await (await page.selected())?.text()).toContain(CASE_A.name);
  });

  it('asks for consent in an alert dialog and sends one dismissal', async () => {
    const { resolve } = setup();
    resolve.mockReturnValue(new Promise(() => undefined));
    const { page } = await open();
    await page.open();
    await (await page.dismiss())?.click();
    expect(await (await page.alert())?.getAttribute('aria-describedby')).toBe(
      'mapping-dismiss-effect',
    );
    expect(await (await page.keep()).isFocused()).toBe(true);
    const confirm = await page.confirmDismiss();

    await confirm.click();
    await confirm.click();

    expect(resolve).toHaveBeenCalledTimes(1);
    expect(await (await page.keep()).getProperty('disabled')).toBe(true);
  });

  it('reads an empty linked id as no link', async () => {
    setup();
    const { page } = await open('/projects/p-1/mappings?id=');
    expect(await page.highlightMissing()).toBeNull();
  });

  it('keeps focus in the picker when the last page removes "Load more"', async () => {
    const { cases } = setup();
    cases.mockResolvedValueOnce({ items: [CASE_A], next_cursor: 'c-2' });
    cases.mockResolvedValueOnce({ items: [CASE_B], next_cursor: null });
    const { page } = await open();
    await page.open(1);

    const more = await page.loadMore();
    await more.focus();
    await more.click();

    const options = await page.cases();
    expect(await options[1]?.isFocused()).toBe(true);
  });

  it('keeps focus in the picker when "Retry" leaves', async () => {
    const { cases } = setup();
    cases.mockRejectedValueOnce(failure('unavailable', 503));
    const { page } = await open();
    await page.open(1);

    await (await page.pickerRetry())?.click();

    expect(await (await page.caseFilter()).isFocused()).toBe(true);
  });

  it('offers no retry for a case list the viewer may not read', async () => {
    const { cases } = setup();
    cases.mockRejectedValue(failure('forbidden', 403));
    const { page } = await open();
    await page.open(1);

    expect(await page.pickerRetry()).toBeNull();
  });

  it('says why nothing can be decided without case:write', async () => {
    setup({ canWrite: false });
    const { page } = await open();
    expect(await (await page.readOnlyNote())?.text()).toContain('case:write is required');
  });

  it('shows the mapping id, links to the catalog and clears an empty filter', async () => {
    const { list } = setup();
    const { router, page } = await open();
    expect(await (await page.rowIds())[0]?.text()).toBe(PENDING.id);
    await page.open();
    expect(await page.catalogLink()).not.toBeNull();
    list.mockResolvedValue({ items: [], next_cursor: null });
    await router.navigateByUrl('/projects/p-1/mappings?state=conflicted');

    await (await page.clearFilters())?.click();
    await router.fixture.whenStable();

    expect(TestBed.inject(Router).url).toBe('/projects/p-1/mappings');
  });

  it('asks for the next page with the cursor the last one returned', async () => {
    const { list } = setup();
    list.mockResolvedValueOnce({ items: [PENDING], next_cursor: 'next-1' });
    const { page } = await open();

    await (await page.next()).click();

    expect(list).toHaveBeenLastCalledWith(
      'p-1',
      { state: 'unmapped', limit: 20, cursor: 'next-1' },
      expect.anything(),
    );
  });
});
