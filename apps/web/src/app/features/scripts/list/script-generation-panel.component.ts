import { ChangeDetectionStrategy, Component, inject, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';

import { ENTRY_ACTIVE } from '../../../shell/nav/entry-active';
import { GENERATION_COPY, SCRIPT_COMMANDS } from '../view/script-copy';

/** How the customer's own machine generates, pulls and checks scripts; commands as the CLI takes them. */
@Component({
  selector: 'app-script-generation-panel',
  imports: [HlmButton, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class: 'block min-w-0 rounded-lg border border-border bg-card p-(--eg-space-5)',
    'data-generation-panel': '',
  },
  template: `
    <h2 class="m-0 text-base font-semibold">{{ copy.title }}</h2>
    <p class="m-0 mt-(--eg-space-2) max-w-prose text-sm">{{ copy.intro }}</p>
    <p class="m-0 mt-(--eg-space-2) text-sm text-muted-foreground">
      {{ copy.projectId }}: <code class="wrap-anywhere">{{ projectId() }}</code>
    </p>
    <dl class="m-0 mt-(--eg-space-4) grid min-w-0 gap-(--eg-space-3) text-sm">
      @for (command of commands; track command.label) {
        <div class="min-w-0">
          <dt class="text-muted-foreground">{{ command.label }}</dt>
          <dd class="m-0">
            <code class="wrap-anywhere">{{ command.line }}</code>
          </dd>
        </div>
      }
    </dl>
    <p class="m-0 mt-(--eg-space-4) max-w-prose text-sm" data-seed-note>{{ copy.seed }}</p>
    <p class="m-0 mt-(--eg-space-2) max-w-prose text-sm">{{ copy.evidence }}</p>
    <p class="m-0 mt-(--eg-space-2) max-w-prose text-sm">{{ copy.delivery }}</p>
    @if (catalogOpen) {
      <a
        hlmBtn
        [variant]="'outline'"
        class="mt-(--eg-space-4) max-md:min-h-(--eg-control-touch)"
        [routerLink]="['/orgs', orgId(), 'projects', projectId(), 'catalog']"
        >{{ copy.catalog }}</a
      >
    }
  `,
})
export class ScriptGenerationPanelComponent {
  protected readonly catalogOpen = inject(ENTRY_ACTIVE)('catalog');

  readonly orgId = input.required<string>();
  readonly projectId = input.required<string>();

  protected readonly copy = GENERATION_COPY;
  protected readonly commands = [
    { label: GENERATION_COPY.generate, line: SCRIPT_COMMANDS.generate },
    { label: GENERATION_COPY.pull, line: SCRIPT_COMMANDS.pull },
    { label: GENERATION_COPY.verify, line: SCRIPT_COMMANDS.verify },
  ];
}
