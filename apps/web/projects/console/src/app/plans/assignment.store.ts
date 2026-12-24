// One organization's plan and this month's use, read only when the operator picks the organization
// (the organization sees every read) and dropped as soon as the support grant ends.

import { DestroyRef, inject } from '@angular/core';
import { patchState, signalStore, withMethods, withState } from '@ngrx/signals';
import { type ApiError, ApiRequestError, isApiRequestError } from '@web/core/http/api-error';
import { clampTimerDelay } from '@web/shared/time/timer-delay';

import { OperatorApi, unreadableAnswer } from '../api/operator-api';
import { type PublishFailure, sessionUnchecked } from '../settings/publish-failure';
import type { ScreenState } from '../settings/settings.store';
import { type LiveGrant, SupportAccess } from '../shell/support-access';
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

export type AssignmentNotice =
  | {
      readonly kind: 'assigned';
      readonly orgId: string;
      readonly code: string;
      readonly revision: number;
      readonly effectiveAt: string;
    }
  | { readonly kind: 'changed' };

/**
 * What became of a change whose organization left the screen before it was answered. It names the
 * organization and the plan and holds nothing that was read.
 */
export interface LateOutcome {
  readonly result: 'assigned' | 'not-assigned' | 'unknown';
  readonly orgId: string;
  readonly code: string;
  readonly revision: number;
}

/** The key of one confirmed change, sent again when its outcome is unknown. */
interface Intent {
  readonly orgId: string;
  readonly revisionId: string;
  readonly code: string;
  readonly revision: number;
  /** The assignment's `ETag` when the key was first sent. */
  readonly over: string;
  readonly key: string;
}

interface AssignmentState {
  readonly grants: ScreenState;
  readonly live: readonly LiveGrant[];
  readonly orgId: string | null;
  readonly assignment: Assignment | null;
  readonly etag: string | null;
  readonly readError: ApiError | null;
  /** Nothing was read because a recent sign-in is needed, whether or not the dialog is open. */
  readonly needsSignIn: boolean;
  /** The organization whose grant ended while it was on screen. */
  readonly ended: string | null;
  readonly chosenId: string | null;
  /** The session is being read before the confirmation opens, or the change is under way. */
  readonly busy: boolean;
  readonly reauth: boolean;
  readonly notice: AssignmentNotice | null;
  readonly outcome: LateOutcome | null;
  readonly failure: PublishFailure | null;
  readonly intent: Intent | null;
}

const NOTHING_READ = {
  orgId: null,
  assignment: null,
  etag: null,
  readError: null,
  needsSignIn: false,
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
  outcome: null,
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

/** Refusals given before the server looks a key up. */
const BEFORE_THE_KEY: ReadonlySet<number> = new Set([401, 403, 429, 503]);

export const AssignmentStore = signalStore(
  withState(INITIAL),
  withMethods((store) => {
    const api = inject(OperatorApi);
    const catalog = inject(CatalogStore);
    const access = inject(SupportAccess);
    let expiry: ReturnType<typeof setTimeout> | undefined;
    let sending = false;
    inject(DestroyRef).onDestroy(() => {
      clearTimeout(expiry);
      access.clear();
    });

    const end = (orgId: string): void => {
      if (store.orgId() !== orgId) return;
      clearTimeout(expiry);
      access.clear();
      // A send under way reports itself once answered; one left unanswered would leave with the grant.
      const left = sending ? null : store.intent();
      if (left) {
        const { code, revision } = left;
        patchState(store, { outcome: { result: 'unknown', orgId, code, revision } });
      }
      patchState(store, {
        ...NOTHING_READ,
        ended: orgId,
        reauth: false,
        live: store.live().filter((grant) => grant.orgId !== orgId),
      });
    };

    const read = async (orgId: string): Promise<void> => {
      patchState(store, { assignment: null, etag: null, readError: null, needsSignIn: false });
      try {
        const answer = await api.call('GET', assignmentPath(orgId), readAssignmentWire);
        if (store.orgId() !== orgId) return;
        if (answer.etag === null) throw new ApiRequestError(unreadableAnswer(200));
        // The server answers a key it knows before comparing revisions, so a key outlives only the
        // assignment it was sent over: after another change it would report one it does not make.
        const held = store.intent();
        const intent = held?.over === answer.etag ? held : null;
        patchState(store, { assignment: answer.value, etag: answer.etag, intent });
      } catch (failure) {
        if (!isApiRequestError(failure)) throw failure;
        if (store.orgId() !== orgId) return;
        const { error } = failure;
        if (error.code === 'no_support_grant') end(orgId);
        else if (error.code === 'sign_in_required') {
          patchState(store, { needsSignIn: true, reauth: true });
        } else if (error.kind !== 'unauthenticated') patchState(store, { readError: error });
      }
    };

    const refused = async (
      error: ApiError,
      failure: PublishFailure,
      orgId: string,
      resent: boolean,
    ): Promise<void> => {
      // An answered refusal settles its key, unless it is a resend refused before the key was looked
      // up: the outcome of the first send is then still unknown.
      const open = failure.unconfirmed || (resent && BEFORE_THE_KEY.has(error.status));
      if (!open) patchState(store, { intent: null });
      if (error.code === 'no_support_grant') {
        end(orgId);
      } else if (error.code === 'sign_in_required') {
        patchState(store, { reauth: true });
      } else if (error.kind === 'precondition_failed') {
        patchState(store, { notice: { kind: 'changed' } });
        await read(orgId);
      } else if (error.kind !== 'unauthenticated') {
        patchState(store, { failure });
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
        access.show(grant);
        patchState(store, { ...NOTHING_READ, orgId, ended: null, outcome: null });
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
        const resent = held?.orgId === orgId && held.revisionId === plan.id ? held : null;
        const sent = { orgId, code: plan.code, revision: plan.revision };
        const intent = resent ?? {
          ...sent,
          revisionId: plan.id,
          over: etag,
          key: crypto.randomUUID(),
        };
        patchState(store, { busy: true, intent, failure: null, notice: null, outcome: null });
        sending = true;
        try {
          const { value } = await api.call('PUT', assignmentPath(orgId), readReceiptWire, {
            body: { plan_revision_id: plan.id },
            etag,
            idempotencyKey: intent.key,
          });
          catalog.clearPublished();
          if (store.orgId() === orgId) {
            const { effectiveAt } = value;
            patchState(store, {
              intent: null,
              notice: { kind: 'assigned', ...sent, effectiveAt },
            });
            await read(orgId);
            // A resent key is answered from the first time, which may have been replaced since.
            const now = store.assignment();
            if (resent && now && now.planRevisionId !== plan.id) {
              patchState(store, { notice: { kind: 'changed' } });
            }
          }
          // The grant ended under the change: the organization is dropped, its outcome is not.
          if (store.orgId() !== orgId) {
            patchState(store, { outcome: { ...sent, result: 'assigned' } });
          }
        } catch (failure) {
          if (!isApiRequestError(failure)) throw failure;
          const said = assignFailure(failure.error);
          if (store.orgId() === orgId) {
            await refused(failure.error, said, orgId, resent !== null);
          }
          if (store.orgId() !== orgId) {
            // The first send of a resent key may have been applied whatever this answer says.
            const result = said.unconfirmed || resent ? 'unknown' : 'not-assigned';
            patchState(store, { outcome: { ...sent, result } });
          }
        } finally {
          sending = false;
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
