// The in-page links between the authoring screens that share one project scope.

import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { MANUAL_RUN_COPY } from '../manual-runs/manual-runs.copy';
import { REPORT_HISTORY_COPY } from './report-history.copy';

export type AuthoringSection = 'tree' | 'requirements' | 'reports' | 'manual-runs';

const SECTIONS: readonly {
  readonly id: AuthoringSection;
  readonly path: readonly string[];
  readonly label: string;
}[] = [
  { id: 'tree', path: [], label: $localize`:@@shell.nav.authoring:Feature tree` },
  {
    id: 'requirements',
    path: ['requirements'],
    label: $localize`:@@authoring.requirements.page.title:Requirements`,
  },
  { id: 'reports', path: ['reports'], label: REPORT_HISTORY_COPY.title },
  { id: 'manual-runs', path: ['manual-runs'], label: MANUAL_RUN_COPY.manualRuns },
];

@Component({
  selector: 'app-authoring-section-nav',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    @if (links(); as items) {
      <nav [attr.aria-label]="label" class="flex min-w-0 flex-wrap gap-(--eg-space-4) text-sm">
        @for (link of items; track link.id) {
          <a
            [routerLink]="link.commands"
            [attr.aria-current]="link.id === current() ? 'page' : null"
            [class.font-medium]="link.id === current()"
            class="inline-flex items-center text-primary underline-offset-4 hover:underline max-xl:min-h-(--eg-control-touch) pointer-coarse:min-h-(--eg-control-touch)"
            >{{ link.label }}</a
          >
        }
      </nav>
    }
  `,
})
export class AuthoringSectionNavComponent {
  readonly current = input.required<AuthoringSection>();
  /** Router commands of the project's Authoring route; `null` until the scope is resolved. */
  readonly base = input.required<readonly string[] | null>();

  protected readonly label = $localize`:@@authoring.requirements.a11y.navigation:Authoring workspace navigation`;
  protected readonly links = computed(() => {
    const base = this.base();
    return (
      base && SECTIONS.map((section) => ({ ...section, commands: [...base, ...section.path] }))
    );
  });
}
