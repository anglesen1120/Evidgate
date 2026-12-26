import { ChangeDetectionStrategy, Component, input } from '@angular/core';

export interface VersionDiffRow {
  readonly key: string;
  readonly label: string;
  readonly before: string;
  readonly after: string;
  readonly changed: boolean;
}

/**
 * Two stored values per field, side by side when the `diff` container is wide enough. The host
 * renders no box, so the rows take part in the parent's grid.
 */
@Component({
  selector: 'app-version-diff-rows',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'contents' },
  template: `
    @for (row of rows(); track row.key) {
      <section class="grid min-w-0 gap-(--eg-space-3)" [attr.data-diff-row]="row.key">
        <h4 class="eg-type-subsection-title wrap-anywhere">{{ row.label }}</h4>
        <div class="grid min-w-0 gap-(--eg-space-4) @min-[34rem]/diff:grid-cols-2">
          <div class="min-w-0 rounded-(--eg-radius-md) bg-muted p-(--eg-space-4)">
            <p class="m-0 mb-2 text-sm font-semibold" [class.text-destructive]="row.changed">
              @if (row.changed) {
                <span i18n="@@authoring.editor.diff-before">− Before</span>
              } @else {
                <span i18n="@@authoring.editor.diff-unchanged">Unchanged</span>
              }
            </p>
            <pre class="m-0 whitespace-pre-wrap text-sm wrap-anywhere">{{ row.before }}</pre>
          </div>
          <div class="min-w-0 rounded-(--eg-radius-md) bg-muted p-(--eg-space-4)">
            <p class="m-0 mb-2 text-sm font-semibold">
              @if (row.changed) {
                <span i18n="@@authoring.editor.diff-after">+ After</span>
              } @else {
                <span i18n="@@authoring.editor.diff-unchanged">Unchanged</span>
              }
            </p>
            <pre class="m-0 whitespace-pre-wrap text-sm wrap-anywhere">{{ row.after }}</pre>
          </div>
        </div>
      </section>
    } @empty {
      <p i18n="@@authoring.editor.diff-empty">Both stored snapshots are empty.</p>
    }
  `,
})
export class VersionDiffRowsComponent {
  readonly rows = input.required<readonly VersionDiffRow[]>();
}
