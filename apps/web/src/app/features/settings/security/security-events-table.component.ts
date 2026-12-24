import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  computed,
  inject,
  input,
  output,
  viewChild,
  type TemplateRef,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import type { SecurityEventRow } from '../../../core/data/security-events-data.service';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import {
  StatusPillComponent,
  type StatusTone,
} from '../../../shared/ui/chips/status-pill.component';
import {
  DataTableComponent,
  type DataTableColumn,
} from '../../../shared/ui/data-table/data-table.component';
import type { DataTableCellContext } from '../../../shared/ui/data-table/data-table-column';
import { DataTableValueComponent } from '../../../shared/ui/data-table/data-table-value.component';
import { RowActionComponent } from '../../../shared/ui/data-table/row-action.component';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { AUDIT_ACTOR_TYPE_LABELS } from '../audit/actor-type-labels';
import { SECURITY_SEVERITY_LABELS, securityTypeLabel } from './security-events.config';
import { RECORD_VIEW_COPY, recordView } from '../record-view/record-view';

/**
 * Eleven 12px mono glyphs of preview beside its two buttons, so an id never garbles; where the
 * columns cannot hold that (900px) the shared table turns into stacked records instead.
 */
const IDENTIFIER_MIN =
  'calc(var(--eg-text-xs) * 6.6 + var(--eg-control-sm) * 2 + var(--eg-space-2) * 2 + var(--eg-space-4) * 2)';

@Component({
  selector: 'app-security-events-table',
  imports: [
    RouterLink,
    HlmButton,
    RowActionComponent,
    HlmDialogImports,
    AbsoluteTimeComponent,
    StatusPillComponent,
    DataTableComponent,
    DataTableValueComponent,
    CopyableIdentifierComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    <ng-template #eventCell let-row let-stacked="stacked">
      <div class="grid min-w-0">
        <app-data-table-value
          class="font-semibold"
          [value]="typeLabel(row.type)"
          [truncate]="false"
        />
        <app-data-table-value
          class="font-mono text-xs text-muted-foreground"
          data-security-type
          [value]="row.type"
          [truncate]="false"
        />
        <app-data-table-value
          class="font-mono text-xs text-muted-foreground"
          [value]="row.id"
          [truncate]="!stacked"
        />
        @if (row.type === 'support_access') {
          <app-status-pill [tone]="'warning'" [label]="copy.support" />
        }
      </div>
    </ng-template>
    <ng-template #severityCell let-row>
      <app-status-pill [tone]="severityTone(row.severity)" [label]="severityLabel(row.severity)" />
    </ng-template>
    <ng-template #timeCell let-row>
      <app-absolute-time class="text-xs tabular-nums whitespace-normal" [value]="row.created_at" />
    </ng-template>
    <ng-template #requestCell let-row let-stacked="stacked">
      @if (row.request_id) {
        <app-copyable-identifier
          class="text-xs"
          [value]="row.request_id"
          [label]="copy.request"
          [truncate]="!stacked"
          [compact]="!stacked"
        />
      } @else {
        <span class="text-xs text-muted-foreground">{{ copy.unavailable }}</span>
      }
    </ng-template>
    <ng-template #actorCell let-row let-stacked="stacked">
      <div class="grid min-w-0">
        @if (row.actor.kind) {
          <app-data-table-value
            class="text-xs"
            [value]="kindLabel(row.actor.kind)"
            [truncate]="!stacked"
          />
        }
        @if (row.actor.id) {
          <app-copyable-identifier
            [value]="row.actor.id"
            [label]="copy.actor"
            [truncate]="!stacked"
            [compact]="!stacked"
          />
        } @else {
          <span>{{ copy.unavailable }}</span>
        }
      </div>
    </ng-template>
    <ng-template #detailsCell let-row>
      <button
        appRowAction
        [label]="copy.view + ' · ' + typeLabel(row.type) + ' · ' + row.id"
        type="button"
        data-security-view
        [attr.data-view-record]="'security'"
        [attr.data-record-id]="row.id"
        [attr.aria-haspopup]="'dialog'"
        [attr.aria-label]="copy.view + ' · ' + typeLabel(row.type) + ' · ' + row.id"
        (click)="open(row)"
      ></button>
    </ng-template>
    @if (view.state(); as state) {
      <hlm-dialog
        [state]="'open'"
        [restoreFocus]="false"
        [autoFocus]="'first-heading'"
        (closed)="close()"
      >
        <hlm-dialog-content *hlmDialogPortal [size]="'lg'" data-security-dialog>
          @if (state.kind === 'record') {
            @let row = state.record;
            <header hlmDialogHeader>
              <h2 hlmDialogTitle>{{ typeLabel(row.type) }}</h2>
            </header>
            <dl
              class="text-sm [&>div]:grid [&>div]:min-w-0 [&>div]:gap-1 [&>div]:border-b [&>div]:border-border [&>div]:py-2 sm:[&>div]:grid-cols-[minmax(0,2fr)_minmax(0,3fr)] [&>div:last-child]:border-b-0 [&_dd]:m-0 [&_dd]:min-w-0 [&_dd]:wrap-anywhere [&_dt]:text-muted-foreground"
            >
              <div>
                <dt>{{ copy.id }}</dt>
                <dd>
                  <app-copyable-identifier
                    [value]="row.id"
                    [label]="copy.id"
                    [truncate]="false"
                    [iconOnlyCopy]="true"
                  />
                </dd>
              </div>
              <div>
                <dt>{{ copy.request }}</dt>
                <dd>
                  @if (row.request_id) {
                    <app-copyable-identifier
                      [value]="row.request_id"
                      [label]="copy.request"
                      [truncate]="false"
                      [iconOnlyCopy]="true"
                    />
                  } @else {
                    {{ copy.unavailable }}
                  }
                </dd>
              </div>
              <div>
                <dt>{{ copy.project }}</dt>
                <dd>
                  @if (row.project_id) {
                    <app-copyable-identifier
                      [value]="row.project_id"
                      [label]="copy.project"
                      [truncate]="false"
                      [iconOnlyCopy]="true"
                    />
                  } @else {
                    {{ copy.noProject }}
                  }
                </dd>
              </div>
              <div>
                <dt>{{ copy.type }}</dt>
                <dd class="font-mono text-xs">
                  <bdi>{{ row.type }}</bdi>
                </dd>
              </div>
              <div>
                <dt>{{ copy.severity }}</dt>
                <dd>
                  <app-status-pill
                    [tone]="severityTone(row.severity)"
                    [label]="severityLabel(row.severity)"
                  />
                </dd>
              </div>
              <div>
                <dt>{{ copy.actor }}</dt>
                <dd>
                  <bdi>{{ kindLabel(row.actor.kind) }}</bdi>
                  @if (row.actor.id) {
                    <app-copyable-identifier
                      [value]="row.actor.id"
                      [label]="copy.actor"
                      [truncate]="false"
                      [iconOnlyCopy]="true"
                    />
                  } @else {
                    {{ copy.unavailable }}
                  }
                </dd>
              </div>
              <div>
                <dt>{{ copy.time }}</dt>
                <dd><app-absolute-time [value]="row.created_at" /></dd>
              </div>
              @for (field of detailFields(row); track field.key) {
                <div data-security-detail>
                  @if (field.key === 'support_grant_id') {
                    <dt>{{ copy.grant }}</dt>
                    <dd>
                      <app-copyable-identifier
                        [value]="field.value"
                        [label]="copy.grant"
                        [truncate]="false"
                        [iconOnlyCopy]="true"
                      />
                    </dd>
                  } @else {
                    <dt class="font-mono text-xs">{{ field.key }}</dt>
                    <dd>
                      <bdi>{{ field.value }}</bdi>
                    </dd>
                  }
                </div>
              }
            </dl>
            @if (row.type === 'support_access') {
              <div class="grid min-w-0 justify-items-start gap-2 rounded-md bg-muted p-3 text-sm">
                <app-status-pill [tone]="'warning'" [label]="copy.support" />
                <span class="wrap-anywhere">{{ copy.supportDescription }}</span>
                @if (supportLink(); as link) {
                  <a class="underline" data-security-grant-link [routerLink]="link">{{
                    copy.inspectGrant
                  }}</a>
                }
              </div>
            }
          } @else {
            <header hlmDialogHeader>
              <h2 hlmDialogTitle>{{ recordCopy.goneTitle }}</h2>
              <p hlmDialogDescription>{{ recordCopy.gone }}</p>
            </header>
          }
          <footer hlmDialogFooter>
            <button hlmBtn hlmDialogClose [variant]="'outline'" type="button" i18n="@@ui.close">
              Close
            </button>
          </footer>
        </hlm-dialog-content>
      </hlm-dialog>
    }
    <app-data-table
      [busy]="fetching()"
      [progressAtPager]="true"
      class="[&>.caption]:sr-only [&>.scroll]:rounded-none [&>.scroll]:border-0"
      [rowHeight]="'compact'"
      [columns]="columns()"
      [rows]="rows()"
      [rowId]="rowId"
      [caption]="copy.caption"
      [fitToContainer]="true"
    />
  `,
})
export class SecurityEventsTableComponent {
  private readonly element = inject<ElementRef<HTMLElement>>(ElementRef);

  readonly fetching = input(false);
  readonly rows = input.required<readonly SecurityEventRow[]>();
  readonly scope = input<string | null>(null);
  readonly settled = input(true);
  readonly fallbackHeading = input<HTMLElement | null>(null);
  /** Route to the Support access tab, `null` when the caller cannot open it. */
  readonly supportLink = input<readonly string[] | null>(null);
  readonly viewingChange = output<boolean>();
  protected readonly view = recordView<SecurityEventRow>({
    kind: 'security',
    rows: this.rows,
    idOf: (row) => row.id,
    settled: this.settled,
    scope: this.scope,
    root: () => this.element.nativeElement,
    fallback: () => this.fallbackHeading(),
  });
  protected readonly recordCopy = RECORD_VIEW_COPY;
  open(row: SecurityEventRow): void {
    this.view.open(row.id);
    this.viewingChange.emit(true);
  }
  protected close(): void {
    this.view.close();
    this.viewingChange.emit(false);
  }
  protected readonly typeLabel = securityTypeLabel;
  protected readonly rowId = (row: SecurityEventRow): string => row.id;
  protected readonly copy = {
    caption: $localize`:@@settings.security.caption:Recent security activity · newest first`,
    type: $localize`:@@settings.security.type:Event type`,
    severity: $localize`:@@settings.security.severity:Severity`,
    time: $localize`:@@settings.security.time:Time (UTC)`,
    actor: $localize`:@@settings.security.actor:Principal`,
    view: $localize`:@@settings.row.view:View`,
    details: $localize`:@@settings.security.details:Inspect event`,
    id: $localize`:@@settings.security.id:Event id`,
    project: $localize`:@@settings.security.project:Project id`,
    request: $localize`:@@settings.security.request:Request id`,
    grant: $localize`:@@settings.security.grant:Support grant`,
    inspectGrant: $localize`:@@settings.security.inspect-grant:Inspect support grant`,
    noProject: $localize`:@@settings.security.no-project:No project`,
    unavailable: $localize`:@@settings.security.unavailable:Not available`,
    support: $localize`:@@settings.security.support:Support access`,
    supportDescription: $localize`:@@settings.security.support-description:Flagged platform staff access. Recorded grant metadata is listed below; expiry is not supplied by this endpoint.`,
  };
  private readonly eventCell =
    viewChild<TemplateRef<DataTableCellContext<SecurityEventRow>>>('eventCell');
  private readonly severityCell =
    viewChild<TemplateRef<DataTableCellContext<SecurityEventRow>>>('severityCell');
  private readonly timeCell =
    viewChild<TemplateRef<DataTableCellContext<SecurityEventRow>>>('timeCell');
  private readonly requestCell =
    viewChild<TemplateRef<DataTableCellContext<SecurityEventRow>>>('requestCell');
  private readonly actorCell =
    viewChild<TemplateRef<DataTableCellContext<SecurityEventRow>>>('actorCell');
  private readonly detailsCell =
    viewChild<TemplateRef<DataTableCellContext<SecurityEventRow>>>('detailsCell');
  protected readonly columns = computed<readonly DataTableColumn<SecurityEventRow>[]>(() => {
    const event = this.eventCell(),
      severity = this.severityCell(),
      time = this.timeCell(),
      request = this.requestCell(),
      actor = this.actorCell(),
      details = this.detailsCell();
    if (!event || !severity || !time || !actor || !request || !details) return [];
    return [
      {
        id: 'event',
        header: this.copy.type,
        role: 'identity',
        // Holds the longest type code, "secret_scanner_alert", in the 12px mono line.
        width: {
          min: 'calc(var(--eg-text-xs) * 12 + var(--eg-space-4) * 2)',
          preferred: 'auto',
          max: '36ch',
        },
        cell: (row) => securityTypeLabel(row.type),
        cellTemplate: event,
      },
      {
        id: 'severity',
        header: this.copy.severity,
        role: 'status',
        width: { min: '9ch', preferred: '1%', max: '24ch' },
        cell: (row) => row.severity,
        cellTemplate: severity,
      },
      {
        id: 'actor',
        header: this.copy.actor,
        role: 'identity',
        kind: 'identifier',
        width: { min: IDENTIFIER_MIN, preferred: 'auto', max: '26ch' },
        cell: (row) => row.actor.id ?? '',
        cellTemplate: actor,
      },
      {
        id: 'time',
        header: this.copy.time,
        role: 'date',
        width: { min: '13ch', preferred: '16%', max: '26ch' },
        cell: (row) => row.created_at,
        cellTemplate: time,
      },
      {
        id: 'request',
        header: this.copy.request,
        role: 'identity',
        kind: 'identifier',
        width: {
          min: IDENTIFIER_MIN,
          preferred: '10%',
          max: 'calc(24ch + var(--eg-space-4) * 2)',
        },
        cell: (row) => row.request_id ?? this.copy.unavailable,
        cellTemplate: request,
      },
      {
        id: 'details',
        header: this.copy.details,
        role: 'actions',
        // Last in a stacked record; the header text is the column's real minimum.
        priority: 'secondary',
        width: {
          min: 'calc(var(--eg-control-touch) + var(--eg-space-4) * 2)',
          preferred: '1%',
          max: '24ch',
        },
        cell: () => this.copy.details,
        cellTemplate: details,
      },
    ];
  });
  protected kindLabel(kind: string | null | undefined): string {
    if (!kind) return '';
    return Object.hasOwn(AUDIT_ACTOR_TYPE_LABELS, kind)
      ? AUDIT_ACTOR_TYPE_LABELS[kind as keyof typeof AUDIT_ACTOR_TYPE_LABELS]
      : kind;
  }
  /** The contract limits details to ids, hashes and counts. */
  protected detailFields(row: SecurityEventRow): { key: string; value: string }[] {
    return Object.entries(row.details ?? {}).map(([key, value]) => ({
      key,
      value: typeof value === 'string' ? value : JSON.stringify(value),
    }));
  }
  protected severityLabel(value: string): string {
    return Object.hasOwn(SECURITY_SEVERITY_LABELS, value)
      ? SECURITY_SEVERITY_LABELS[value as keyof typeof SECURITY_SEVERITY_LABELS]
      : value;
  }
  protected severityTone(value: string): StatusTone {
    return value === 'critical'
      ? 'danger'
      : value === 'warning'
        ? 'warning'
        : value === 'info'
          ? 'info'
          : 'neutral';
  }
}
