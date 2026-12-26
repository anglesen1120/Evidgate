import { Location } from '@angular/common';
import { Component, provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import type { ManualRunCreatedDto, RequirementListItemDto } from '@evidgate/sdk';
import { type Mock, vi } from 'vitest';

import { AuthoringReadsService } from '../../../core/data/authoring-reads.service';
import { ManualRunsDataService } from '../../../core/data/manual-runs-data.service';
import { ReleasesDataService } from '../../../core/data/releases-data.service';
import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import { ApiRequestError, type ApiError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { ENTRY_ACTIVE } from '../../../shell/nav/entry-active';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { AuthoringDataService } from '../authoring-data.service';
import { ManualRunCreatePage } from './manual-run-create.page';
import { deferred, releaseSummary } from './manual-run.testing';

const BASE = '/orgs/o1/projects/p1/authoring/manual-runs';
const RELEASE = '0b1f3c2a-9d4e-4a7b-8c11-2f6d5e8a9c10';
const OFFERED = ['authoring:read', 'manual_run:write', 'run:read'];
const ENVIRONMENT = '6a2e9d14-1c7b-4f3a-9b52-0d8e4c6a7f21';

@Component({ template: '' })
class RunStubPage {}

const refused = (extra: Partial<ApiError>): ApiRequestError =>
  new ApiRequestError({
    kind: 'unexpected',
    status: 500,
    code: 'refused',
    message: 'Refused',
    details: [],
    retryable: false,
    requestId: 'req-1',
    retryAfterSeconds: null,
    ...extra,
  });

const node = {
  node_id: 'n1',
  parent_id: null,
  kind: 'feature' as const,
  title: 'Checkout',
  position: 0,
  version: 1,
  child_count: 0,
  item_count: 0,
};

const requirement = (index: number): RequirementListItemDto => ({
  requirement_id: `q${index}`,
  kind: 'user_story',
  title: `Requirement ${index}`,
  external_ref: null,
  feature_node_id: null,
  parent_requirement_id: null,
  head_version_no: 1,
  version: 1,
  created_at: '2026-12-01T00:00:00Z',
  updated_at: '2026-12-01T00:00:00Z',
});

const created: ManualRunCreatedDto = {
  run_id: 'r1',
  state: 'open',
  cases: [],
  excluded: { retired: 1, not_approved: 2 },
};

interface CreatePageHarness {
  readonly runs: { readonly create: Mock<ManualRunsDataService['create']> };
  readonly find: <T extends HTMLElement = HTMLElement>(selector: string) => T | null;
  readonly click: (selector: string) => Promise<void>;
  readonly type: (selector: string, value: string) => Promise<void>;
  readonly words: () => string;
  readonly chooseRelease: (name: string) => Promise<void>;
  readonly settle: () => Promise<void>;
}

function dataStubs() {
  const runs = {
    create: vi.fn<ManualRunsDataService['create']>().mockResolvedValue(created),
    getEnvironmentRevision: vi.fn().mockResolvedValue({ revision_no: 1, name: 'Staging' }),
  };
  const releases = {
    list: vi.fn().mockResolvedValue({
      items: [releaseSummary(RELEASE, 'Storefront 12')],
      next_cursor: null,
    }),
  };
  const requirements = {
    listRequirements: vi.fn().mockResolvedValue({
      items: Array.from({ length: 51 }, (_, index) => requirement(index + 1)),
      next_cursor: null,
    }),
    getRequirement: vi.fn().mockResolvedValue({ view: requirement(1) }),
  };
  const tree = { listTree: vi.fn().mockResolvedValue({ items: [node], next_cursor: null }) };
  const reads = {
    listTree: vi.fn().mockResolvedValue({ items: [], next_cursor: null, node, path: [] }),
    listManualCases: vi.fn().mockResolvedValue({ items: [], next_cursor: null }),
  };
  return { runs, releases, requirements, tree, reads };
}

function driverFor(
  router: RouterTestingHarness,
  settle: () => Promise<void>,
): Omit<CreatePageHarness, 'runs'> {
  const host = (): HTMLElement => router.routeNativeElement as HTMLElement;
  const find = <T extends HTMLElement = HTMLElement>(selector: string): T | null =>
    host().querySelector<T>(selector);
  const click = async (selector: string): Promise<void> => {
    const element = find(selector);
    if (!element) throw new Error('Missing ' + selector);
    element.click();
    await settle();
  };
  const type = async (selector: string, value: string): Promise<void> => {
    const input = find<HTMLInputElement>(selector);
    if (!input) throw new Error('Missing ' + selector);
    input.value = value;
    input.dispatchEvent(new Event('input'));
    await settle();
  };
  const words = (): string => host().textContent ?? '';
  const chooseRelease = async (name: string): Promise<void> => {
    await click('#manual-run-release');
    const option = [...document.querySelectorAll<HTMLElement>('[role="option"]')].find((item) =>
      item.textContent?.includes(name),
    );
    if (!option) throw new Error('No option ' + name);
    option.click();
    await settle();
  };
  return { find, click, type, words, chooseRelease, settle };
}

async function setup(
  options: { url?: string; permissions?: readonly string[]; releasesOpen?: boolean } = {},
): Promise<CreatePageHarness> {
  const permissions = options.permissions ?? OFFERED;
  const { runs, releases, requirements, tree, reads } = dataStubs();
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      provideRouter([
        {
          path: 'orgs/:o/projects/:p/authoring/manual-runs/new',
          component: ManualRunCreatePage,
          data: { pageHeadingLevel: 1 },
        },
        { path: 'orgs/:o/projects/:p/authoring/manual-runs/:manualRunId', component: RunStubPage },
      ]),
      { provide: ManualRunsDataService, useValue: runs },
      { provide: ReleasesDataService, useValue: releases },
      { provide: ENTRY_ACTIVE, useValue: () => options.releasesOpen ?? true },
      { provide: RequirementsDataService, useValue: requirements },
      { provide: AuthoringDataService, useValue: tree },
      { provide: AuthoringReadsService, useValue: reads },
      {
        provide: SessionStore,
        useValue: {
          has: (permission: string) => permissions.includes(permission),
          currentOrg: signal({ id: 'o1' }),
          currentProject: signal({ id: 'p1' }),
          onSessionEnd: () => () => undefined,
        },
      },
    ],
  });
  const router = await RouterTestingHarness.create();
  await router.navigateByUrl(options.url ?? `${BASE}/new`);
  const settle = async (): Promise<void> => {
    await router.fixture.whenStable();
    router.detectChanges();
  };
  await settle();
  return { runs, ...driverFor(router, settle) };
}

async function named(page: CreatePageHarness): Promise<void> {
  await page.type('#manual-run-name', 'Sprint 12');
  await page.type('#manual-run-build', '1.4.0');
}

describe('ManualRunCreatePage', () => {
  provideLayoutTestStubs();

  it('refuses a reader in words and shows no form', async () => {
    const page = await setup({ permissions: ['authoring:read'] });

    expect(page.words()).toContain('Your role cannot start a manual run.');
    expect(page.find('form')).toBeNull();
    expect(page.find('[data-start]')).toBeNull();
    expect(page.runs.create).not.toHaveBeenCalled();
  });

  it('starts a run from the preselected node and hands the left-out counts to the run page', async () => {
    const page = await setup({ url: `${BASE}/new?node_id=n1` });
    await named(page);
    expect(page.find('[data-prefill-path]')?.textContent).toContain('Checkout');

    await page.click('[data-start]');

    expect(page.runs.create).toHaveBeenCalledWith(
      'p1',
      { name: 'Sprint 12', build_label: '1.4.0', selection: { feature_node_id: 'n1' } },
      expect.any(String),
      expect.any(AbortSignal),
    );
    const location = TestBed.inject(Location);
    expect(location.path()).toBe(`${BASE}/r1`);
    expect(location.getState()).toMatchObject({
      created: { caseCount: 0, retired: 1, notApproved: 2 },
    });
  });

  it('sends nothing for an empty form and lists what is missing', async () => {
    const page = await setup();

    await page.click('[data-start]');

    const summary = page.find('app-form-error-summary [role="region"]');
    expect(summary?.textContent).toContain('Enter a name.');
    expect(summary?.textContent).toContain('Enter a build label.');
    expect(summary?.textContent).toContain('Choose a feature node.');
    expect(page.runs.create).not.toHaveBeenCalled();
  });

  it('keeps every field when the server refuses the selection', async () => {
    const page = await setup({ url: `${BASE}/new?node_id=n1` });
    page.runs.create.mockRejectedValue(
      refused({
        kind: 'validation',
        status: 422,
        details: [{ path: '/selection', reason: 'invalid' }],
      }),
    );
    await named(page);
    await page.type('#manual-run-environment', ENVIRONMENT);
    await page.chooseRelease('Storefront 12');
    await page.click('[data-start]');
    await page.click('[data-start]');

    expect(page.words()).toContain('No approved case in this selection, or more than 500.');
    expect(page.find<HTMLInputElement>('#manual-run-environment')?.value).toBe(ENVIRONMENT);
    expect(page.find<HTMLInputElement>('#manual-run-name')?.value).toBe('Sprint 12');
    expect(page.find<HTMLInputElement>('#manual-run-build')?.value).toBe('1.4.0');
    expect(page.find('#manual-run-release')?.textContent).toContain('Storefront 12');
    expect(page.find('#report-pick-n1')?.getAttribute('aria-checked')).toBe('true');
  });

  it('sends the release chosen by name and never shows its id', async () => {
    const page = await setup({ url: `${BASE}/new?node_id=n1` });
    await named(page);
    await page.chooseRelease('Storefront 12');

    await page.click('[data-start]');

    expect(page.runs.create.mock.calls[0]?.[1]).toMatchObject({ release_id: RELEASE });
    expect(document.body.textContent).not.toContain(RELEASE);
  });

  it.each([
    ['releases are closed', { releasesOpen: false }],
    ['the role cannot read runs', { permissions: ['authoring:read', 'manual_run:write'] }],
  ])('offers no release field where %s', async (_case, options) => {
    const page = await setup({ url: `${BASE}/new?node_id=n1`, ...options });
    await named(page);

    expect(page.find('#manual-run-release')).toBeNull();
    expect(page.words()).not.toContain('Release');
    await page.click('[data-start]');

    expect(page.runs.create.mock.calls[0]?.[1]).not.toHaveProperty('release_id');
  });

  it('retries an unknown outcome with the same key, and warns once the form is edited', async () => {
    const page = await setup({ url: `${BASE}/new?node_id=n1` });
    page.runs.create.mockRejectedValue(refused({ kind: 'network', status: 0, retryable: true }));
    await named(page);
    await page.click('[data-start]');
    expect(page.words()).toContain('The run may or may not have been created.');

    await page.click('#manual-run-unknown-retry');
    const keys = page.runs.create.mock.calls.map((call) => call[2]);
    expect(keys).toHaveLength(2);
    expect(keys[1]).toBe(keys[0]);

    await page.type('#manual-run-name', 'Sprint 13');
    expect(page.words()).toContain('Check the run list before starting again.');
    expect(page.find('[data-check-list] a')?.getAttribute('href')).toBe(BASE);
    expect(page.find('#manual-run-unknown-retry')).toBeNull();
  });

  it('locks the form while a create is in flight so Retry resends the same key and body', async () => {
    const page = await setup({ url: `${BASE}/new?node_id=n1` });
    const pending = deferred<ManualRunCreatedDto>();
    page.runs.create.mockReturnValueOnce(pending.promise).mockResolvedValueOnce(created);
    await named(page);
    await page.click('[data-start]');

    const name = page.find<HTMLInputElement>('#manual-run-name');
    const build = page.find<HTMLInputElement>('#manual-run-build');
    expect(name?.readOnly).toBe(true);
    expect(build?.readOnly).toBe(true);
    expect(page.find<HTMLButtonElement>('#manual-run-mode')?.disabled).toBe(true);
    await page.type('#manual-run-name', 'Changed');
    await page.click('#report-pick-n1');
    await page.type('#manual-run-build', '9.9.9');
    expect(page.find<HTMLButtonElement>('#report-pick-n1')?.disabled).toBe(true);
    expect(page.find('#report-pick-n1')?.getAttribute('aria-checked')).toBe('true');

    pending.reject(refused({ kind: 'network', status: 0, code: 'network_error', retryable: true }));
    await page.settle();
    await page.click('#manual-run-unknown-retry');

    expect(page.runs.create).toHaveBeenCalledTimes(2);
    expect(page.runs.create.mock.calls[1]?.[2]).toBe(page.runs.create.mock.calls[0]?.[2]);
    expect(page.runs.create.mock.calls[1]?.[1]).toEqual(page.runs.create.mock.calls[0]?.[1]);
    expect(page.runs.create.mock.calls[1]?.[1]).toMatchObject({
      name: 'Sprint 12',
      build_label: '1.4.0',
      selection: { feature_node_id: 'n1' },
    });
  });

  it('shows the release-not-active words for a 422 release_not_active refusal', async () => {
    const page = await setup({ url: `${BASE}/new?node_id=n1` });
    page.runs.create.mockRejectedValue(
      refused({ kind: 'validation', status: 422, code: 'release_not_active', details: [] }),
    );
    await named(page);
    await page.chooseRelease('Storefront 12');
    await page.click('[data-start]');

    expect(page.words()).toContain('This release is not active. Choose an active release.');
    expect(page.words()).not.toContain('The server refused this value.');
  });

  it('refuses the 51st requirement in words and leaves it unticked', async () => {
    const page = await setup({ url: `${BASE}/new?requirement_id=q1` });
    for (let index = 2; index <= 50; index += 1) await page.click(`#report-pick-q${index}`);
    expect(page.find('[data-selected-count]')?.textContent).toContain('50 of 50 selected');

    await page.click('#report-pick-q51');
    await page.settle();

    expect(page.find('[data-limit]')?.textContent).toContain('You can choose at most 50.');
    expect(page.find('#report-pick-q51')?.getAttribute('aria-checked')).toBe('false');
    expect(page.find('[data-selected-count]')?.textContent).toContain('50 of 50 selected');
  });
});
