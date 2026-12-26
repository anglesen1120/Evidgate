import { computed, inject, resource, type Signal } from '@angular/core';
import { signalStore, withProps } from '@ngrx/signals';
import { AiCreditDataService } from '../../../core/data/ai-credit-data.service';
import { ManualRunsDataService } from '../../../core/data/manual-runs-data.service';
import { OnboardingDataService } from '../../../core/data/onboarding-data.service';
import { ProjectDashboardDataService } from '../../../core/data/project-dashboard-data.service';
import { SecretsDataService } from '../../../core/data/secrets-data.service';
import { SessionStore } from '../../../core/session/session.store';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { mapApiError } from '../../../core/http/error-mapper';

export interface DashboardRead<T> {
  readonly visible: Signal<boolean>;
  readonly loading: Signal<boolean>;
  readonly value: Signal<T | undefined>;
  readonly error: Signal<ApiError | null>;
  readonly reload: () => void;
}

const LATEST_MANUAL_RUNS = 5;

function widgetRead<T>(
  scope: () => string | undefined,
  loader: (id: string, signal: AbortSignal) => Promise<T>,
): DashboardRead<T> {
  const read = resource({
    params: scope,
    loader: ({ params, abortSignal }) => loader(params, abortSignal),
  });
  const error = computed(() => {
    const failure = read.error();
    if (failure === undefined) return null;
    return isApiRequestError(failure) ? failure.error : mapApiError({ status: 0, body: null });
  });
  return {
    visible: computed(() => scope() !== undefined && error()?.kind !== 'forbidden'),
    loading: computed(() => read.isLoading()),
    value: computed(() => (scope() !== undefined && read.hasValue() ? read.value() : undefined)),
    error,
    reload: () => {
      read.reload();
    },
  };
}

export const ProjectDashboardStore = signalStore(
  withProps(() => {
    const session = inject(SessionStore);
    const data = inject(ProjectDashboardDataService);
    const credit = inject(AiCreditDataService);
    const secrets = inject(SecretsDataService);
    const onboarding = inject(OnboardingDataService);
    const manualRuns = inject(ManualRunsDataService);
    const projectScope = (permission: string) => () =>
      session.currentOrg() && session.has(permission) ? session.currentProject()?.id : undefined;
    const orgScope = (permission: string) => () =>
      session.currentProject() && session.has(permission) ? session.currentOrg()?.id : undefined;
    return {
      runs: widgetRead(projectScope('run:read'), (id, signal) => data.runs(id, signal)),
      waivers: widgetRead(projectScope('policy:read'), (id, signal) => data.waivers(id, signal)),
      quarantine: widgetRead(projectScope('policy:read'), (id, signal) =>
        data.quarantine(id, signal),
      ),
      tree: widgetRead(projectScope('authoring:read'), (id, signal) => data.tree(id, signal)),
      cases: widgetRead(projectScope('authoring:read'), (id, signal) => data.cases(id, signal)),
      changes: widgetRead(projectScope('authoring:read'), (id, signal) => data.changes(id, signal)),
      /** The newest manual runs; the list answers newest first. */
      manualRuns: widgetRead(projectScope('authoring:read'), (id, signal) =>
        manualRuns.list(id, { limit: LATEST_MANUAL_RUNS }, signal),
      ),
      usage: widgetRead(orgScope('usage:read'), (id, signal) => data.usage(id, signal)),
      credit: widgetRead(orgScope('usage:read'), (id, signal) => credit.read(id, signal)),
      // One page of the contract's maximum size: the list is oldest first, so the newest tokens
      // are at its end.
      tokens: widgetRead(projectScope('ingest_token:read'), (id, signal) =>
        secrets.listIngestTokens(id, undefined, undefined, signal),
      ),
      /** `null` is "never activated"; the read answers it for a 404. */
      policy: widgetRead(projectScope('policy:read'), (id, signal) =>
        onboarding.readPolicyActivation(id, signal),
      ),
      audit: widgetRead(orgScope('audit:read'), (id, signal) => data.audit(id, signal)),
      decisionsVisible: computed(() => session.has('decision:read')),
    };
  }),
);
