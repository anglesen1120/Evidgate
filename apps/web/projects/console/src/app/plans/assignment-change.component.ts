// This month's use under the organization's plan, and the confirmed move to another revision.

import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  type ElementRef,
  inject,
  Injector,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSelectImports } from '@evidgate/ui/select';
import { AbsoluteTimeComponent } from '@web/shared/time/absolute-time.component';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

import { SignInAgainComponent } from '../session/sign-in-again.component';
import { BannerComponent } from '../ui/banner.component';
import { CommandDialogComponent } from '../ui/command-dialog.component';
import { AssignmentStore } from './assignment.store';
import { CatalogStore } from './catalog.store';
import {
  leavesNothing,
  leftNow,
  leftUnder,
  limitUnder,
  METRICS,
  smallerPlan,
  usageOf,
} from './plan-limits';
import { METRIC_NAMES, NOT_AVAILABLE, planNumbers } from './plan-text';
import type { PlanRevision } from './plan-wire';

/** What the confirmation names, fixed when it opens. */
interface Ask {
  readonly plan: PlanRevision;
  readonly title: string;
  readonly body: string;
  readonly orgId: string;
  readonly current: string;
  readonly chosen: string;
  /** Said for a smaller plan, or one that leaves nothing: what happens to new and running work. */
  readonly warning: string | null;
  readonly rows: readonly {
    readonly name: string;
    /** This period's use against the ceiling the chosen plan would leave in force. */
    readonly detail: string;
    readonly before: string;
    readonly after: string;
  }[];
}

@Component({
  selector: 'ops-assignment-change',
  imports: [
    AbsoluteTimeComponent,
    BannerComponent,
    CommandDialogComponent,
    HlmButton,
    HlmLabel,
    HlmSelectImports,
    SignInAgainComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-5)' },
  templateUrl: './assignment-change.component.html',
})
export class AssignmentChangeComponent {
  private readonly injector = inject(Injector);
  private readonly catalog = inject(CatalogStore);
  protected readonly store = inject(AssignmentStore);
  readonly readRequested = output<void>();
  private readonly numbers = planNumbers();
  private readonly review = viewChild.required<ElementRef<HTMLButtonElement>>('review');

  protected readonly asking = signal<Ask | null>(null);
  protected readonly notAvailable = NOT_AVAILABLE;
  protected readonly planListLabel = $localize`:@@console.plans.plan-list:Plan revisions`;
  protected readonly planPlaceholder = $localize`:@@console.plans.plan-placeholder:Choose a plan`;
  protected readonly confirmLabel = $localize`:@@console.plans.confirm:Assign plan`;

  protected readonly revisionIds = computed(() => this.catalog.plans().map((plan) => plan.id));
  protected readonly revisionText = (id: string): string => {
    const plan = this.catalog.plans().find((entry) => entry.id === id);
    return plan ? this.named(plan.code, plan.revision) : '';
  };
  protected readonly chosen = computed(
    () => this.catalog.plans().find((plan) => plan.id === this.store.chosenId()) ?? null,
  );
  protected readonly isCurrent = computed(
    () => this.chosen()?.id === this.store.assignment()?.planRevisionId,
  );

  protected readonly view = computed(() => {
    const assignment = this.store.assignment();
    if (!assignment) return null;
    const { amount, limitInForce } = this.numbers;
    const results = usageOf(assignment.usage, 'results');
    const credit = usageOf(assignment.usage, 'ai_credit');
    return {
      period: assignment.period,
      plan: this.currentName(),
      since: assignment.effectiveAt,
      resultsUsed: amount(results?.used ?? 'unavailable'),
      resultsLeft: amount(leftNow(results)),
      resultsExhausted: leftNow(results) === 0,
      resultsLimit: limitInForce(results),
      creditUsed: amount(credit?.used ?? 'unavailable'),
      creditLeft: amount(leftNow(credit)),
      creditExhausted: leftNow(credit) === 0,
      creditLimit: limitInForce(credit),
    };
  });

  protected choose(value: unknown): void {
    if (typeof value === 'string') this.store.choose(value);
  }

  protected async open(): Promise<void> {
    const plan = this.chosen();
    if (!plan || this.isCurrent() || this.store.busy()) return;
    if (!(await this.store.confirmRecentSignIn())) return;
    const ask = this.askAbout(plan);
    if (ask) this.asking.set(ask);
  }

  protected confirm(): void {
    const ask = this.asking();
    this.dismiss();
    if (ask) void this.store.assign(ask.plan);
  }

  protected dismiss(): void {
    this.asking.set(null);
    afterNextRender(() => this.review().nativeElement.focus(), { injector: this.injector });
  }

  private named(code: string, revision: number): string {
    return $localize`:@@console.plans.revision-name:${escapeFormatChars(code)}:code: · revision ${revision}:revision:`;
  }

  private currentName(): string {
    const assignment = this.store.assignment();
    return assignment?.planCode != null && assignment.planRevision !== null
      ? this.named(assignment.planCode, assignment.planRevision)
      : $localize`:@@console.plans.not-assigned:Not assigned`;
  }

  /** `null` when the organization or its assignment left the screen while the session was read. */
  private askAbout(plan: PlanRevision): Ask | null {
    const orgId = this.store.orgId();
    const assignment = this.store.assignment();
    if (orgId === null || !assignment) return null;
    const { usage, period, assigned } = assignment;
    const { amount } = this.numbers;
    const smaller = assigned && smallerPlan(usage, plan);
    return {
      plan,
      title: smaller
        ? $localize`:@@console.plans.confirm-smaller:Assign a smaller plan?`
        : $localize`:@@console.plans.confirm-title:Assign this plan?`,
      warning:
        smaller || leavesNothing(usage, plan)
          ? $localize`:@@console.plans.confirm-refuses:Where nothing is left, new use is refused; there is no overage. Amounts already held for running work still settle.`
          : null,
      body: $localize`:@@console.plans.confirm-body:The new limits apply to the current period, ${period}:period:, from the moment you confirm. Nothing already recorded is changed.`,
      orgId: escapeFormatChars(orgId),
      current: this.currentName(),
      chosen: this.named(plan.code, plan.revision),
      rows: METRICS.map((metric) => {
        const line = usageOf(usage, metric);
        const used = amount(line?.used ?? 'unavailable');
        const limit = amount(limitUnder(line, plan, metric));
        return {
          name: METRIC_NAMES[metric],
          detail: $localize`:@@console.plans.effect-detail:${used}:used: used, new limit ${limit}:limit:`,
          before: amount(leftNow(line)),
          after: amount(leftUnder(line, plan, metric)),
        };
      }),
    };
  }
}
