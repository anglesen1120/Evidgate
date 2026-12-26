// The saved requirements a checklist run reads. The server pins each one's current version when the
// run is created, so the version shown here is re-read before a send.
import { inject, Injector } from '@angular/core';
import {
  patchState,
  signalStoreFeature,
  type,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';
import type { RequirementDetailDto } from '@evidgate/sdk';

import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';

/** Re-reads in flight at once; a run names at most twenty requirements. */
const READS_AT_ONCE = 5;

export interface PickedRequirement {
  readonly id: string;
  readonly title: string;
  readonly versionNo: number;
  readonly featureNodeId: string | null;
}

/** A pick whose version moved since it was shown; `to` is null when it can no longer be read. */
export interface MovedRequirement {
  readonly id: string;
  readonly title: string;
  readonly from: number;
  readonly to: number | null;
}

/** The requirement a link asked for, while it is read or when it cannot be chosen. */
export interface LinkedRequirement {
  readonly id: string;
  readonly status: 'loading' | 'missing' | 'failed';
  readonly error: ApiError | null;
}

export interface RequirementPicksState {
  readonly requirements: readonly PickedRequirement[];
  readonly moved: readonly MovedRequirement[];
  readonly linked: LinkedRequirement | null;
}

export const NO_REQUIREMENT_PICKS: RequirementPicksState = {
  requirements: [],
  moved: [],
  linked: null,
};

export function pickOf(view: RequirementDetailDto): PickedRequirement {
  return {
    id: view.requirement_id,
    title: view.title,
    versionNo: view.head_version_no,
    featureNodeId: view.feature_node_id,
  };
}

/** The head of one requirement, or null when it is gone or was never readable here. */
export async function readRequirementHead(
  data: RequirementsDataService,
  projectId: string,
  id: string,
  signal: AbortSignal,
): Promise<RequirementDetailDto | null> {
  try {
    const { view } = await data.getRequirement(projectId, id, signal);
    return view.deleted_at === null ? view : null;
  } catch (error) {
    // A malformed id in a link is refused as invalid rather than as missing.
    const kind = isApiRequestError(error) ? error.error.kind : null;
    if (kind === 'not_found' || kind === 'validation') return null;
    throw error;
  }
}

export function withRequirementPicks() {
  return signalStoreFeature(
    { state: type<{ readonly projectId: string | null }>() },
    withState(NO_REQUIREMENT_PICKS),
    withProps(() => {
      const injector = inject(Injector);
      return {
        requirementReads: {
          // Resolved on first use: a run from text or a file never reads a requirement.
          data: () => injector.get(RequirementsDataService),
          link: new AbortController(),
        },
      };
    }),
    withMethods((store) => ({
      abortLink(): void {
        store.requirementReads.link.abort();
        store.requirementReads.link = new AbortController();
      },
      /** Reads the picks again, adopts and lists what differs; a failed read throws. */
      async rereadPicks(projectId: string, signal: AbortSignal): Promise<MovedRequirement[]> {
        const picks = store.requirements();
        const moved: MovedRequirement[] = [];
        for (let start = 0; start < picks.length; start += READS_AT_ONCE) {
          const batch = picks.slice(start, start + READS_AT_ONCE);
          const heads = await Promise.all(
            batch.map((pick) =>
              readRequirementHead(store.requirementReads.data(), projectId, pick.id, signal),
            ),
          );
          batch.forEach((pick, index) => {
            const to = heads[index]?.head_version_no ?? null;
            if (to === pick.versionNo) return;
            moved.push({ id: pick.id, title: pick.title, from: pick.versionNo, to });
          });
        }
        if (moved.length > 0 && !signal.aborted) {
          const versions = new Map(moved.map((row) => [row.id, row.to]));
          const requirements = store
            .requirements()
            .map((pick) => ({ ...pick, versionNo: versions.get(pick.id) ?? pick.versionNo }));
          patchState(store, { moved, requirements });
        }
        return moved;
      },
      /** Reads the requirement a link named; null leaves the reason in `linked`. */
      async readLinked(id: string): Promise<PickedRequirement | null> {
        const projectId = store.projectId();
        if (projectId === null) return null;
        store.requirementReads.link.abort();
        const controller = new AbortController();
        store.requirementReads.link = controller;
        patchState(store, { linked: { id, status: 'loading', error: null } });
        try {
          const data = store.requirementReads.data();
          const view = await readRequirementHead(data, projectId, id, controller.signal);
          if (controller.signal.aborted) return null;
          patchState(store, {
            linked: view === null ? { id, status: 'missing', error: null } : null,
          });
          return view === null ? null : pickOf(view);
        } catch (error) {
          if (controller.signal.aborted) return null;
          if (!isApiRequestError(error)) throw error;
          patchState(store, { linked: { id, status: 'failed', error: error.error } });
          return null;
        }
      },
    })),
  );
}
