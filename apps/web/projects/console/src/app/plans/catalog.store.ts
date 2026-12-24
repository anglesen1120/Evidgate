// The plan catalog, the publish form over one plan, and what the last publish did. Component
// scoped. A refused or unanswered publish is never sent again by itself.

import { inject } from '@angular/core';
import { patchState, signalStore, withMethods, withState } from '@ngrx/signals';
import { type ApiError, isApiRequestError } from '@web/core/http/api-error';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

import { OperatorApi } from '../api/operator-api';
import type { PublishFailure } from '../settings/publish-failure';
import type { ScreenState } from '../settings/settings.store';
import { PlanHistoryStore } from './history.store';
import { type DraftField, draftOf, EMPTY_DRAFT, planBody, type PlanDraft } from './plan-draft';
import { planFailure, type Refused, refusedField } from './plan-refusal';
import { type PlanRevision, readPlanPageWire, readPlanRevisionWire } from './plan-wire';
import { pageQuery, readAllPages } from './read-pages';

const PAGE_SIZE = 100;
/** The revision a plan that does not exist yet is published over. */
const NO_REVISION = '00000000-0000-0000-0000-000000000000';

export type CatalogNotice =
  | {
      readonly kind: 'published';
      readonly code: string;
      readonly revision: number;
      readonly created: boolean;
    }
  | { readonly kind: 'used-current' }
  | { readonly kind: 'kept' };

interface CatalogState {
  readonly screen: ScreenState;
  /** The newest revision of every plan, ordered by code. */
  readonly plans: readonly PlanRevision[];
  /** The plan the form revises; `null` while it creates one. */
  readonly target: string | null;
  readonly draft: PlanDraft;
  /** The revision the form was filled from, which a publish is made over. */
  readonly base: PlanRevision | null;
  readonly busy: boolean;
  readonly reauth: boolean;
  /** Someone else published first; nothing is sent until the operator picks whose values to hold. */
  readonly conflict: boolean;
  readonly notice: CatalogNotice | null;
  readonly failure: PublishFailure | null;
  readonly refused: Refused;
}

const CLEAR = { conflict: false, notice: null, failure: null, refused: {} } as const;

const INITIAL: CatalogState = {
  ...CLEAR,
  screen: { status: 'loading' },
  plans: [],
  target: null,
  draft: EMPTY_DRAFT,
  base: null,
  busy: false,
  reauth: false,
};

function unreadAfterStale(error: ApiError): PublishFailure {
  return {
    message: $localize`:@@console.plans.stale-unread:The plan changed before your publish, so nothing was saved, and the current plans could not be read.`,
    requestId: error.requestId === null ? null : escapeFormatChars(error.requestId),
    reasons: {},
    unconfirmed: true,
    signInAgain: false,
  };
}

export const CatalogStore = signalStore(
  withState(INITIAL),
  withMethods((store, api = inject(OperatorApi), history = inject(PlanHistoryStore)) => {
    const readPlans = (): Promise<PlanRevision[]> =>
      readAllPages(
        async (cursor) =>
          (await api.call('GET', `/plans${pageQuery(PAGE_SIZE, cursor)}`, readPlanPageWire)).value,
        (plan) => plan.code,
      );

    /** Reads the catalog again and moves the form onto the newest revision of `code`. */
    const rebase = async (code: string): Promise<PlanRevision | null> => {
      const plans = await readPlans();
      const current = plans.find((plan) => plan.code === code) ?? null;
      patchState(store, { plans, base: current, target: current === null ? null : code });
      return current;
    };

    const refused = async (error: ApiError, code: string): Promise<void> => {
      if (error.code === 'sign_in_required') {
        patchState(store, { reauth: true });
        return;
      }
      if (error.kind === 'precondition_failed') {
        try {
          patchState(store, { conflict: (await rebase(code)) !== null });
        } catch (failure) {
          if (!isApiRequestError(failure)) throw failure;
          patchState(store, { failure: unreadAfterStale(failure.error) });
        }
        return;
      }
      const field = refusedField(error);
      if (field) patchState(store, { refused: field });
      else if (error.kind !== 'unauthenticated') patchState(store, { failure: planFailure(error) });
    };

    const fill = (plan: PlanRevision | null): void => {
      patchState(store, {
        ...CLEAR,
        target: plan?.code ?? null,
        base: plan,
        draft: plan ? draftOf(plan) : EMPTY_DRAFT,
      });
    };

    return {
      async load(): Promise<void> {
        patchState(store, { ...CLEAR, screen: { status: 'loading' } });
        try {
          const plans = await readPlans();
          fill(plans[0] ?? null);
          patchState(store, { plans, screen: { status: 'ready' } });
        } catch (failure) {
          if (!isApiRequestError(failure)) throw failure;
          patchState(store, { screen: { status: 'failed', error: failure.error } });
        }
      },
      /** `null` starts a new plan. */
      choose(code: string | null): void {
        fill(store.plans().find((plan) => plan.code === code) ?? null);
      },
      edit(field: DraftField, value: string): void {
        const pinned = field === 'results' || field === 'aiCredit' ? 'limits' : field;
        patchState(store, {
          draft: { ...store.draft(), [field]: value },
          refused: { ...store.refused(), [pinned]: undefined },
        });
      },
      async publish(): Promise<void> {
        if (store.busy() || store.conflict()) return;
        const draft = store.draft();
        const base = store.base();
        const code = store.target() ?? draft.code;
        patchState(store, { ...CLEAR, busy: true });
        try {
          const { value } = await api.call(
            'PUT',
            `/plans/${encodeURIComponent(code)}`,
            readPlanRevisionWire,
            { body: planBody(draft), etag: `"${base?.id ?? NO_REVISION}"` },
          );
          const others = store.plans().filter((plan) => plan.code !== value.code);
          patchState(store, {
            plans: [...others, value].sort((a, b) => (a.code < b.code ? -1 : 1)),
            target: value.code,
            base: value,
            draft: draftOf(value),
            notice: {
              kind: 'published',
              code: value.code,
              revision: value.revision,
              created: base === null,
            },
          });
          if (history.code() === value.code) void history.reload();
        } catch (failure) {
          if (!isApiRequestError(failure)) throw failure;
          await refused(failure.error, code);
        } finally {
          patchState(store, { busy: false });
        }
      },
      useCurrent(): void {
        const current = store.base();
        if (!current) return;
        patchState(store, {
          conflict: false,
          draft: draftOf(current),
          notice: { kind: 'used-current' },
        });
      },
      keepMine(): void {
        patchState(store, { conflict: false, notice: { kind: 'kept' } });
      },
      /** What the publish notice says about who is assigned stops being true once one is. */
      clearPublished(): void {
        if (store.notice()?.kind === 'published') patchState(store, { notice: null });
      },
      /** After an unanswered publish: the server's catalog again, with what was typed kept. */
      async reread(): Promise<void> {
        patchState(store, { failure: null });
        try {
          await rebase(store.target() ?? store.draft().code);
        } catch (failure) {
          if (!isApiRequestError(failure)) throw failure;
          patchState(store, { failure: planFailure(failure.error) });
        }
      },
      closeReauth(): void {
        patchState(store, { reauth: false });
      },
    };
  }),
);

export type CatalogStore = InstanceType<typeof CatalogStore>;
