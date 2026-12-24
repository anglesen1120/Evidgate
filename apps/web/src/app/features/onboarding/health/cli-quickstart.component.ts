import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import type { IngestTokenView } from '@evidgate/sdk';
import { HlmCardImports } from '@evidgate/ui/card';

import cliManifest from '../../../../../../../packages/cli/package.json';
import { CommandSnippetComponent } from '../command-snippet.component';

interface QuickstartInput {
  projectRef: string | null;
  token: Pick<IngestTokenView, 'name' | 'prefix'> | null;
}

// Metadata only: deliberately pick individual fields rather than serializing credentials.
// Control and bidi characters are dropped from shell data (a newline would end the line inside
// the quotes) and flattened in comments (whoever pastes them should not run an escape sequence).
const UNSAFE_TEXT = /[\p{Cc}\p{Cf}\u2028\u2029]/gu;

function shellQuote(value: string): string {
  return `'${value.replace(UNSAFE_TEXT, '').replace(/'/g, `'"'"'`)}'`;
}

function comment(value: string): string {
  return value.replace(UNSAFE_TEXT, ' ');
}

export function buildQuickstartSnippet({ projectRef, token }: QuickstartInput): string {
  const project = shellQuote(projectRef ?? '<project-slug>');
  const lines = [
    `# ${$localize`:@@onboarding.quickstart.variables:Set EVIDGATE_API_URL and EVIDGATE_PROJECT as non-secret CI variables.`}`,
    `export EVIDGATE_API_URL='<your-evidgate-api-url>'`,
    `export EVIDGATE_PROJECT=${project}`,
    '',
  ];

  if (token) {
    const name = comment(token.name);
    const prefix = comment(token.prefix);
    lines.push(
      `# ${$localize`:@@onboarding.quickstart.token-reference:Ingest token: ${name}:TOKEN_NAME: (prefix: ${prefix}:TOKEN_PREFIX:).`}`,
      `# ${$localize`:@@onboarding.quickstart.token-injection:Inject EVIDGATE_INGEST_TOKEN from your CI masked secret store. Never paste its value here.`}`,
    );
  } else {
    lines.push(
      `# ${$localize`:@@onboarding.quickstart.create-token:Create an ingest token first, then inject EVIDGATE_INGEST_TOKEN from your CI masked secret store.`}`,
    );
  }

  lines.push('', `npx --yes --package @evidgate/cli@${cliManifest.version} -- evidgate auth login`);
  return lines.join('\n');
}

let nextQuickstartId = 0;

@Component({
  selector: 'app-cli-quickstart',
  imports: [HlmCardImports, CommandSnippetComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { 'data-testid': 'cli-quickstart', class: 'block min-w-0' },
  template: `
    <section
      hlmCard
      class="min-w-0 gap-(--eg-space-4) p-(--eg-space-5) md:p-(--eg-space-6)"
      [attr.aria-labelledby]="headingId"
    >
      <header class="grid min-w-0 gap-(--eg-space-2) border-b border-border pb-(--eg-space-4)">
        <h4 hlmCardTitle [size]="subsectionHeadingSize" class="m-0" [id]="headingId">
          {{ heading }}
        </h4>
        <p hlmCardDescription class="m-0 text-sm" [id]="hintId">{{ hint }}</p>
      </header>
      <app-command-snippet
        [testId]="'cli-quickstart'"
        [snippet]="snippet()"
        [copyLabel]="copyLabel"
        [copiedMessage]="copiedMessage"
        [failedMessage]="failedMessage"
        [labelledBy]="headingId"
        [describedBy]="hintId"
      />
    </section>
  `,
})
export class CliQuickstartComponent {
  readonly projectRef = input<string | null>(null);
  readonly token = input<QuickstartInput['token']>(null);

  protected readonly subsectionHeadingSize = 'subsection' as const;
  protected readonly heading = $localize`:@@onboarding.quickstart.title:CLI quickstart`;
  protected readonly hint = $localize`:@@onboarding.quickstart.hint:Replace the API URL placeholder with your API root, without /v1. Run these commands with your CI variables and credentials injected. This snippet contains metadata only, not credentials.`;
  protected readonly copyLabel = $localize`:@@onboarding.quickstart.copy:Copy CLI quickstart commands`;
  protected readonly copiedMessage = $localize`:@@onboarding.quickstart.copied:CLI quickstart commands copied.`;
  protected readonly failedMessage = $localize`:@@onboarding.quickstart.copy-failed:Copy was unavailable. Select the commands above and copy them manually.`;
  protected readonly headingId = `cli-quickstart-heading-${++nextQuickstartId}`;
  protected readonly hintId = `${this.headingId}-hint`;
  protected readonly snippet = computed(() =>
    buildQuickstartSnippet({
      projectRef: this.projectRef(),
      token: this.token(),
    }),
  );
}
