import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { HlmAlertImports } from '@evidgate/ui/alert';
import { HlmButton } from '@evidgate/ui/button';
import { ENTRY_ACTIVE } from '../../../shell/nav/entry-active';
import type { OnboardingProgress } from '../data/onboarding-progress.service';

@Component({
  selector: 'app-onboarding-step-pending',
  imports: [HlmAlertImports, HlmButton, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section
      hlmAlert
      role="note"
      class="min-w-0 bg-muted text-foreground"
      data-testid="onboarding-step-pending"
    >
      <p hlmAlertTitle>{{ hasProject() ? summaryTitle : unavailable }}</p>
      <div hlmAlertDescription class="grid min-w-0 gap-(--eg-space-4)">
        <p class="m-0">{{ description() }}</p>
        @if (progress()?.sampleRun; as run) {
          <dl
            class="m-0 grid min-w-0 gap-(--eg-space-4) border-t border-border pt-(--eg-space-4) sm:grid-cols-2 [&>div]:min-w-0 [&_dt]:text-xs [&_dt]:text-muted-foreground [&_dd]:m-0 [&_dd]:mt-(--eg-space-1) [&_dd]:font-mono [&_dd]:text-sm [&_dd]:wrap-anywhere"
          >
            <div>
              <dt>{{ runLabel }}</dt>
              <dd>
                <bdi>{{ run.run_id }}</bdi>
              </dd>
            </div>
            @if (run.current_evidence_revision_id; as revision) {
              <div>
                <dt>{{ evidenceLabel }}</dt>
                <dd>
                  <bdi>{{ revision }}</bdi>
                </dd>
              </div>
            }
          </dl>
        }
        @if (runsLink(); as link) {
          <a
            hlmBtn
            [variant]="'outline'"
            class="h-auto max-w-full justify-self-start whitespace-normal"
            [routerLink]="link"
            data-testid="onboarding-pending-runs"
          >
            {{ runsLabel }}
          </a>
        }
      </div>
    </section>
  `,
})
export class StepPendingComponent {
  private readonly runsOpen = inject(ENTRY_ACTIVE)('runs');
  readonly progress = input<OnboardingProgress | null>(null);
  readonly orgId = input('');
  protected readonly hasProject = computed(() => this.progress()?.project != null);
  protected readonly runsLink = computed(() => {
    const progress = this.progress();
    return this.runsOpen && this.orgId() && progress?.project && progress.sampleRun
      ? ['/orgs', this.orgId(), 'projects', progress.project.id, 'runs']
      : null;
  });
  protected readonly description = computed(() => {
    if (!this.hasProject()) return this.retained;
    const run = this.progress()?.sampleRun;
    if (run === null || run === undefined) return this.nothingToCompare;
    if (run.current_evidence_revision_id) {
      return this.runsOpen ? this.recordedEvidence : this.recordedEvidenceOnly;
    }
    return this.runsOpen ? this.noEvidence : this.noEvidenceOnly;
  });
  protected readonly summaryTitle = $localize`:@@onboarding.pending.summary-title:Recorded setup progress`;
  protected readonly recordedEvidence = $localize`:@@onboarding.pending.recorded-evidence:The server has recorded an evidence revision for this run. Setup does not display a report comparison; open Runs to inspect the run and its evidence.`;
  protected readonly recordedEvidenceOnly = $localize`:@@onboarding.pending.recorded-evidence-only:The server has recorded an evidence revision for this run. Setup does not display a report comparison.`;
  protected readonly nothingToCompare = $localize`:@@onboarding.pending.no-run-compare:No run is recorded for this project yet, so there are no reports to compare. Sending results from CI is optional; you can finish setup without it.`;
  protected readonly noEvidence = $localize`:@@onboarding.pending.no-evidence:No evidence revision is recorded for this run yet. Setup does not display a report comparison; open Runs to check the run's progress.`;
  protected readonly noEvidenceOnly = $localize`:@@onboarding.pending.no-evidence-only:No evidence revision is recorded for this run yet. Setup does not display a report comparison.`;
  protected readonly runLabel = $localize`:@@onboarding.evidence.sample:Sample run ID`;
  protected readonly evidenceLabel = $localize`:@@onboarding.evidence.revision:Evidence revision ID`;
  protected readonly runsLabel = $localize`:@@onboarding.pending.open-runs:Open Runs`;
  protected readonly unavailable = $localize`:@@onboarding.pending.title:This step is not available yet`;
  protected readonly retained = $localize`:@@onboarding.pending.description:Your setup progress is read from the server. Viewing a step does not complete it.`;
}
