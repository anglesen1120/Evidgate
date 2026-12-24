// The plan catalog, the publish form over one plan, and what the last publish did. Component
// scoped. A refused or unanswered publish is never sent again by itself.

import { inject } from '@angular/core';
import { patchState, signalStore, withMethods, withState } from '@ngrx/signals';
import { type ApiError, isApiRequestError } from '@web/core/http/api-error';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

import { OperatorApi } from '../api/operator-api';
import type { PublishFailure } from '../settings/publish-failure';
import type { Conflict, ScreenState } from '../settings/settings.store';
import { PlanHistoryStore } from './history.store';
import { type DraftField, draftOf, EMPTY_DRAFT, planBody, type PlanDraft } from './plan-draft';
import { limitOf } from './plan-limits';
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
  | { readonly kind: 'kept' }
  /** The read after a publish found a newer revision that says what the form says. */
  | { readonly kind: 'already-held' };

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
  /** A newer revision under typed values; nothing is sent until the operator picks whose to hold. */
  readonly conflict: Conflict | null;
  /** How a publish that still waits for the catalog to be read again ended. */
  readonly unread: Conflict | null;
  readonly notice: CatalogNotice | null;
  readonly failure: PublishFailure | null;
  readonly refused: Refused;
}

const CLEAR = { conflict: null, unread: null, notice: null, failure: null, refused: {} } as const;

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

/** The read after a publish failed: says what is still known about that publish, and offers it again. */
function unreadFailure(error: ApiError, publish: Conflict): PublishFailure {
  return {
    message:
      publish === 'refused'
        ? $localize`:@@console.plans.stale-unread:The plan changed before your publish, so nothing was saved, and the current plans could not be read.`
        : $localize`:@@console.plans.reread-unread:The current plans could not be read, so it is still unknown whether your publish was saved. Read the current values before publishing again.`,
    requestId: error.requestId === null ? null : escapeFormatChars(error.requestId),
    reasons: {},
    unconfirmed: true,
    signInAgain: false,
  };
}

/** Whether `plan` already says what the form would publish; an empty field is never a zero. */
function holds(plan: PlanRevision, draft: PlanDraft): boolean {
  const same = (typed: string, limit: number | null): boolean =>
    typed !== '' && Number(typed) === limit;
  return (
    draft.label.trim() === plan.label &&
    same(draft.results, limitOf(plan, 'results')) &&
    same(draft.aiCredit, limitOf(plan, 'ai_credit'))
  );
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
          patchState(store, { conflict: (await rebase(code)) === null ? null : 'refused' });
        } catch (failure) {
          if (!isApiRequestError(failure)) throw failure;
          patchState(store, {
            unread: 'refused',
            failure: unreadFailure(failure.error, 'refused'),
          });
        }
        return;
      }
      const field = refusedField(error);
      if (field) patchState(store, { refused: field });
      else if (error.kind !== 'unauthenticated') {
        const failure = planFailure(error);
        patchState(store, { failure, unread: failure.unconfirmed ? 'unanswered' : null });
      }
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
          conflict: null,
          draft: draftOf(current),
          notice: { kind: 'used-current' },
        });
      },
      keepMine(): void {
        patchState(store, { conflict: null, notice: { kind: 'kept' } });
      },
      /** What the publish notice says about who is assigned stops being true once one is. */
      clearPublished(): void {
        if (store.notice()?.kind === 'published') patchState(store, { notice: null });
      },
      /**
       * After a publish whose outcome, or the revision that beat it, is still unread: the catalog
       * again, with what was typed kept. A revision that moved under the typed values is compared
       * first, or publishing would replace it unnoticed.
       */
      async reread(): Promise<void> {
        const publish = store.unread();
        if (publish === null || store.busy()) return;
        const before = store.base();
        // The form stays still: another plan chosen now would be moved back by this answer.
        patchState(store, { busy: true });
        try {
          const current = await rebase(store.target() ?? store.draft().code);
          patchState(store, { failure: null, unread: null });
          if (current === null || current.id === before?.id) return;
          patchState(
            store,
            holds(current, store.draft())
              ? { notice: { kind: 'already-held' } }
              : { conflict: publish },
          );
        } catch (failure) {
          if (!isApiRequestError(failure)) throw failure;
          patchState(store, { failure: unreadFailure(failure.error, publish) });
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

export type CatalogStore = InstanceType<typeof CatalogStore>;
