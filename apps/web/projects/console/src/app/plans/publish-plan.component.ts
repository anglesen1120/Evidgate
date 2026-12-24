// Publishes a new revision of one plan, or the first revision of a new one. A revision changes no
// organization by itself, so it asks for no confirmation.

import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  type ElementRef,
  inject,
  Injector,
  viewChild,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSelectImports } from '@evidgate/ui/select';
import {
  createFormFeedback,
  FieldFeedbackComponent,
  FormErrorSummaryComponent,
} from '@web/shared/forms';

import { ReauthDialogComponent } from '../session/reauth-dialog.component';
import { CatalogStore } from './catalog.store';
import { codeProblem, type DraftField, labelProblem, limitProblem } from './plan-draft';

export const PUBLISH_TITLE_ID = 'publish-plan-title';
/** Not a plan code: a code starts with a letter. */
const NEW_PLAN = '+new';

@Component({
  selector: 'ops-publish-plan',
  imports: [
    FieldFeedbackComponent,
    FormErrorSummaryComponent,
    HlmButton,
    HlmCardImports,
    HlmInput,
    HlmLabel,
    HlmSelectImports,
    ReauthDialogComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  templateUrl: './publish-plan.component.html',
})
export class PublishPlanComponent {
  private readonly injector = inject(Injector);
  protected readonly store = inject(CatalogStore);
  private readonly button = viewChild.required<ElementRef<HTMLButtonElement>>('publish');
  private readonly form = viewChild.required<ElementRef<HTMLFormElement>>('form');

  protected readonly titleId = PUBLISH_TITLE_ID;
  protected readonly newPlan = NEW_PLAN;
  protected readonly choiceListLabel = $localize`:@@console.plans.choice-list:Plan to revise`;
  protected readonly creating = computed(() => this.store.target() === null);
  protected readonly compared = computed(() => this.store.conflict() !== null);
  protected readonly choices = computed(() => this.store.plans().map((plan) => plan.code));
  protected readonly choiceText = (code: string): string =>
    code === NEW_PLAN ? $localize`:@@console.plans.new-plan:New plan…` : code;

  private readonly inputs = [
    {
      name: 'code',
      numeric: false,
      id: 'plan-field-code',
      label: $localize`:@@console.plans.field-code:Plan code`,
      hint: $localize`:@@console.plans.hint-code:Lowercase letters, digits and -, starting with a letter. It cannot be changed later.`,
      error: (): string | null => {
        if (!this.creating()) return null;
        const code = this.store.draft().code;
        const taken = this.store.plans().some((plan) => plan.code === code);
        return this.store.refused().code ?? codeProblem(code, taken);
      },
    },
    {
      name: 'label',
      numeric: false,
      id: 'plan-field-label',
      label: $localize`:@@console.plans.field-label:Plan name`,
      hint: '',
      error: (): string | null =>
        this.store.refused().label ?? labelProblem(this.store.draft().label),
    },
    {
      name: 'results',
      numeric: true,
      id: 'plan-field-results',
      label: $localize`:@@console.plans.field-results:Results per month`,
      hint: '',
      error: (): string | null =>
        this.store.refused().limits ?? limitProblem(this.store.draft().results),
    },
    {
      name: 'aiCredit',
      numeric: true,
      id: 'plan-field-ai-credit',
      label: $localize`:@@console.plans.field-ai-credit:AI credit ceiling per month (micro-units)`,
      hint: '',
      error: (): string | null =>
        this.store.refused().limits ?? limitProblem(this.store.draft().aiCredit),
    },
  ] as const;

  protected readonly feedback = createFormFeedback(this.inputs);
  protected readonly rows = this.inputs.flatMap((input, index) => {
    const field = this.feedback.fields[index];
    return field ? [{ ...input, field }] : [];
  });

  protected choose(value: unknown): void {
    if (typeof value !== 'string') return;
    this.feedback.reset();
    this.store.choose(value === NEW_PLAN ? null : value);
  }

  protected edit(name: DraftField, event: Event): void {
    if (event.target instanceof HTMLInputElement) this.store.edit(name, event.target.value);
  }

  protected async submit(event: Event): Promise<void> {
    event.preventDefault();
    if (this.store.busy() || this.compared() || !this.feedback.submit()) return;
    await this.store.publish();
    // A field the server refused gets the focus, as one refused here gets the summary.
    if (Object.values(this.store.refused()).some(Boolean)) {
      afterNextRender(
        () =>
          this.form().nativeElement.querySelector<HTMLElement>('[aria-invalid="true"]')?.focus(),
        { injector: this.injector },
      );
    }
  }

  protected closeReauth(): void {
    this.store.closeReauth();
    afterNextRender(() => this.button().nativeElement.focus(), { injector: this.injector });
  }
}
