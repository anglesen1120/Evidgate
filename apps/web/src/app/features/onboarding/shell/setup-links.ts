// Where the wizard leads out of itself. A destination closed in this build is not offered, because
// a link to it would end on Not found.

import { type Signal, computed, inject } from '@angular/core';

import { ENTRY_ACTIVE } from '../../../shell/nav/entry-active';

export interface SetupLinks {
  /** The finished setup's `Open project`; `null` until then. */
  readonly completion: Signal<readonly string[] | null>;
  /** The finished setup's other destinations. */
  readonly extras: Signal<
    readonly { readonly entry: string; readonly label: string; readonly link: string[] }[]
  >;
  /** The way out of an unfinished setup, to the project's overview. */
  readonly wayOut: Signal<readonly string[] | null>;
  readonly openProjectLabel: string;
  readonly overviewLabel: string;
}

/** Must be called in an injection context. */
export function setupLinks(scope: {
  readonly orgId: Signal<string>;
  readonly projectId: Signal<string | null>;
  /** True on the last step of a finished setup. */
  readonly finished: Signal<boolean>;
}): SetupLinks {
  const entryActive = inject(ENTRY_ACTIVE);
  const project = computed(() => {
    const id = scope.projectId();
    return id === null ? null : ['/orgs', scope.orgId(), 'projects', id];
  });
  const overview = computed(() => {
    const base = project();
    return base === null ? null : [...base, 'overview'];
  });
  const destinations = [
    { entry: 'runs', label: $localize`:@@onboarding.shell.open-runs:Open runs` },
    {
      entry: 'catalog',
      label: $localize`:@@onboarding.shell.open-catalog:Open test catalog`,
    },
  ].filter(({ entry }) => entryActive(entry));
  return {
    completion: computed(() => (scope.finished() ? overview() : null)),
    extras: computed(() => {
      const base = project();
      return base === null || !scope.finished()
        ? []
        : destinations.map((to) => ({ ...to, link: [...base, to.entry] }));
    }),
    wayOut: computed(() => (scope.finished() ? null : overview())),
    openProjectLabel: $localize`:@@onboarding.shell.open-project:Open project`,
    overviewLabel: $localize`:@@onboarding.shell.project-overview:Project overview`,
  };
}
