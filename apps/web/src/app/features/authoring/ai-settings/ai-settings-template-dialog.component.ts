import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import type { AiSettingsDocument, AiSettingsTemplateView } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import { HlmIcon } from '@evidgate/ui/icon';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { FIELDS, textOf } from './ai-settings.model';

@Component({
  selector: 'app-ai-settings-template-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HlmButton, HlmDialogImports, HlmIcon, InlineFeedbackComponent],
  template: `
    <hlm-dialog
      [state]="template() ? 'open' : 'closed'"
      [autoFocus]="'[data-ai-template-cancel]'"
      [restoreFocus]="false"
      (closed)="closed.emit()"
      (stateChanged)="$event === 'closed' && dismissed.emit()"
    >
      <hlm-dialog-content *hlmDialogPortal [size]="'lg'">
        <header hlmDialogHeader>
          <hlm-icon
            hlmDialogStatusIcon
            [name]="'lucideInfo'"
            class="size-(--eg-space-6) text-(--eg-info-fg)"
          />
          <h2 hlmDialogTitle i18n="@@authoring.ai-settings.preview-title">
            Preview template replacement
          </h2>
          @if (template(); as template) {
            <p hlmDialogSubject>
              {{ template.name }} · {{ template.locale }} · {{ template.version }}
            </p>
          }
          <p hlmDialogDescription i18n="@@authoring.ai-settings.preview-description">
            Replace every guidance field in the draft only. Nothing is saved until Save new version.
          </p>
        </header>
        <div class="grid min-h-0 gap-(--eg-space-4) p-(--eg-space-2)">
          @if (dirty()) {
            <app-inline-feedback
              data-ai-template-dirty
              [tone]="'warning'"
              [announcement]="'off'"
              title="Your unsaved edits will be replaced."
              i18n-title="@@authoring.ai-settings.template-dirty"
            />
          }
          @if (template(); as template) {
            <dl class="hlm-field-grid">
              @for (field of fields; track field.key) {
                <div class="hlm-field-wide">
                  <dt class="font-semibold">{{ field.label }}</dt>
                  <dd class="m-0 grid min-w-0 gap-3 whitespace-pre-wrap md:grid-cols-2">
                    <div>
                      <span i18n="@@authoring.ai-settings.before">Before</span>
                      <p>{{ current(field.key) }}</p>
                    </div>
                    <div>
                      <span i18n="@@authoring.ai-settings.after">After</span>
                      <p>{{ textOf(template.settings, field.key) }}</p>
                    </div>
                  </dd>
                </div>
              }
              <div class="hlm-field-wide">
                <dt i18n="@@authoring.ai-settings.languages">Output languages</dt>
                <dd class="m-0 grid min-w-0 gap-3 md:grid-cols-2">
                  <div data-ai-languages-before>
                    <span i18n="@@authoring.ai-settings.before">Before</span>
                    <p>{{ draft()?.languages?.join(', ') }}</p>
                  </div>
                  <div data-ai-languages-after>
                    <span i18n="@@authoring.ai-settings.after">After</span>
                    <p>{{ template.settings.languages.join(', ') }}</p>
                  </div>
                </dd>
              </div>
            </dl>
          }
        </div>
        <footer hlmDialogFooter>
          <button
            hlmBtn
            [variant]="'outline'"
            type="button"
            hlmDialogClose
            data-ai-template-cancel
            i18n="@@authoring.ai-settings.cancel"
          >
            Cancel
          </button>
          <button
            hlmBtn
            type="button"
            (click)="replace.emit()"
            i18n="@@authoring.ai-settings.replace"
          >
            Replace draft
          </button>
        </footer>
      </hlm-dialog-content>
    </hlm-dialog>
  `,
})
export class AiSettingsTemplateDialogComponent {
  readonly template = input.required<AiSettingsTemplateView | null>();
  readonly draft = input.required<AiSettingsDocument | undefined>();
  readonly dirty = input.required<boolean>();
  readonly closed = output<void>();
  readonly dismissed = output<void>();
  readonly replace = output<void>();
  protected readonly fields = FIELDS.filter((field) => field.key !== 'reason');
  protected readonly textOf = textOf;

  protected current(key: (typeof FIELDS)[number]['key']): string {
    const draft = this.draft();
    return draft && key !== 'reason' ? textOf(draft, key) : '';
  }
}
