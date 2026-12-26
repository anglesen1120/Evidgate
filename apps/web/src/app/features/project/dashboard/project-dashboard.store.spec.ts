import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { Mock } from 'vitest';
import { AiCreditDataService } from '../../../core/data/ai-credit-data.service';
import { ManualRunsDataService } from '../../../core/data/manual-runs-data.service';
import { OnboardingDataService } from '../../../core/data/onboarding-data.service';
import { ProjectDashboardDataService } from '../../../core/data/project-dashboard-data.service';
import { SecretsDataService } from '../../../core/data/secrets-data.service';
import { SessionStore } from '../../../core/session/session.store';
import { ApiRequestError } from '../../../core/http/api-error';
import { ProjectDashboardStore } from './project-dashboard.store';

const failure = new ApiRequestError({
  kind: 'unavailable',
  status: 503,
  code: 'busy',
  message: 'Busy',
  requestId: null,
  retryable: true,
  retryAfterSeconds: null,
  details: [],
});
const empty = () => Promise.resolve({ items: [], next_cursor: null });

describe('ProjectDashboardStore', () => {
  const project = signal<{ id: string } | null>({ id: 'p1' });
  const org = signal<{ id: string } | null>({ id: 'o1' });
  const permissions = signal(
    new Set([
      'run:read',
      'decision:read',
      'policy:read',
      'project:read',
      'authoring:read',
      'usage:read',
      'audit:read',
      'healing:triage',
    ]),
  );
  let data: Record<string, ReturnType<typeof vi.fn>>;
  let credit: Mock;
  let tokens: Mock;
  let activation: Mock;
  let manualRuns: Mock;

  beforeEach(() => {
    project.set({ id: 'p1' });
    org.set({ id: 'o1' });
    permissions.set(
      new Set([
        'run:read',
        'decision:read',
        'policy:read',
        'project:read',
        'authoring:read',
        'usage:read',
        'audit:read',
        'healing:triage',
      ]),
    );
    data = Object.fromEntries(
      ['waivers', 'quarantine', 'tree', 'cases', 'changes', 'audit'].map((name) => [
        name,
        vi.fn(empty),
      ]),
    );
    data['runs'] = vi.fn(() => Promise.resolve({ items: [], complete: true }));
    data['usage'] = vi.fn(() =>
      Promise.resolve({ metrics: [], period: '2026-11', project: null, next_cursor: null }),
    );
    credit = vi.fn(() => Promise.resolve({ unavailable_reason: 'no_ai_credit_account' }));
    tokens = vi.fn(empty);
    activation = vi.fn(() => Promise.resolve(null));
    manualRuns = vi.fn(empty);
    TestBed.configureTestingModule({
      providers: [
        ProjectDashboardStore,
        { provide: ProjectDashboardDataService, useValue: data },
        { provide: AiCreditDataService, useValue: { read: credit } },
        { provide: SecretsDataService, useValue: { listIngestTokens: tokens } },
        { provide: OnboardingDataService, useValue: { readPolicyActivation: activation } },
        { provide: ManualRunsDataService, useValue: { list: manualRuns } },
        {
          provide: SessionStore,
          useValue: {
            currentProject: project,
            currentOrg: org,
            has: (code: string) => permissions().has(code),
          },
        },
      ],
    });
  });

  it('loads authorized sources independently and retries only the failed widget', async () => {
    data['waivers']?.mockRejectedValueOnce(failure);
    const store = TestBed.inject(ProjectDashboardStore);
    await settle();
    expect(store.waivers.error()?.kind).toBe('unavailable');
    expect(store.runs.value()?.items).toEqual([]);
    expect(store.audit.value()?.items).toEqual([]);
    store.waivers.reload();
    await settle();
    expect(store.waivers.error()).toBeNull();
    expect(data['runs']).toHaveBeenCalledTimes(1);
    expect(data['waivers']).toHaveBeenCalledTimes(2);
  });

  it('makes no requests without permission and discards data after access is revoked', async () => {
    permissions.set(new Set());
    const store = TestBed.inject(ProjectDashboardStore);
    await settle();
    expect(store.runs.visible()).toBe(false);
    expect(data['runs']).not.toHaveBeenCalled();
    permissions.set(new Set(['run:read']));
    await settle();
    expect(data['runs']).toHaveBeenCalledTimes(1);
    permissions.set(new Set());
    await settle();
    expect(store.runs.value()).toBeUndefined();
    expect(store.runs.visible()).toBe(false);
  });

  it('reads the AI credit position for the organization and only with usage:read', async () => {
    permissions.set(new Set(['run:read']));
    const store = TestBed.inject(ProjectDashboardStore);
    await settle();
    expect(credit).not.toHaveBeenCalled();
    permissions.set(new Set(['usage:read']));
    await settle();
    expect(credit).toHaveBeenCalledWith('o1', expect.any(AbortSignal));
    credit.mockRejectedValueOnce(
      new ApiRequestError({ ...failure.error, kind: 'forbidden', status: 403 }),
    );
    store.credit.reload();
    await settle();
    expect(store.credit.visible()).toBe(false);
  });

  it('reads token metadata for the project only with ingest_token:read', async () => {
    permissions.set(new Set(['run:read']));
    TestBed.inject(ProjectDashboardStore);
    await settle();
    expect(tokens).not.toHaveBeenCalled();
    permissions.set(new Set(['ingest_token:read']));
    await settle();
    // The default page size is the contract's maximum.
    expect(tokens).toHaveBeenCalledWith('p1', undefined, undefined, expect.any(AbortSignal));
  });

  it('reads the activated policy for the project only with policy:read', async () => {
    permissions.set(new Set(['run:read']));
    const store = TestBed.inject(ProjectDashboardStore);
    await settle();
    expect(activation).not.toHaveBeenCalled();
    expect(store.policy.visible()).toBe(false);
    permissions.set(new Set(['policy:read']));
    await settle();
    expect(activation).toHaveBeenCalledWith('p1', expect.any(AbortSignal));
    expect(store.policy.value()).toBeNull();
  });

  it('aborts the token and policy reads of a project that is no longer selected', async () => {
    permissions.set(new Set(['ingest_token:read', 'policy:read']));
    tokens.mockReturnValueOnce(new Promise(() => undefined));
    activation.mockReturnValueOnce(new Promise(() => undefined));
    TestBed.inject(ProjectDashboardStore);
    await settle();
    project.set({ id: 'p2' });
    await settle();
    expect((tokens.mock.calls[0]?.[3] as AbortSignal).aborted).toBe(true);
    expect((activation.mock.calls[0]?.[1] as AbortSignal).aborted).toBe(true);
  });

  it('reads the five newest manual runs only with authoring:read', async () => {
    permissions.set(new Set(['run:read']));
    const store = TestBed.inject(ProjectDashboardStore);
    await settle();
    expect(manualRuns).not.toHaveBeenCalled();
    expect(store.manualRuns.visible()).toBe(false);
    permissions.set(new Set(['authoring:read']));
    await settle();
    expect(manualRuns).toHaveBeenCalledWith('p1', { limit: 5 }, expect.any(AbortSignal));
  });

  it('drops late data from an old project and hides a server-forbidden source', async () => {
    let resolvePending: (value: { items: []; complete: boolean }) => void = () => undefined;
    const pending = new Promise<{ items: []; complete: boolean }>((resolve) => {
      resolvePending = resolve;
    });
    data['runs']?.mockReturnValueOnce(pending);
    data['waivers']?.mockRejectedValue(
      new ApiRequestError({ ...failure.error, kind: 'forbidden', status: 403 }),
    );
    const store = TestBed.inject(ProjectDashboardStore);
    await settle();
    expect(store.waivers.visible()).toBe(false);
    project.set({ id: 'p2' });
    await settle();
    resolvePending({ items: [], complete: false });
    await settle();
    expect(store.runs.value()?.complete).toBe(true);
    expect(data['runs']).toHaveBeenLastCalledWith('p2', expect.any(AbortSignal));
  });
});

async function settle(): Promise<void> {
  TestBed.tick();
  await new Promise<void>((resolve) => queueMicrotask(resolve));
  TestBed.tick();
}
