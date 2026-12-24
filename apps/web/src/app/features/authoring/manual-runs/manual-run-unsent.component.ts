import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { MANUAL_RUN_STATUS_LABELS } from './manual-runs.copy';
import { RUN_UNSENT_COPY, unsentCaseTitle } from './manual-run.copy';
import type { UnsentItem } from './manual-run.model';

/**
 * What a concurrent close left unsaved: the chosen status, the note (selectable, to copy out) and
 * the file names. It only reads; nothing here can send.
 */
@Component({
  selector: 'app-manual-run-unsent',
  template: `
    <h2 class="m-0 text-base font-semibold">{{ copy.title }}</h2>
    <ul class="m-0 grid min-w-0 list-none gap-(--eg-space-3) p-0">
      @for (row of rows(); track row.item.runCaseId) {
        <li class="grid min-w-0 gap-(--eg-space-2)" data-unsent-case>
          <p class="m-0 font-medium wrap-anywhere">
            {{ row.heading }}: <bdi dir="auto">{{ row.item.title }}</bdi>
          </p>
          <dl class="m-0 grid min-w-0 gap-(--eg-space-1)">
            @if (row.status; as status) {
              <div>
                <dt class="text-sm text-muted-foreground">{{ copy.chosen }}</dt>
                <dd class="m-0" data-unsent-status>{{ status }}</dd>
              </div>
            }
            @if (row.item.note) {
              <div class="min-w-0">
                <dt class="text-sm text-muted-foreground">{{ copy.note }}</dt>
                <dd class="m-0 select-text whitespace-pre-wrap wrap-anywhere" data-unsent-note>
                  <bdi dir="auto">{{ row.item.note }}</bdi>
                </dd>
              </div>
            }
            @if (row.files.length) {
              <div class="min-w-0">
                <dt class="text-sm text-muted-foreground">{{ copy.files }}</dt>
                @for (name of row.files; track $index) {
                  <dd class="m-0 wrap-anywhere" data-unsent-file>
                    <bdi>{{ name }}</bdi>
                  </dd>
                }
              </div>
            }
          </dl>
        </li>
      }
    </ul>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-3)' },
})
export class ManualRunUnsentComponent {
  readonly items = input.required<readonly UnsentItem[]>();

  protected readonly copy = RUN_UNSENT_COPY;
  protected readonly rows = computed(() =>
    this.items().map((item) => ({
      item,
      heading: unsentCaseTitle(item.position),
      status: item.status ? MANUAL_RUN_STATUS_LABELS[item.status] : null,
      files: item.fileNames.map(escapeFormatChars),
    })),
  );
}
