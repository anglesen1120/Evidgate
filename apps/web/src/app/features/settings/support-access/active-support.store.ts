import { computed, effect, inject, linkedSignal, resource } from '@angular/core';
import type { SupportGrant } from '@evidgate/sdk';
import {
  patchState,
  signalStore,
  withHooks,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';
import { SupportGrantsDataService } from '../../../core/data/support-grants-data.service';
import { SessionStore } from '../../../core/session/session.store';
import { clampTimerDelay } from '../../../shared/time/timer-delay';

/**
 * The server ends every grant at most 72 hours after it was filed; the extra day covers a skewed
 * browser clock. An older grant cannot still be open.
 */
const GRANT_HORIZON_MS = 96 * 60 * 60 * 1000;
const PAGE_LIMIT = 200;

/** Pages arrive newest first, so the walk ends at the first grant too old to still be open. */
async function readRecent(
  data: SupportGrantsDataService,
  orgId: string,
  signal: AbortSignal,
): Promise<readonly SupportGrant[]> {
  const horizon = Date.now() - GRANT_HORIZON_MS;
  const grants: SupportGrant[] = [];
  const seen = new Set<string>();
  let cursor: string | undefined;
  for (;;) {
    const page = await data.list(orgId, { limit: PAGE_LIMIT, cursor }, signal);
    grants.push(...page.items);
    const oldest = page.items.at(-1);
    const next = page.next_cursor;
    if (!next || seen.has(next) || !oldest || Date.parse(oldest.created_at) < horizon)
      return grants;
    seen.add(next);
    cursor = next;
  }
}

/** The organization's own open support access: what the shell banner shows. */
export const ActiveSupportStore = signalStore(
  { providedIn: 'root' },
  withState({ started: false, revision: 0 }),
  withProps((store) => {
    const data = inject(SupportGrantsDataService);
    const session = inject(SessionStore);
    const orgId = computed(() => session.currentOrg()?.id ?? null);
    const scope = computed(() =>
      store.started() && session.has('support:read') ? (orgId() ?? undefined) : undefined,
    );
    // A new revision aborts a read in flight, which may predate the decision that asked for it.
    const request = computed(() => {
      const org = scope();
      return org === undefined ? undefined : { org, revision: store.revision() };
    });
    const read = resource({
      params: request,
      loader: ({ params, abortSignal }) => readRecent(data, params.org, abortSignal),
    });
    // A refresh or a failure keeps what was last read for this organization.
    const known = linkedSignal<
      { org: string | undefined; grants: readonly SupportGrant[] | undefined },
      readonly SupportGrant[]
    >({
      source: () => ({ org: scope(), grants: read.hasValue() ? read.value() : undefined }),
      computation: ({ org, grants }, previous) =>
        grants ?? (previous && previous.source.org === org ? previous.value : []),
    });
    const clock = linkedSignal(() => {
      known();
      return Date.now();
    });
    const active = computed(() => {
      const org = orgId();
      const at = clock();
      return known().filter(
        (grant) =>
          // Load-bearing: another organization's grant must never raise this one's banner.
          grant.org_id === org &&
          grant.state === 'approved' &&
          grant.revoked_at === null &&
          Date.parse(grant.expires_at) > at,
      );
    });
    return { orgId, active, _clock: clock };
  }),
  withMethods((store) => ({
    load(): void {
      patchState(store, { started: true });
    },
    /** A decision changed the grants. */
    reload(): void {
      patchState(store, (state) => ({ revision: state.revision + 1 }));
    },
  })),
  withHooks({
    onInit(store) {
      effect((onCleanup) => {
        // Read so a timer that fired a moment early is armed again.
        store._clock();
        const ends = store.active().map((grant) => Date.parse(grant.expires_at));
        if (ends.length === 0) return;
        const timer = setTimeout(
          () => store._clock.set(Date.now()),
          clampTimerDelay(Math.min(...ends) - Date.now()),
        );
        onCleanup(() => clearTimeout(timer));
      });
    },
  }),
);
