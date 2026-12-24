// What the open organization shows under a support grant. Nothing is read without a grant that
// covers it, and everything read is dropped when the organization changes or the grant ends.

import { computed, DestroyRef, inject } from '@angular/core';
import {
  patchState,
  signalStore,
  withComputed,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';
import { type ApiError, isApiRequestError } from '@web/core/http/api-error';

import { OperatorApi } from '../api/operator-api';
import { pageQuery, readAllPages } from '../plans/read-pages';
import { SessionStore } from '../session/session.store';
import { SupportAccess } from '../shell/support-access';
import { coveredBy, grantState, liveGrants, PROJECT_READ, USAGE_READ } from './grant-state';
import { GrantsStore } from './grants.store';
import { RequestStore } from './request.store';
import { type OrgUsage, type ProjectRow, readProjectPageWire, readUsageWire } from './tenant-wire';

const PROJECT_PAGE_SIZE = 100;

/** `none`: no grant covers it, so nothing was asked. */
export type Panel<T> =
  | { readonly status: 'none' }
  | { readonly status: 'loading' }
  | { readonly status: 'ready'; readonly value: T }
  | { readonly status: 'failed'; readonly error: ApiError };

const NONE = { status: 'none' } as const;

interface State {
  readonly orgId: string | null;
  /** The grants were judged for this organization at least once. */
  readonly checked: boolean;
  readonly usage: Panel<OrgUsage>;
  readonly projects: Panel<readonly ProjectRow[]>;
  readonly hadAccess: boolean;
  /** The server said the grant ended before this screen knew. */
  readonly expired: boolean;
  /** Grants a read was refused under; the list is not trusted over that answer. */
  readonly refused: ReadonlySet<string>;
}

const closed = (orgId: string | null): State => ({
  orgId,
  checked: false,
  usage: NONE,
  projects: NONE,
  hadAccess: false,
  expired: false,
  refused: new Set(),
});

export type OrganizationView =
  'closed' | 'loading' | 'live' | 'pending' | 'ended' | 'unread' | 'none';

export const OrganizationStore = signalStore(
  withState<State>(() => closed(null)),
  withProps(() => ({
    _api: inject(OperatorApi),
    _session: inject(SessionStore),
    _grants: inject(GrantsStore),
    _request: inject(RequestStore),
    _access: inject(SupportAccess),
    /** Which grants each panel was read under, and a count of organizations opened. */
    _read: { turn: 0, usage: '', projects: '', over: false },
  })),
  withComputed((store) => ({
    live: computed(() => {
      store._grants.clock();
      const orgId = store.orgId();
      return orgId === null
        ? []
        : liveGrants(
            store._grants.rows() ?? [],
            orgId,
            (instant) => store._session.msUntil(instant),
            store.refused(),
          );
    }),
  })),
  withComputed((store) => ({
    /** When the last of the open grants ends. */
    until: computed(() =>
      store.live().reduce<string | null>((latest, grant) => {
        const at = grant.expiresAt;
        return at !== null && (latest === null || Date.parse(at) > Date.parse(latest))
          ? at
          : latest;
      }, null),
    ),
    view: computed((): OrganizationView => {
      store._grants.clock();
      const orgId = store.orgId();
      if (orgId === null) return 'closed';
      if (!store.checked()) return 'loading';
      if (store.live().length > 0) return 'live';
      const rows = store._grants.rows();
      if (rows === null) return 'unread';
      const waiting = rows.some(
        (grant) =>
          grant.orgId === orgId &&
          grantState(grant, (instant) => store._session.msUntil(instant)) === 'requested',
      );
      if (waiting) return 'pending';
      return store.expired() || store.hadAccess() ? 'ended' : 'none';
    }),
  })),
  withMethods((store) => {
    const refusedUnder = (key: string, code: string): void => {
      patchState(store, {
        refused: new Set([...store.refused(), ...key.split(' ')]),
        expired: code === 'support_grant_expired',
      });
      sync();
      void store._grants.load();
    };

    /** Reads one panel, and drops the answer if the organization or its grants moved on. */
    const readPanel = async <T>(
      panel: 'usage' | 'projects',
      read: (orgId: string) => Promise<T>,
      show: (value: Panel<T>) => void,
    ): Promise<void> => {
      const orgId = store.orgId();
      if (orgId === null) return;
      const { turn } = store._read;
      const key = store._read[panel];
      const stale = (): boolean =>
        store._read.over || turn !== store._read.turn || key !== store._read[panel];
      show({ status: 'loading' });
      try {
        const value = await read(encodeURIComponent(orgId));
        if (!stale()) show({ status: 'ready', value });
      } catch (failure) {
        if (!isApiRequestError(failure)) throw failure;
        const { error } = failure;
        if (stale() || error.kind === 'unauthenticated') return;
        if (error.code === 'no_support_grant' || error.code === 'support_grant_expired') {
          refusedUnder(key, error.code);
        } else show({ status: 'failed', error });
      }
    };

    const readUsage = (): Promise<void> =>
      readPanel(
        'usage',
        async (orgId) =>
          (await store._api.call('GET', `/orgs/${orgId}/usage`, readUsageWire)).value,
        (usage) => patchState(store, { usage }),
      );

    const readProjects = (): Promise<void> =>
      readPanel(
        'projects',
        (orgId) =>
          readAllPages(
            async (cursor) => {
              const path = `/orgs/${orgId}/projects${pageQuery(PROJECT_PAGE_SIZE, cursor)}`;
              return (await store._api.call('GET', path, readProjectPageWire)).value;
            },
            (project) => project.id,
          ),
        (projects) => patchState(store, { projects }),
      );

    /** Brings the panels and the header badge in line with the grants that are open now. */
    const sync = (): void => {
      const orgId = store.orgId();
      if (orgId === null || store._read.over) return;
      const live = store.live();
      patchState(store, { checked: true });
      const usage = coveredBy(live, USAGE_READ);
      if (usage !== store._read.usage) {
        store._read.usage = usage;
        patchState(store, { usage: NONE });
        if (usage !== '') void readUsage();
      }
      const projects = coveredBy(live, PROJECT_READ);
      if (projects !== store._read.projects) {
        store._read.projects = projects;
        patchState(store, { projects: NONE });
        if (projects !== '') void readProjects();
      }
      const until = store.until();
      if (until !== null) {
        patchState(store, { hadAccess: true, expired: false });
        store._access.show({ orgId, expiresAt: until });
        return;
      }
      // The form is cleared once, when access that was on screen ends.
      if (store._access.organization()?.orgId === orgId) store._request.begin(orgId);
      store._access.clear();
    };

    store._grants.listen(sync);
    inject(DestroyRef).onDestroy(() => {
      store._read.over = true;
      store._access.clear();
    });

    return {
      retryUsage: readUsage,
      retryProjects: readProjects,
      /** Drops everything shown for the organization before, then reads what `orgId` allows. */
      open(orgId: string | null): void {
        store._read.turn += 1;
        store._read.usage = '';
        store._read.projects = '';
        store._access.clear();
        patchState(store, closed(orgId));
        store._request.begin(orgId ?? '');
        store._grants.clearNotice();
        if (orgId !== null && !store._grants.loading()) void store._grants.load();
      },
    };
  }),
);

export type OrganizationStore = InstanceType<typeof OrganizationStore>;
