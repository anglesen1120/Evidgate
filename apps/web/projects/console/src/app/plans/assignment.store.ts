// One organization's plan and this month's use, read only when the operator picks the organization
// (the organization sees every read) and dropped as soon as the support grant ends.

import { DestroyRef, inject } from '@angular/core';
import { patchState, signalStore, withMethods, withState } from '@ngrx/signals';
import { type ApiError, ApiRequestError, isApiRequestError } from '@web/core/http/api-error';
import { clampTimerDelay } from '@web/shared/time/timer-delay';

import { OperatorApi, unreadableAnswer } from '../api/operator-api';
import { type PublishFailure, sessionUnchecked } from '../settings/publish-failure';
import type { ScreenState } from '../settings/settings.store';
import { assignFailure } from './assign-refusal';
import { CatalogStore } from './catalog.store';
import {
  type Assignment,
  type PlanRevision,
  readAssignmentWire,
  readGrantPageWire,
  readReceiptWire,
  type SupportGrant,
} from './plan-wire';
import { pageQuery, readAllPages } from './read-pages';

/** A grant lasts at most 72 hours from filing, so a row filed before this cannot still be live. */
const OLDEST_LIVE_MS = 4 * 24 * 3_600_000;

/** The newest live billing grant of one organization. */
export interface LiveGrant {
  readonly orgId: string;
  readonly expiresAt: string;
}

export type AssignmentNotice =
  | {
      readonly kind: 'assigned';
      readonly orgId: string;
      readonly code: string;
      readonly revision: number;
      readonly effectiveAt: string;
    }
  | { readonly kind: 'changed' };

/** The key of one confirmed change, sent again when its outcome is unknown. */
interface Intent {
  readonly orgId: string;
  readonly revisionId: string;
  readonly key: string;
}

interface AssignmentState {
  readonly grants: ScreenState;
  readonly live: readonly LiveGrant[];
  readonly orgId: string | null;
  readonly assignment: Assignment | null;
  readonly etag: string | null;
  readonly readError: ApiError | null;
  /** The organization whose grant ended while it was on screen. */
  readonly ended: string | null;
  readonly chosenId: string | null;
  /** The session is being read before the confirmation opens, or the change is under way. */
  readonly busy: boolean;
  readonly reauth: boolean;
  readonly notice: AssignmentNotice | null;
  readonly failure: PublishFailure | null;
  readonly intent: Intent | null;
}

const NOTHING_READ = {
  orgId: null,
  assignment: null,
  etag: null,
  readError: null,
  chosenId: null,
  notice: null,
  failure: null,
  intent: null,
} as const;

const INITIAL: AssignmentState = {
  ...NOTHING_READ,
  grants: { status: 'loading' },
  live: [],
  ended: null,
  busy: false,
  reauth: false,
};

function liveGrants(grants: readonly SupportGrant[]): LiveGrant[] {
  const newest = new Map<string, string>();
  for (const { orgId, state, scopes, expiresAt } of grants) {
    if (state !== 'approved' || !scopes.includes('billing:write') || expiresAt === null) continue;
    if (!(Date.parse(expiresAt) > Date.now())) continue;
    const held = newest.get(orgId);
    if (held === undefined || Date.parse(held) < Date.parse(expiresAt))
      newest.set(orgId, expiresAt);
  }
  return [...newest].map(([orgId, expiresAt]) => ({ orgId, expiresAt }));
}

const assignmentPath = (orgId: string): string =>
  `/orgs/${encodeURIComponent(orgId)}/plan-assignment`;

export const AssignmentStore = signalStore(
  withState(INITIAL),
  withMethods((store) => {
    const api = inject(OperatorApi);
    const catalog = inject(CatalogStore);
    const destroy = inject(DestroyRef);
    let expiry: ReturnType<typeof setTimeout> | undefined;
    destroy.onDestroy(() => clearTimeout(expiry));

    const end = (orgId: string): void => {
      if (store.orgId() !== orgId) return;
      clearTimeout(expiry);
      patchState(store, {
        ...NOTHING_READ,
        ended: orgId,
        reauth: false,
        live: store.live().filter((grant) => grant.orgId !== orgId),
      });
    };

    const read = async (orgId: string): Promise<void> => {
      patchState(store, { assignment: null, etag: null, readError: null });
      try {
        const answer = await api.call('GET', assignmentPath(orgId), readAssignmentWire);
        if (store.orgId() !== orgId) return;
        if (answer.etag === null) throw new ApiRequestError(unreadableAnswer(200));
        patchState(store, { assignment: answer.value, etag: answer.etag });
      } catch (failure) {
        if (!isApiRequestError(failure)) throw failure;
        if (store.orgId() !== orgId) return;
        const { error } = failure;
        if (error.code === 'no_support_grant') end(orgId);
        else if (error.code === 'sign_in_required') patchState(store, { reauth: true });
        else if (error.kind !== 'unauthenticated') patchState(store, { readError: error });
      }
    };

    const refused = async (error: ApiError, orgId: string): Promise<void> => {
      if (error.code === 'no_support_grant') {
        end(orgId);
      } else if (error.code === 'sign_in_required') {
        patchState(store, { reauth: true });
      } else if (error.kind === 'precondition_failed') {
        patchState(store, { intent: null, notice: { kind: 'changed' } });
        await read(orgId);
      } else if (error.kind !== 'unauthenticated') {
        const failure = assignFailure(error);
        // Only an unknown outcome is retried under the same key.
        patchState(store, { failure, intent: failure.unconfirmed ? store.intent() : null });
      }
    };

    return {
      async loadGrants(): Promise<void> {
        patchState(store, { grants: { status: 'loading' } });
        const oldest = Date.now() - OLDEST_LIVE_MS;
        try {
          const grants = await readAllPages(
            async (cursor) =>
              (
                await api.call(
                  'GET',
                  `/support-grants/mine${pageQuery(100, cursor)}`,
                  readGrantPageWire,
                )
              ).value,
            (grant) => grant.id,
            (items) => items.some((grant) => Date.parse(grant.createdAt) < oldest),
          );
          const live = liveGrants(grants);
          const orgId = store.orgId();
          if (orgId !== null && !live.some((grant) => grant.orgId === orgId)) end(orgId);
          patchState(store, { live, grants: { status: 'ready' } });
        } catch (failure) {
          if (!isApiRequestError(failure)) throw failure;
          patchState(store, { grants: { status: 'failed', error: failure.error } });
        }
      },
      /** The read the organization is told about: only ever on the operator's own choice. */
      async select(orgId: string): Promise<void> {
        const grant = store.live().find((entry) => entry.orgId === orgId);
        if (!grant) return;
        clearTimeout(expiry);
        const left = Date.parse(grant.expiresAt) - Date.now();
        expiry = setTimeout(() => end(orgId), clampTimerDelay(left));
        patchState(store, { ...NOTHING_READ, orgId, ended: null });
        await read(orgId);
      },
      choose(chosenId: string): void {
        patchState(store, { chosenId, failure: null });
      },
      /** After a failed read or an unanswered change: the server's assignment again. */
      async reread(): Promise<void> {
        const orgId = store.orgId();
        if (orgId === null) return;
        patchState(store, { failure: null, notice: null });
        await read(orgId);
      },
      /** Asked before the confirmation; `false` means no change may be offered. */
      async confirmRecentSignIn(): Promise<boolean> {
        patchState(store, { busy: true, failure: null, notice: null });
        try {
          const { signedInRecently } = await api.readSession();
          if (!signedInRecently) patchState(store, { reauth: true });
          return signedInRecently;
        } catch (failure) {
          if (!isApiRequestError(failure)) throw failure;
          if (failure.error.kind !== 'unauthenticated') {
            patchState(store, { failure: sessionUnchecked(failure.error) });
          }
          return false;
        } finally {
          patchState(store, { busy: false });
        }
      },
      async assign(plan: PlanRevision): Promise<void> {
        const orgId = store.orgId();
        const etag = store.etag();
        if (orgId === null || etag === null || store.busy()) return;
        const held = store.intent();
        const intent: Intent =
          held?.orgId === orgId && held.revisionId === plan.id
            ? held
            : { orgId, revisionId: plan.id, key: crypto.randomUUID() };
        patchState(store, { busy: true, intent, failure: null, notice: null });
        try {
          const { value } = await api.call('PUT', assignmentPath(orgId), readReceiptWire, {
            body: { plan_revision_id: plan.id },
            etag,
            idempotencyKey: intent.key,
          });
          catalog.clearPublished();
          if (store.orgId() !== orgId) return;
          const { code, revision } = plan;
          patchState(store, {
            intent: null,
            notice: { kind: 'assigned', orgId, code, revision, effectiveAt: value.effectiveAt },
          });
          await read(orgId);
        } catch (failure) {
          if (!isApiRequestError(failure)) throw failure;
          if (store.orgId() === orgId) await refused(failure.error, orgId);
        } finally {
          patchState(store, { busy: false });
        }
      },
      closeReauth(): void {
        patchState(store, { reauth: false });
      },
    };
  }),
);

export type AssignmentStore = InstanceType<typeof AssignmentStore>;
