// The operator's own support-access requests: read, watched for a decision, and given back.
// Component scoped, so leaving the screen ends the reads.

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
import { clampTimerDelay } from '@web/shared/time/timer-delay';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

import { OperatorApi } from '../api/operator-api';
import { readGrantPageWire, type SupportGrant } from '../plans/plan-wire';
import { pageQuery, readAllPages } from '../plans/read-pages';
import { SessionStore } from '../session/session.store';
import { grantState } from './grant-state';
import { readGivenBackWire } from './tenant-wire';

export const GRANT_POLL_MS = 10_000;
/** Reads made by themselves before the operator has to ask. */
export const GRANT_POLLS = 30;

const GRANT_PAGE_SIZE = 100;
/** A request can last three days, so a list read back this far holds every live one. */
const HISTORY_MS = 4 * 24 * 3_600_000;

export interface GrantNotice {
  /** Tells two answers that read the same apart, so each one takes focus. */
  readonly seq: number;
  readonly kind: 'withdrawn' | 'ended' | 'expired' | 'unknown' | 'refused' | 'unconfirmed';
  readonly orgId: string;
  readonly requestId: string | null;
}

interface State {
  /** Newest first; `null` until the first answer. */
  readonly rows: readonly SupportGrant[] | null;
  readonly loading: boolean;
  readonly error: ApiError | null;
  /** Moves when a deadline passes, so what depends on the time is judged again. */
  readonly clock: number;
  /** No further read is scheduled although a grant can still change. */
  readonly stopped: boolean;
  /** A read the operator asked for is under way. */
  readonly checking: boolean;
  /** When the last read the operator asked for was answered. */
  readonly checkedAt: string | null;
  readonly busyId: string | null;
  readonly notice: GrantNotice | null;
}

const INITIAL: State = {
  rows: null,
  loading: false,
  error: null,
  clock: 0,
  stopped: false,
  checking: false,
  checkedAt: null,
  busyId: null,
  notice: null,
};

export const GrantsStore = signalStore(
  withState(INITIAL),
  withProps(() => ({
    _api: inject(OperatorApi),
    _session: inject(SessionStore),
    _listeners: [] as (() => void)[],
    /** Ids seen waiting for a decision; their later states are worth reading too. */
    _watched: new Set<string>(),
    _run: { read: 0, notice: 0, left: GRANT_POLLS, over: false },
    _timers: {
      poll: undefined as ReturnType<typeof setTimeout> | undefined,
      expiry: undefined as ReturnType<typeof setTimeout> | undefined,
    },
  })),
  withComputed((store) => ({
    /** The reads stopped while a request still waits for its decision. */
    stalled: computed(() => {
      store.clock();
      const msUntil = (instant: string) => store._session.msUntil(instant);
      return (
        store.stopped() &&
        (store.rows() ?? []).some((grant) => grantState(grant, msUntil) === 'requested')
      );
    }),
  })),
  withMethods((store) => {
    const state = (grant: SupportGrant) =>
      grantState(grant, (instant) => store._session.msUntil(instant));

    const changed = (): void => {
      clearTimeout(store._timers.expiry);
      const left = (store.rows() ?? []).flatMap((grant) => {
        const now = state(grant);
        return (now === 'requested' || now === 'approved') && grant.expiresAt !== null
          ? [store._session.msUntil(grant.expiresAt)]
          : [];
      });
      if (left.length > 0) {
        store._timers.expiry = setTimeout(
          () => {
            patchState(store, { clock: store.clock() + 1 });
            changed();
          },
          clampTimerDelay(Math.min(...left)),
        );
      }
      for (const listener of store._listeners) listener();
    };

    const undecided = (): boolean =>
      (store.rows() ?? []).some(
        (grant) =>
          store._watched.has(grant.id) &&
          (state(grant) === 'requested' || state(grant) === 'approved'),
      );

    const schedule = (): void => {
      if (store._run.over || store._timers.poll !== undefined || !undecided()) return;
      if (store._run.left === 0) {
        patchState(store, { stopped: true });
        return;
      }
      store._timers.poll = setTimeout(async () => {
        store._timers.poll = undefined;
        store._run.left -= 1;
        await load();
      }, GRANT_POLL_MS);
    };

    const page = async (cursor: string | null) =>
      (
        await store._api.call(
          'GET',
          `/support-grants/mine${pageQuery(GRANT_PAGE_SIZE, cursor)}`,
          readGrantPageWire,
        )
      ).value;

    const load = async (): Promise<void> => {
      // A late answer elsewhere on the screen must not read once it is gone.
      if (store._run.over) return;
      const turn = ++store._run.read;
      patchState(store, { loading: true });
      try {
        const rows = await readAllPages(
          page,
          (grant) => grant.id,
          (items) => items.some((each) => Date.parse(each.createdAt) < Date.now() - HISTORY_MS),
        );
        if (store._run.over || turn !== store._run.read) return;
        for (const grant of rows) if (state(grant) === 'requested') store._watched.add(grant.id);
        patchState(store, { rows, error: null, loading: false });
      } catch (failure) {
        if (!isApiRequestError(failure)) throw failure;
        if (store._run.over || turn !== store._run.read) return;
        if (failure.error.kind === 'unauthenticated') return;
        patchState(store, { error: failure.error, loading: false });
      }
      changed();
      schedule();
    };

    /** Another full round of reads, after a new request or when the operator asks. */
    const watch = (): Promise<void> => {
      store._run.left = GRANT_POLLS;
      clearTimeout(store._timers.poll);
      store._timers.poll = undefined;
      patchState(store, { stopped: false });
      return load();
    };

    const answered = (
      grant: SupportGrant,
      kind: GrantNotice['kind'],
      requestId: string | null = null,
    ): void => {
      const seq = ++store._run.notice;
      patchState(store, {
        busyId: null,
        notice: {
          seq,
          kind,
          orgId: grant.orgId,
          requestId: requestId === null ? null : escapeFormatChars(requestId),
        },
      });
    };

    inject(DestroyRef).onDestroy(() => {
      store._run.over = true;
      clearTimeout(store._timers.poll);
      clearTimeout(store._timers.expiry);
    });

    return {
      load,
      watch,
      /** A read the operator asked for: shown as busy, and announced once it is answered. */
      async check(): Promise<void> {
        if (store.checking()) return;
        patchState(store, { checking: true, checkedAt: null });
        await watch();
        const checkedAt = store.error() === null ? new Date().toISOString() : null;
        patchState(store, { checking: false, checkedAt });
      },
      /** Runs after every change to what a grant opens. */
      listen(listener: () => void): void {
        store._listeners.push(listener);
      },
      filed(id: string): Promise<void> {
        store._watched.add(id);
        return watch();
      },
      clearNotice(): void {
        patchState(store, { notice: null });
      },
      /** Withdraws a waiting request or ends an approved one; the server decides which. */
      async giveBack(grant: SupportGrant): Promise<void> {
        if (store.busyId() !== null) return;
        const withdrawing = state(grant) === 'requested';
        patchState(store, { busyId: grant.id, notice: null });
        try {
          const { value } = await store._api.call(
            'POST',
            `/support-grants/${encodeURIComponent(grant.id)}/relinquish`,
            readGivenBackWire,
          );
          if (store._run.over) return;
          const rows = (store.rows() ?? []).map((each) =>
            each.id === grant.id ? { ...each, state: value } : each,
          );
          patchState(store, { rows });
          answered(grant, value === 'expired' ? 'expired' : withdrawing ? 'withdrawn' : 'ended');
          // What the grant opened is cleared before the list is read again.
          changed();
        } catch (failure) {
          if (!isApiRequestError(failure)) throw failure;
          const { error } = failure;
          if (store._run.over || error.kind === 'unauthenticated') return;
          const refused = error.status >= 400 && error.status < 500;
          const kind = error.status === 404 ? 'unknown' : refused ? 'refused' : 'unconfirmed';
          answered(grant, kind, error.requestId);
        }
        await load();
      },
    };
  }),
);

export type GrantsStore = InstanceType<typeof GrantsStore>;
