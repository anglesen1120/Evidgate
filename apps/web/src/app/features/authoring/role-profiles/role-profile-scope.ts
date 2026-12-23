import { computed, type Signal } from '@angular/core';

import { AI_READ } from '../ai-settings/ai-settings.model';

export interface ProfileScope {
  readonly org: string;
  readonly project: string;
}

interface ScopeSession {
  readonly currentOrg: () => { readonly id: string } | null | undefined;
  readonly currentProject: () => { readonly id: string } | null | undefined;
  readonly has: (code: typeof AI_READ) => boolean;
}

/** The project whose profiles may be read now; `undefined` without one or without the grant. */
export function profileScope(session: ScopeSession): Signal<ProfileScope | undefined> {
  return computed(
    () => {
      const org = session.currentOrg()?.id;
      const project = session.currentProject()?.id;
      return org && project && session.has(AI_READ) ? { org, project } : undefined;
    },
    { equal: (left, right) => left?.org === right?.org && left?.project === right?.project },
  );
}

export function aiSettingsLink(scope: ProfileScope): string[] {
  return ['/orgs', scope.org, 'projects', scope.project, 'ai-settings'];
}

export function roleProfilesLink(scope: ProfileScope, ...rest: string[]): string[] {
  return [...aiSettingsLink(scope), 'role-profiles', ...rest];
}
