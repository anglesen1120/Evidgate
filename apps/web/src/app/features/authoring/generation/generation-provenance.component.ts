// What produced a run, as the run row records it. Model and reference values are server or model
// text: plain text only, isolated for direction, wrapped, never linked.
import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import type { GenerationDetailDto } from '@evidgate/sdk';

import { creditDecimal } from '../../../shared/ui/authoring/credit-amount';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { HashChipComponent } from '../../../shared/ui/chips';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { GenerationFlowStore } from './generation-flow.store';
import { UNAVAILABLE_TEXT } from './generation-messages';
import { GenerationRequirementPinsComponent } from './generation-requirement-pins.component';
import { profileSourceLabel } from './generation-profile';

const REF_LABELS: Readonly<Record<string, string>> = {
  id: $localize`:@@authoring.generation.ref-id:ID`,
  profile_id: $localize`:@@authoring.generation.ref-profile-id:Profile ID`,
  version_no: $localize`:@@authoring.generation.ref-version:Version`,
  template_version: $localize`:@@authoring.generation.ref-template-version:Template version`,
  content_hash: $localize`:@@authoring.generation.ref-content-hash:Content hash`,
  source: $localize`:@@authoring.generation.ref-source:Source`,
  code: $localize`:@@authoring.generation.ref-code:Code`,
};

/** The role pin names its source in words, and its version is the one the run was pinned to. */
const PINNED_VERSION = $localize`:@@authoring.generation.ref-pinned-version:Pinned version`;

/** The two sources of an AI settings pin; any other text is shown as recorded. */
const SETTINGS_SOURCES: Readonly<Record<string, string>> = {
  saved: $localize`:@@authoring.generation.settings-source-saved:Saved project settings`,
  default_template: $localize`:@@authoring.generation.settings-source-default:Platform default template`,
};

/** One field per returned key, so nothing the run row recorded is hidden; hashes are chips. */
function refFields(ref: Readonly<Record<string, unknown>>, unavailable: string, rolePin = false) {
  return Object.entries(ref).map(([key, value]) => {
    const text = typeof value === 'string' ? value : JSON.stringify(value);
    return {
      key,
      label: rolePin && key === 'version_no' ? PINNED_VERSION : (REF_LABELS[key] ?? key),
      hash: key === 'content_hash' && typeof value === 'string',
      value:
        value === null
          ? unavailable
          : key === 'source'
            ? rolePin
              ? profileSourceLabel(text)
              : (SETTINGS_SOURCES[text] ?? text)
            : text,
    };
  });
}

@Component({
  selector: 'app-generation-provenance',
  imports: [
    AbsoluteTimeComponent,
    CopyableIdentifierComponent,
    GenerationRequirementPinsComponent,
    HashChipComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    <section aria-labelledby="generation-provenance-title" class="grid min-w-0 gap-(--eg-space-3)">
      <h3
        id="generation-provenance-title"
        class="m-0 text-base font-semibold"
        i18n="@@authoring.generation.provenance-title"
      >
        Run record
      </h3>
      <app-copyable-identifier [value]="detail().generation_id" [label]="runLabel" />
      @if (detail().requirements?.length) {
        <app-generation-requirement-pins [pins]="detail().requirements ?? []" />
      }
      <dl
        class="m-0 grid min-w-0 gap-(--eg-space-3) text-sm sm:grid-cols-2 lg:grid-cols-3 wrap-anywhere [&_dd]:m-0 [&_dt]:text-muted-foreground"
      >
        @for (row of rows(); track row.id) {
          <div [attr.data-provenance]="row.id">
            <dt>{{ row.label }}</dt>
            <dd>
              <bdi>{{ row.value }}</bdi>
            </dd>
          </div>
        }
        <div [attr.data-provenance]="'created'">
          <dt i18n="@@authoring.generation.created-at">Created</dt>
          <dd><app-absolute-time [value]="detail().created_at" /></dd>
        </div>
        <div [attr.data-provenance]="'started'">
          <dt i18n="@@authoring.generation.started-at">Started</dt>
          <dd><app-absolute-time [value]="detail().started_at" /></dd>
        </div>
        <div [attr.data-provenance]="'finished'">
          <dt i18n="@@authoring.generation.finished-at">Finished</dt>
          <dd><app-absolute-time [value]="detail().finished_at" /></dd>
        </div>
        <div [attr.data-provenance]="'input-hash'">
          <dt i18n="@@authoring.generation.input-hash">Input hash</dt>
          <dd><app-hash-chip [value]="detail().input_hash" /></dd>
        </div>
        @for (ref of refs(); track ref.id) {
          <div [attr.data-provenance]="ref.id">
            <dt>{{ ref.label }}</dt>
            <dd>
              @if (ref.fields.length === 0) {
                {{ unavailable() }}
              } @else {
                <ul class="m-0 grid list-none gap-(--eg-space-1) p-0">
                  @for (field of ref.fields; track field.key) {
                    <li class="flex min-w-0 flex-wrap items-center gap-x-(--eg-space-2)">
                      <span class="text-muted-foreground">{{ field.label }}:</span>
                      @if (field.hash) {
                        <app-hash-chip [value]="field.value" />
                      } @else {
                        <bdi>{{ field.value }}</bdi>
                      }
                    </li>
                  }
                </ul>
              }
            </dd>
          </div>
        }
      </dl>
    </section>
  `,
})
export class GenerationProvenanceComponent {
  private readonly flow = inject(GenerationFlowStore);

  readonly detail = input.required<GenerationDetailDto>();

  protected readonly runLabel = $localize`:@@authoring.generation.run-id:Run`;
  protected readonly unavailable = computed(() => UNAVAILABLE_TEXT[this.flow.locale()]);
  protected readonly refs = computed(() => {
    const detail = this.detail();
    const unavailable = this.unavailable();
    return [
      {
        id: 'settings',
        label: $localize`:@@authoring.generation.settings-ref:AI settings`,
        fields: refFields(detail.ai_settings_ref, unavailable),
      },
      {
        id: 'profile',
        label: $localize`:@@authoring.generation.profile-ref:Role profile`,
        fields: refFields(detail.role_profile_ref, unavailable, true),
      },
    ];
  });
  protected readonly rows = computed(() => {
    const detail = this.detail();
    const cost = detail.cost_micro;
    return [
      { id: 'model', label: $localize`:@@authoring.generation.model:Model`, value: detail.model },
      {
        id: 'model-tier',
        label: $localize`:@@authoring.generation.model-tier:Model tier`,
        value: detail.model_tier,
      },
      {
        id: 'prompt',
        label: $localize`:@@authoring.generation.prompt-version:Prompt version`,
        value: detail.prompt_version,
      },
      {
        id: 'schema',
        label: $localize`:@@authoring.generation.schema-version:Output schema version`,
        value: detail.output_schema_version,
      },
      {
        id: 'cost',
        label: $localize`:@@authoring.generation.cost-label-run:AI credits spent`,
        value: cost === null ? this.unavailable() : creditDecimal(cost),
      },
    ];
  });
}
