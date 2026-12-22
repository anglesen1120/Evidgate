import { computed, inject, Injectable } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, NavigationEnd, Router } from '@angular/router';
import { combineLatest, filter, map, of, startWith, switchMap } from 'rxjs';
import { SessionStore } from '../../../core/session/session.store';
import {
  REQUIREMENTS_READ,
  REQUIREMENTS_WRITE,
  requirementPanel,
  sameRequirementScope,
  type RequirementPanel,
  type RequirementScope,
} from './requirements.model';

export type RequirementsMode = 'browse' | 'new' | 'selected';
interface ChildState {
  readonly id: string | null;
  readonly isNew: boolean;
}

/** The URL and session facts the workspace stores read; one instance per page. */
@Injectable()
export class RequirementsRoute {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly session = inject(SessionStore);
  // The page owns the parent route; the selected id lives on whichever child route is active.
  private readonly child = toSignal(
    this.router.events.pipe(
      filter((event) => event instanceof NavigationEnd),
      startWith(null),
      switchMap(() => {
        const active = this.route.firstChild;
        if (!active) return of<ChildState>({ id: null, isNew: false });
        return combineLatest([active.paramMap, active.data]).pipe(
          map(([params, data]): ChildState => ({
            id: params.get('requirementId'),
            isNew: data['requirementMode'] === 'new',
          })),
        );
      }),
    ),
    { initialValue: { id: null, isNew: false } satisfies ChildState },
  );
  private readonly query = toSignal(this.route.queryParamMap, { requireSync: true });

  readonly requirementId = computed(() => this.child().id);
  readonly mode = computed<RequirementsMode>(() => {
    if (this.child().isNew) return 'new';
    return this.child().id ? 'selected' : 'browse';
  });
  readonly panel = computed<RequirementPanel>(() => requirementPanel(this.query().get('panel')));
  readonly parentId = computed(() => this.query().get('parent'));
  readonly canRead = computed(() => this.session.has(REQUIREMENTS_READ));
  readonly canWrite = computed(() => this.session.has(REQUIREMENTS_WRITE));
  readonly scope = computed<RequirementScope | undefined>(
    () => {
      const orgId = this.session.currentOrg()?.id;
      const projectId = this.session.currentProject()?.id;
      return orgId && projectId && this.canRead() ? { orgId, projectId } : undefined;
    },
    { equal: sameRequirementScope },
  );

  /** Router commands under the project's Authoring route; `null` until the scope is resolved. */
  commands(...rest: readonly string[]): readonly string[] | null {
    const scope = this.scope();
    return scope ? ['/orgs', scope.orgId, 'projects', scope.projectId, 'authoring', ...rest] : null;
  }
}
