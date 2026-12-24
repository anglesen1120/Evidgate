// The URL and session facts the manual-run screens read; one instance per page. The list and
// create pages read `scope` and `commands`, the run page reads `case` and `view`.
import { computed, inject, Injectable } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute } from '@angular/router';
import { SessionStore } from '../../../core/session/session.store';
import {
  ARTIFACT_READ,
  AUTHORING_READ,
  AUTHORING_WRITE,
  MANUAL_RUN_WRITE,
} from './manual-run.model';

export interface ManualRunsScopeFacts {
  readonly orgId: string;
  readonly projectId: string;
}

/** The run page's query view: the cases tab, or the summary tab. */
export type ManualRunView = 'cases' | 'summary';

@Injectable()
export class ManualRunsRoute {
  private readonly session = inject(SessionStore);
  private readonly params = toSignal(inject(ActivatedRoute).paramMap, { requireSync: true });
  private readonly query = toSignal(inject(ActivatedRoute).queryParamMap, { requireSync: true });

  /** The run being read; null on the list and create routes. */
  readonly manualRunId = computed(() => this.params().get('manualRunId') || null);

  /** `case=<position>`, a positive integer; null when absent or malformed. */
  readonly case = computed(() => {
    const raw = this.query().get('case');
    if (raw === null || !/^\d+$/.test(raw)) return null;
    const position = Number(raw);
    return Number.isSafeInteger(position) && position >= 1 ? position : null;
  });

  /** `view=summary` opens the Summary tab; anything else is the Cases tab. */
  readonly view = computed<ManualRunView>(() =>
    this.query().get('view') === 'summary' ? 'summary' : 'cases',
  );

  readonly canRead = computed(() => this.session.has(AUTHORING_READ));
  readonly canWrite = computed(() => this.session.has(MANUAL_RUN_WRITE));
  /** The report builder needs `authoring:write`; a report action only shows with it. */
  readonly canReport = computed(() => this.session.has(AUTHORING_WRITE));
  readonly canDownload = computed(() => this.session.has(ARTIFACT_READ));

  readonly scope = computed<ManualRunsScopeFacts | undefined>(
    () => {
      const orgId = this.session.currentOrg()?.id;
      const projectId = this.session.currentProject()?.id;
      return orgId && projectId && this.canRead() ? { orgId, projectId } : undefined;
    },
    { equal: (a, b) => a?.orgId === b?.orgId && a?.projectId === b?.projectId },
  );

  /** Router commands under the project's Authoring route; `null` until the scope is resolved. */
  commands(...rest: readonly string[]): readonly string[] | null {
    const scope = this.scope();
    return scope ? ['/orgs', scope.orgId, 'projects', scope.projectId, 'authoring', ...rest] : null;
  }
}
