import { computed, linkedSignal, type Signal } from '@angular/core';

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

/**
 * The project an editor was opened in. A scope guard publishes the destination (or nothing) before
 * the leave question is asked, so it is released only by the loss of the read grant there, or by
 * a new route address: the router reuses this editor between two projects' creation pages.
 */
export function openedScope(
  published: Signal<ProfileScope | undefined>,
  address: Signal<string>,
  session: ScopeSession,
): Signal<ProfileScope | undefined> {
  const retained = linkedSignal<
    { published: ProfileScope | undefined; address: string },
    ProfileScope | undefined
  >({
    source: () => ({ published: published(), address: address() }),
    computation: (now, previous) =>
      previous?.value && previous.source.address === now.address ? previous.value : now.published,
  });
  return computed(() => {
    const opened = retained();
    if (!opened) return undefined;
    const withdrawn =
      session.currentOrg()?.id === opened.org &&
      session.currentProject()?.id === opened.project &&
      !session.has(AI_READ);
    return withdrawn ? undefined : opened;
  });
}

export function aiSettingsLink(scope: ProfileScope): string[] {
  return ['/orgs', scope.org, 'projects', scope.project, 'ai-settings'];
}

export function roleProfilesLink(scope: ProfileScope, ...rest: string[]): string[] {
  return [...aiSettingsLink(scope), 'role-profiles', ...rest];
}
