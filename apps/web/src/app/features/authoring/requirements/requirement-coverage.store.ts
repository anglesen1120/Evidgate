import { computed, inject, linkedSignal, resource } from '@angular/core';
import {
  patchState,
  signalStore,
  withComputed,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';
import type { RequirementCoverageResponse } from '@evidgate/sdk';
import { ApiRequestError, isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { RequirementEditorStore } from './requirement-editor.store';
import { KeyedIntent } from '../../../core/http/keyed-intent';
import {
  localRequirementError,
  RequirementsDataService,
} from '../../../core/data/requirements-data.service';
import { RequirementsRoute } from './requirements-route';
import { coverageHasUnknownResult, REQUIREMENTS_PAGE_SIZE } from './requirements.model';
import { targetOutcome } from './requirements-outcome';

export const COVERAGE_UNKNOWN_RESULT = 'coverage_result_shape_unknown';

export interface LinkTarget {
  readonly checklistItemId?: string;
  readonly manualTestCaseId?: string;
}

interface CoverageOutcome {
  readonly afterCode: string | null;
  readonly previousCodes: readonly string[];
  readonly staleOnly: boolean;
  readonly linkBusy: boolean;
  /** Refusal of adding a link: shown in the Add link dialog. */
  readonly linkFailure: ApiError | null;
  /**
   * A refused link means the head moved under the visitor. It stays until the new version has been
   * read, so cancelling and reopening Add link cannot pin a version nobody has seen.
   */
  readonly reviewRequired: boolean;
  /** The version number that refused link pinned; null when the caller did not know it. */
  readonly refusedVersionNo: number | null;
  /** Refusal of removing a link: shown with the link row, never in the Add link dialog. */
  readonly unlinkFailure: ApiError | null;
  readonly linkChanged: boolean | null;
}
const EMPTY_OUTCOME: CoverageOutcome = {
  afterCode: null,
  previousCodes: [],
  staleOnly: false,
  linkBusy: false,
  linkFailure: null,
  reviewRequired: false,
  refusedVersionNo: null,
  unlinkFailure: null,
  linkChanged: null,
};
type LinkAction = 'link' | 'unlink';

/** Links and coverage of the open requirement; unknown result shapes are refused, never counted. */
export const RequirementCoverageStore = signalStore(
  withState({ tick: 0 }),
  withProps(() => ({
    data: inject(RequirementsDataService),
    route: inject(RequirementsRoute),
    editor: inject(RequirementEditorStore),
    viewport: inject(NarrowMutationPolicy),
    intent: new KeyedIntent(),
  })),
  withProps((store) => {
    const targetKey = computed<string | undefined>(() => {
      const scope = store.route.scope();
      const id = store.route.requirementId();
      return scope && id && store.route.mode() === 'selected'
        ? `${scope.orgId}/${scope.projectId}/${id}`
        : undefined;
    });
    const outcome = targetOutcome<CoverageOutcome>({
      key: targetKey,
      empty: EMPTY_OUTCOME,
    });
    const afterCode = computed(() => outcome.state().afterCode);
    const previousCodes = computed(() => outcome.state().previousCodes);
    const staleOnly = computed(() => outcome.state().staleOnly);
    const linkBusy = computed(() => outcome.state().linkBusy);
    const linkFailure = computed(() => outcome.state().linkFailure);
    const reviewRequired = computed(() => outcome.state().reviewRequired);
    const refusedVersionNo = computed(() => outcome.state().refusedVersionNo);
    const unlinkFailure = computed(() => outcome.state().unlinkFailure);
    const linkChanged = computed(() => outcome.state().linkChanged);
    const target = computed(() => {
      const scope = store.route.scope();
      const id = store.route.requirementId();
      const panel = store.route.panel();
      const open = panel === 'links' || panel === 'coverage';
      return scope && id && open && store.route.mode() === 'selected'
        ? { scope, id, afterCode: afterCode(), tick: store.tick() }
        : undefined;
    });
    const coverage = resource({
      params: target,
      loader: async ({ params, abortSignal }) => {
        const response = await store.data.getRequirementCoverage(
          params.scope.projectId,
          params.id,
          {
            limit: REQUIREMENTS_PAGE_SIZE,
            ...(params.afterCode === null ? {} : { after_code: params.afterCode }),
          },
          abortSignal,
        );
        if (coverageHasUnknownResult(response))
          throw new ApiRequestError(localRequirementError(COVERAGE_UNKNOWN_RESULT));
        return response;
      },
    });
    // A failed refresh keeps the last accepted response for the same requirement on screen.
    const kept = linkedSignal<
      { key: string | undefined; value: RequirementCoverageResponse | undefined },
      RequirementCoverageResponse | undefined
    >({
      source: () => ({
        key: targetKey(),
        value: coverage.hasValue() ? coverage.value() : undefined,
      }),
      computation: (source, previous) =>
        source.value ?? (source.key === previous?.source.key ? previous?.value : undefined),
    });
    return {
      targetKey,
      outcome,
      afterCode,
      previousCodes,
      staleOnly,
      linkBusy,
      linkFailure,
      reviewRequired,
      refusedVersionNo,
      unlinkFailure,
      linkChanged,
      coverage,
      kept,
    };
  }),
  withComputed((store) => {
    const error = computed<ApiError | null>(() => {
      const failure = store.coverage.error();
      return isApiRequestError(failure) ? failure.error : null;
    });
    const refused = computed(() => error()?.code === COVERAGE_UNKNOWN_RESULT);
    const view = computed(() => (refused() ? undefined : store.kept()));
    return {
      error,
      refused,
      view,
      readStale: computed(() => !!error() && !refused() && !!view()),
      status: computed(() => {
        if (view()) return 'ready' as const;
        if (error()) return 'error' as const;
        return store.coverage.isLoading() ? ('loading' as const) : ('idle' as const);
      }),
      targets: computed(() => {
        const targets = view()?.targets ?? [];
        return store.staleOnly() ? targets.filter((entry) => entry.stale) : targets;
      }),
      cases: computed(() => view()?.cases ?? []),
      hasNextCases: computed(() => view()?.next_code != null),
      hasPreviousCases: computed(() => store.previousCodes().length > 0),
      canLink: computed(
        () =>
          store.route.canWrite() &&
          store.viewport.canMutate() &&
          !store.linkBusy() &&
          !!store.editor.base() &&
          !store.editor.removed(),
      ),
    };
  }),
  withMethods((store) => {
    function mayLink(): boolean {
      return (
        store.route.canWrite() &&
        store.viewport.allowsMutation() &&
        !store.linkBusy() &&
        !!store.editor.base() &&
        !store.editor.removed()
      );
    }
    async function attempt(
      key: string | undefined,
      action: LinkAction,
      request: (projectId: string, id: string) => Promise<boolean | null>,
      pinnedNo: number | null = null,
    ): Promise<boolean> {
      const scope = store.route.scope();
      const id = store.route.requirementId();
      if (!key || !scope || !id || !mayLink()) return false;
      store.outcome.patch(
        key,
        action === 'link'
          ? { linkBusy: true, linkFailure: null, linkChanged: null }
          : { linkBusy: true, unlinkFailure: null },
      );
      try {
        const changed = await request(scope.projectId, id);
        store.intent.settle(null);
        if (store.targetKey() !== key) return true;
        store.outcome.patch(key, {
          ...(action === 'link' && changed !== null ? { linkChanged: changed } : {}),
        });
        patchState(store, { tick: store.tick() + 1 });
        return true;
      } catch (error) {
        if (!isApiRequestError(error)) throw error;
        store.intent.settle(error.error);
        if (store.targetKey() !== key) return false;
        store.outcome.patch(
          key,
          action === 'link'
            ? {
                linkFailure: error.error,
                ...(error.error.kind === 'precondition_failed'
                  ? { reviewRequired: true, refusedVersionNo: pinnedNo }
                  : {}),
              }
            : { unlinkFailure: error.error },
        );
        // A stale expected version means the head and coverage moved: re-read both.
        if (error.error.kind === 'precondition_failed' || error.error.kind === 'conflict') {
          patchState(store, { tick: store.tick() + 1 });
          if (error.error.kind === 'precondition_failed' && !store.editor.dirty())
            store.editor.head.reload();
        }
        return false;
      } finally {
        store.outcome.patch(key, { linkBusy: false });
      }
    }
    return {
      reload(): void {
        patchState(store, { tick: store.tick() + 1 });
      },
      setStaleOnly(staleOnly: boolean): void {
        store.outcome.patch(store.targetKey(), { staleOnly });
      },
      nextCases(): void {
        const next = store.view()?.next_code;
        if (next == null) return;
        store.outcome.patch(store.targetKey(), {
          previousCodes: [...store.previousCodes(), store.afterCode() ?? ''],
          afterCode: next,
        });
      },
      previousCases(): void {
        const trail = store.previousCodes();
        if (trail.length === 0) return;
        store.outcome.patch(store.targetKey(), {
          previousCodes: trail.slice(0, -1),
          afterCode: trail[trail.length - 1] || null,
        });
      },
      /** Clears only the Add link dialog's refusal; an unlink refusal stays with its row. */
      dismissLinkFailure(): void {
        store.outcome.patch(store.targetKey(), { linkFailure: null });
      },
      /** The visitor has read the current version, so a link may pin it again. */
      markReviewed(): void {
        store.outcome.patch(store.targetKey(), { reviewRequired: false, refusedVersionNo: null });
      },
      dismissUnlinkFailure(): void {
        store.outcome.patch(store.targetKey(), { unlinkFailure: null });
      },
      /** Pins the requirement version the visitor saw to exactly one checklist item or manual case. */
      link(
        target: LinkTarget,
        expectedVersionId: string,
        expectedVersionNo: number | null = null,
      ): Promise<boolean> {
        const key = store.targetKey();
        const hasItem = !!target.checklistItemId;
        const hasCase = !!target.manualTestCaseId;
        if (hasItem === hasCase || !key) return Promise.resolve(false);
        const body = {
          expected_version_id: expectedVersionId,
          ...(target.checklistItemId ? { checklist_item_id: target.checklistItemId } : {}),
          ...(target.manualTestCaseId ? { manual_test_case_id: target.manualTestCaseId } : {}),
        };
        const send = async (projectId: string, id: string) => {
          const response = await store.data.createRequirementLink(
            projectId,
            id,
            body,
            store.intent.keyFor({ id, body }),
          );
          return response.changed;
        };
        return attempt(key, 'link', send, expectedVersionNo);
      },
      unlink(linkId: string): Promise<boolean> {
        const key = store.targetKey();
        if (!key) return Promise.resolve(false);
        return attempt(key, 'unlink', async (projectId, id) => {
          await store.data.deleteRequirementLink(
            projectId,
            id,
            linkId,
            store.intent.keyFor({ id, linkId }),
          );
          return null;
        });
      },
    };
  }),
);
