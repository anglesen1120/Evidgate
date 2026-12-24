// The access request form: its draft, one idempotency key per request the operator confirmed, and
// the server's answer. The typed reason lives only here, in memory, until it is sent or cleared.

import { inject } from '@angular/core';
import { patchState, signalStore, withMethods, withProps, withState } from '@ngrx/signals';
import { isApiRequestError } from '@web/core/http/api-error';

import { OperatorApi } from '../api/operator-api';
import { type Scope, USAGE_READ } from './grant-state';
import { type Draft, newDraft, requestBody, SCOPES } from './request-draft';
import { type RequestField, type RequestProblem, requestProblem } from './request-refusal';
import { type FiledGrant, readFiledGrantWire } from './tenant-wire';

interface State {
  readonly draft: Draft;
  /** Rises when the draft starts over, so the form drops what it showed about the old one. */
  readonly generation: number;
  readonly busy: boolean;
  readonly problem: RequestProblem | null;
  readonly filed: FiledGrant | null;
}

const EDITED: Readonly<Record<keyof Draft, RequestField>> = {
  orgId: 'org',
  scopes: 'scopes',
  projectIds: 'projects',
  reason: 'reason',
  expires: 'expires',
};

export const RequestStore = signalStore(
  withState<State>(() => ({
    draft: newDraft('', Date.now()),
    generation: 0,
    busy: false,
    problem: null,
    filed: null,
  })),
  withProps(() => ({
    _api: inject(OperatorApi),
    /** Keys of requests the server has not answered, by body; the same request keeps its key. */
    _keys: new Map<string, string>(),
  })),
  withMethods((store) => {
    const edit = (change: Partial<Draft>): void => {
      const problem = store.problem();
      const edited = new Set<string>(
        (Object.keys(change) as (keyof Draft)[]).map((key) => EDITED[key]),
      );
      // What the server said about an edited field no longer describes it.
      const fields = Object.fromEntries(
        Object.entries(problem?.fields ?? {}).filter(([field]) => !edited.has(field)),
      );
      patchState(store, {
        draft: { ...store.draft(), ...change },
        problem: problem && { ...problem, fields },
      });
    };

    return {
      /** A new form for `orgId`: nothing typed for another organization survives. */
      begin(orgId: string, scope?: Scope): void {
        patchState(store, {
          generation: store.generation() + 1,
          draft: newDraft(orgId, Date.now(), scope),
          busy: false,
          problem: null,
          filed: null,
        });
      },
      /** Asks for usage access on top of what the form already holds. */
      askUsage(orgId: string): void {
        const { scopes } = store.draft();
        edit({ orgId, scopes: scopes.includes(USAGE_READ) ? scopes : [USAGE_READ] });
      },
      edit,
      check(scope: Scope, on: boolean): void {
        const chosen = new Set(store.draft().scopes);
        if (on) chosen.add(scope);
        else chosen.delete(scope);
        edit({ scopes: SCOPES.filter((each) => chosen.has(each)) });
      },
      /** The filed grant, or `null` when nothing is known to be filed. */
      async submit(): Promise<FiledGrant | null> {
        if (store.busy()) return null;
        const generation = store.generation();
        const body = requestBody(store.draft());
        const request = JSON.stringify(body);
        const idempotencyKey = store._keys.get(request) ?? crypto.randomUUID();
        store._keys.set(request, idempotencyKey);
        patchState(store, { busy: true, problem: null, filed: null });
        try {
          const { value } = await store._api.call('POST', '/support-grants', readFiledGrantWire, {
            body,
            idempotencyKey,
          });
          store._keys.delete(request);
          // The form started over meanwhile: this answer belongs to the old one.
          if (generation !== store.generation()) return null;
          const draft = newDraft(body.org_id, Date.now());
          patchState(store, { busy: false, filed: value, draft, generation: generation + 1 });
          return value;
        } catch (failure) {
          if (!isApiRequestError(failure)) throw failure;
          const { error } = failure;
          // An answered refusal filed nothing; anything else may have, so the key is kept.
          if (error.status >= 400 && error.status < 500) store._keys.delete(request);
          if (generation !== store.generation() || error.kind === 'unauthenticated') return null;
          patchState(store, { busy: false, problem: requestProblem(error) });
          return null;
        }
      },
    };
  }),
);

export type RequestStore = InstanceType<typeof RequestStore>;
