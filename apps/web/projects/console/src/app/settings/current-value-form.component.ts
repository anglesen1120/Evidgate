import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import {
  createFormFeedback,
  FieldFeedbackComponent,
  FormErrorSummaryComponent,
} from '@web/shared/forms';

import type { SettingsField } from './settings-group';
import { SettingsStore } from './settings.store';

export function fieldId(field: SettingsField): string {
  return `settings-field-${field.name}`;
}

@Component({
  selector: 'ops-current-value-form',
  imports: [
    FieldFeedbackComponent,
    FormErrorSummaryComponent,
    HlmButton,
    HlmCardImports,
    HlmInput,
    HlmLabel,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    <section hlmCard aria-labelledby="current-value-title">
      <div hlmCardHeader class="border-b border-border">
        <h2 hlmCardTitle id="current-value-title" i18n="@@console.settings.current">
          Current value
        </h2>
      </div>
      <div hlmCardContent>
        <form class="grid gap-(--eg-space-5)" novalidate (submit)="submit($event)">
          @if (feedback.summary().length > 0) {
            <app-form-error-summary [summaryId]="'settings-errors'" [feedback]="feedback" />
          }
          @for (entry of fields; track entry.field.name) {
            <div class="grid gap-(--eg-space-3)">
              <label hlmLabel [for]="entry.feedback.id">{{ entry.field.label }}</label>
              <input
                hlmInput
                type="number"
                [attr.inputmode]="'numeric'"
                class="min-h-(--eg-control-touch) w-full"
                [id]="entry.feedback.id"
                [name]="entry.field.name"
                [min]="entry.field.min"
                [max]="entry.field.max"
                [value]="store.draft()[entry.field.name]"
                [forceInvalid]="entry.feedback.invalid()"
                [attr.aria-invalid]="entry.feedback.ariaInvalid()"
                [aria-describedby]="entry.feedback.describedBy()"
                (input)="edit(entry.field.name, $event)"
                (blur)="entry.feedback.blur()"
              />
              <app-field-feedback [field]="entry.feedback" />
              <p class="m-0 text-xs text-muted-foreground" [id]="entry.feedback.hintId">
                {{ entry.field.hint }}
              </p>
            </div>
          }
          <p class="m-0 text-xs text-muted-foreground" i18n="@@console.settings.no-secret">
            This group has no secret slot.
          </p>
          <div class="flex flex-wrap justify-end">
            <button
              type="submit"
              hlmBtn
              class="min-h-(--eg-control-touch)"
              [disabled]="store.blocked()"
              [attr.aria-busy]="store.publishing()"
              [attr.aria-disabled]="store.publishing() || store.blocked()"
              i18n="@@console.settings.publish"
            >
              Publish new revision
            </button>
          </div>
        </form>
      </div>
    </section>
  `,
})
export class CurrentValueFormComponent {
  protected readonly store = inject(SettingsStore);
  protected readonly feedback = createFormFeedback(
    this.store.group.fields.map((field) => ({
      id: fieldId(field),
      label: field.label,
      hint: field.hint,
      error: () => this.problem(field),
    })),
  );
  protected readonly fields = this.store.group.fields.flatMap((field, index) => {
    const feedback = this.feedback.fields[index];
    return feedback === undefined ? [] : [{ field, feedback }];
  });

  protected edit(name: string, event: Event): void {
    const { target } = event;
    if (target instanceof HTMLInputElement) this.store.edit(name, target.value);
  }

  protected submit(event: Event): void {
    event.preventDefault();
    // A server refusal of the last attempt must not block this one.
    this.store.clearFailure();
    if (this.feedback.submit()) void this.store.publish();
  }

  private problem(field: SettingsField): string | null {
    const text = this.store.draft()[field.name] ?? '';
    const inRange = /^\d+$/.test(text) && Number(text) >= field.min && Number(text) <= field.max;
    const refused = this.store.failure()?.fields.includes(field.name) ?? false;
    return inRange && !refused ? null : field.invalid;
  }
}
