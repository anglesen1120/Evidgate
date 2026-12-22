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
import { KeyedIntent } from './requirements-intent';
import {
  localRequirementError,
  RequirementsDataService,
} from '../../../core/data/requirements-data.service';
import { RequirementsRoute } from './requirements-route';
import { coverageHasUnknownResult, REQUIREMENTS_PAGE_SIZE } from './requirements.model';

export const COVERAGE_UNKNOWN_RESULT = 'coverage_result_shape_unknown';

export interface LinkTarget {
  readonly checklistItemId?: string;
  readonly manualTestCaseId?: string;
}

/** Links and coverage of the open requirement; unknown result shapes are refused, never counted. */
export const RequirementCoverageStore = signalStore(
  withState({
    afterCode: null as string | null,
    previousCodes: [] as readonly string[],
    staleOnly: false,
    linkBusy: false,
    linkFailure: null as ApiError | null,
    linkChanged: null as boolean | null,
    tick: 0,
  }),
  withProps(() => ({
    data: inject(RequirementsDataService),
    route: inject(RequirementsRoute),
    editor: inject(RequirementEditorStore),
    viewport: inject(NarrowMutationPolicy),
    intent: new KeyedIntent(),
  })),
  withProps((store) => {
    const target = computed(() => {
      const scope = store.route.scope();
      const id = store.route.requirementId();
      const panel = store.route.panel();
      const open = panel === 'links' || panel === 'coverage';
      return scope && id && open && store.route.mode() === 'selected'
        ? { scope, id, afterCode: store.afterCode(), tick: store.tick() }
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
      { id: string | undefined; value: RequirementCoverageResponse | undefined },
      RequirementCoverageResponse | undefined
    >({
      source: () => ({
        id: store.route.requirementId() ?? undefined,
        value: coverage.hasValue() ? coverage.value() : undefined,
      }),
      computation: (source, previous) =>
        source.value ?? (source.id === previous?.source.id ? previous?.value : undefined),
    });
    return { coverage, kept };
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
    async function mutate(
      run: (projectId: string, id: string) => Promise<unknown>,
    ): Promise<boolean> {
      const scope = store.route.scope();
      const id = store.route.requirementId();
      if (!scope || !id || !mayLink()) return false;
      patchState(store, { linkBusy: true, linkFailure: null, linkChanged: null });
      try {
        await run(scope.projectId, id);
        store.intent.settle(null);
        patchState(store, { tick: store.tick() + 1 });
        return true;
      } catch (error) {
        if (!isApiRequestError(error)) throw error;
        store.intent.settle(error.error);
        patchState(store, { linkFailure: error.error });
        // A stale expected version means the head moved: show the current coverage and head.
        if (error.error.kind === 'precondition_failed' || error.error.kind === 'conflict')
          patchState(store, { tick: store.tick() + 1 });
        return false;
      } finally {
        patchState(store, { linkBusy: false });
      }
    }
    return {
      reload(): void {
        patchState(store, { tick: store.tick() + 1 });
      },
      setStaleOnly(staleOnly: boolean): void {
        patchState(store, { staleOnly });
      },
      nextCases(): void {
        const next = store.view()?.next_code;
        if (next == null) return;
        patchState(store, {
          previousCodes: [...store.previousCodes(), store.afterCode() ?? ''],
          afterCode: next,
        });
      },
      previousCases(): void {
        const trail = store.previousCodes();
        if (trail.length === 0) return;
        patchState(store, {
          previousCodes: trail.slice(0, -1),
          afterCode: trail[trail.length - 1] || null,
        });
      },
      /** Pins the requirement version the visitor saw to exactly one checklist item or manual case. */
      link(target: LinkTarget, expectedVersionId: string): Promise<boolean> {
        const hasItem = !!target.checklistItemId;
        const hasCase = !!target.manualTestCaseId;
        if (hasItem === hasCase) return Promise.resolve(false);
        const body = {
          expected_version_id: expectedVersionId,
          ...(target.checklistItemId ? { checklist_item_id: target.checklistItemId } : {}),
          ...(target.manualTestCaseId ? { manual_test_case_id: target.manualTestCaseId } : {}),
        };
        return mutate(async (projectId, id) => {
          const response = await store.data.createRequirementLink(
            projectId,
            id,
            body,
            store.intent.keyFor({ id, body }),
          );
          patchState(store, { linkChanged: response.changed });
        });
      },
      unlink(linkId: string): Promise<boolean> {
        return mutate((projectId, id) =>
          store.data.deleteRequirementLink(
            projectId,
            id,
            linkId,
            store.intent.keyFor({ id, linkId }),
          ),
        );
      },
    };
  }),
);
