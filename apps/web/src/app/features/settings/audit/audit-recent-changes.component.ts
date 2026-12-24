import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import type { AuditEntryDto } from '@evidgate/sdk';
import { HlmCardImports } from '@evidgate/ui/card';
import { auditActionLabel } from '../../../shared/audit/action-label';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { SectionHeaderComponent } from '../../../shared/ui/page-header/section-header.component';
import { AUDIT_ACTOR_TYPE_LABELS } from './actor-type-labels';

const RECENT_COUNT = 5;

/** The newest rows of the loaded page at a glance, newest first. */
@Component({
  selector: 'app-audit-recent-changes',
  imports: [AbsoluteTimeComponent, HlmCardImports, SectionHeaderComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    <aside hlmCard class="min-w-0 gap-0 rounded-xl p-0" aria-labelledby="audit-recent-title">
      <header class="border-b border-border p-(--eg-space-5)">
        <app-section-header
          [titleId]="'audit-recent-title'"
          [title]="copy.title"
          [description]="copy.subtitle"
          [size]="'subsection'"
          [headingLevel]="headingLevel()"
        />
      </header>
      <ol class="m-0 grid list-none gap-3 p-(--eg-space-5)">
        @for (row of recent(); track row.id) {
          <li class="grid min-w-0 gap-1">
            <span class="text-sm font-semibold wrap-anywhere" [class.font-mono]="row.raw">{{
              row.action
            }}</span>
            <span class="flex flex-wrap items-center gap-x-1 text-xs text-muted-foreground">
              {{ row.actor }} · <app-absolute-time [value]="row.at" />
            </span>
          </li>
        }
      </ol>
    </aside>
  `,
})
export class AuditRecentChangesComponent {
  readonly rows = input.required<readonly AuditEntryDto[]>();
  readonly headingLevel = input<2 | 3>(2);
  protected readonly copy = {
    title: $localize`:@@settings.audit.recent-title:Recent changes`,
    subtitle: $localize`:@@settings.audit.recent-subtitle:From the loaded page`,
  };
  protected readonly recent = computed(() =>
    this.rows()
      .slice(0, RECENT_COUNT)
      .map((row) => ({
        id: row.id,
        action: auditActionLabel(row.action),
        raw: auditActionLabel(row.action) === row.action,
        actor: Object.hasOwn(AUDIT_ACTOR_TYPE_LABELS, row.actor_type)
          ? AUDIT_ACTOR_TYPE_LABELS[row.actor_type]
          : row.actor_type,
        at: row.created_at,
      })),
  );
}
