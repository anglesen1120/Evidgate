import { computed, inject, Injectable } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute } from '@angular/router';
import { SessionStore } from '../../../core/session/session.store';
import { EDITOR_READ, EDITOR_WRITE } from '../editor/editor.model';

/** A release report shows the release decision, so the server also asks for this grant. */
const DECISION_READ = 'decision:read';

export interface ReportScopeFacts {
  readonly orgId: string;
  readonly projectId: string;
}

/** The URL and session facts the builder reads; one instance per page. */
@Injectable()
export class ReportBuilderRoute {
  private readonly session = inject(SessionStore);
  private readonly query = toSignal(inject(ActivatedRoute).queryParamMap, { requireSync: true });

  /** The job being followed; kept in the URL so a reload or a new sign-in resumes it. */
  readonly jobId = computed(() => this.query().get('job') || null);
  /** Set by the run page's report link; an empty value still asks for a run and is refused. */
  readonly manualRunId = computed(() => this.query().get('manual_run_id'));
  readonly canRead = computed(() => this.session.has(EDITOR_READ));
  readonly canWrite = computed(() => this.session.has(EDITOR_WRITE));
  readonly canReportRelease = computed(() => this.session.has(DECISION_READ));
  readonly scope = computed<ReportScopeFacts | undefined>(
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
