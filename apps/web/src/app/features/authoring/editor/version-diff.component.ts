import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { HlmCardTitle } from '@evidgate/ui/card';
import type { AuthoringVersionHead } from '../../../core/data/authoring-editor-data.service';
import { VersionDiffRowsComponent } from '../version-diff-rows.component';

@Component({
  selector: 'app-editor-version-diff',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HlmCardTitle, VersionDiffRowsComponent],
  template: `
    <section
      class="grid min-w-0 gap-(--eg-space-4) border-t border-border pt-(--eg-space-5) @container/diff"
      data-editor-diff
    >
      <h3 hlmCardTitle [size]="'subsection'" i18n="@@authoring.editor.diff-title">
        Stored snapshot comparison · read-only
      </h3>
      @if (left(); as before) {
        @if (right(); as after) {
          <p
            class="m-0 text-sm text-muted-foreground tabular-nums"
            i18n="@@authoring.editor.diff-versions"
          >
            Version {{ before.view.version_no }} → version {{ after.view.version_no }}
          </p>
          <app-version-diff-rows [rows]="rows()" />
        }
      }
    </section>
  `,
})
export class VersionDiffComponent {
  readonly left = input<AuthoringVersionHead>();
  readonly right = input<AuthoringVersionHead>();
  private readonly missing = $localize`:@@authoring.editor.snapshot-missing:Not present in this snapshot`;
  protected readonly rows = computed(() => {
    const before = this.left()?.view;
    const after = this.right()?.view;
    if (
      !before ||
      !after ||
      before.entity_kind !== after.entity_kind ||
      before.entity_id !== after.entity_id
    )
      return [];
    const keys = [
      ...new Set([...Object.keys(before.content), ...Object.keys(after.content)]),
    ].sort();
    return keys.map((key) => {
      const left = Object.hasOwn(before.content, key)
        ? JSON.stringify(before.content[key], null, 2)
        : this.missing;
      const right = Object.hasOwn(after.content, key)
        ? JSON.stringify(after.content[key], null, 2)
        : this.missing;
      return { key, label: key, before: left, after: right, changed: left !== right };
    });
  });
}
