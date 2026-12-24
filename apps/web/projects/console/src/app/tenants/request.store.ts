// The access request form: its draft, one idempotency key per request the operator confirmed, and
// the server's answer. The typed reason lives only here, in memory, until it is sent or cleared.

import { inject } from '@angular/core';
import { patchState, signalStore, withMethods, withProps, withState } from '@ngrx/signals';
import { isApiRequestError } from '@web/core/http/api-error';

import { OperatorApi } from '../api/operator-api';
import { type Scope, USAGE_READ } from './grant-state';
import { GrantsStore } from './grants.store';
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

/** Refusals given before the server looks a key up. */
const BEFORE_THE_KEY: ReadonlySet<number> = new Set([401, 403, 429]);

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
    _grants: inject(GrantsStore),
    /** The organization the form was last started for, and the scope this visit starts with. */
    _start: { orgId: '', scope: undefined as Scope | undefined },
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
      begin(orgId: string): void {
        store._start.orgId = orgId;
        patchState(store, {
          generation: store.generation() + 1,
          draft: newDraft(orgId, Date.now(), store._start.scope),
          busy: false,
          problem: null,
          filed: null,
        });
      },
      /** Every new draft of this visit starts with `scope` ticked, as this one does from now. */
      preset(scope: Scope): void {
        store._start.scope = scope;
        edit({ scopes: [scope] });
      },
      /**
       * Turns the form to `orgId`'s usage: scopes become usage:read alone, unless it is already
       * among them. The reason and the expiry stay.
       */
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
      /**
       * Sends the draft. The form can start over before the answer: it is then left alone, and the
       * request still reaches the operator's list.
       */
      async submit(): Promise<void> {
        if (store.busy()) return;
        const generation = store.generation();
        const body = requestBody(store.draft());
        const request = JSON.stringify(body);
        // A key still held means this body went out before and was never settled.
        const resent = store._keys.has(request);
        const idempotencyKey = store._keys.get(request) ?? crypto.randomUUID();
        store._keys.set(request, idempotencyKey);
        patchState(store, { busy: true, problem: null, filed: null });
        try {
          const { value } = await store._api.call('POST', '/support-grants', readFiledGrantWire, {
            body,
            idempotencyKey,
          });
          store._keys.delete(request);
          if (generation === store.generation()) {
            const draft = newDraft(body.org_id, Date.now(), store._start.scope);
            patchState(store, { busy: false, filed: value, draft, generation: generation + 1 });
          } else if (['', body.org_id].includes(store._start.orgId)) {
            // Another organization's screen is not told about this one's request.
            patchState(store, { filed: value });
          }
          void store._grants.filed(value.id);
        } catch (failure) {
          if (!isApiRequestError(failure)) throw failure;
          const { error } = failure;
          // Only an answered refusal says nothing was filed. One given before the key is looked up
          // says nothing about an earlier send of the same body.
          const unconfirmed =
            error.status < 400 ||
            error.status >= 500 ||
            (resent && BEFORE_THE_KEY.has(error.status));
          if (!unconfirmed) store._keys.delete(request);
          if (error.kind === 'unauthenticated') return;
          if (generation !== store.generation()) {
            void store._grants.load();
            return;
          }
          const problem = requestProblem(error, unconfirmed);
          patchState(store, { busy: false, problem });
          // A refusal pinned on a field filed nothing; otherwise the list says what is there.
          if (Object.keys(problem.fields).length === 0) void store._grants.load();
        }
      },
    };
  }),
);

export type RequestStore = InstanceType<typeof RequestStore>;
