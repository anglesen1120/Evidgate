import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  computed,
  inject,
  input,
  output,
  type TemplateRef,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import type { AuditEntryDto } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import { HlmTooltip } from '@evidgate/ui/tooltip';
import { auditActionLabel } from '../../../shared/audit/action-label';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { StatusPillComponent } from '../../../shared/ui/chips/status-pill.component';
import {
  DataTableComponent,
  type DataTableColumn,
} from '../../../shared/ui/data-table/data-table.component';
import type {
  DataTableCellContext,
  DataTableColumnWidth,
} from '../../../shared/ui/data-table/data-table-column';
import { DataTableValueComponent } from '../../../shared/ui/data-table/data-table-value.component';
import { RowActionComponent } from '../../../shared/ui/data-table/row-action.component';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { CopyValueButtonComponent } from '../../../shared/ui/values/copy-value-button.component';
import { AUDIT_ACTOR_TYPE_LABELS } from './actor-type-labels';
import { supportAccessOf } from './support-access';
import { RECORD_VIEW_COPY, recordView } from '../record-view/record-view';

// The minima add up to less than the 912px the table has beside the "Recent changes" rail, so it
// stays a table from 1280px up.
/** Ten 12px mono glyphs of preview (ids differ at the tail) beside its two buttons. */
const IDENTIFIER_WIDTH: DataTableColumnWidth = {
  min: 'calc(var(--eg-text-xs) * 6.25 + var(--eg-control-md) * 2 + var(--eg-space-2) * 2 + var(--eg-space-4) * 2)',
  preferred: 'auto',
  max: 'calc(28ch + var(--eg-space-4) * 2)',
};
/** At least the longest word of a translated action ("reconciliation"). */
const ACTION_WIDTH: DataTableColumnWidth = {
  min: 'calc(var(--eg-text-xs) * 7.5 + var(--eg-space-4) * 2)',
  preferred: 'auto',
  max: '24ch',
};
const TIME_WIDTH: DataTableColumnWidth = {
  min: 'calc(14ch + var(--eg-space-4) * 2)',
  preferred: '1%',
  max: 'calc(28ch + var(--eg-space-4) * 2)',
};
const DETAILS_WIDTH: DataTableColumnWidth = {
  min: 'calc(var(--eg-control-touch) + var(--eg-space-4) * 2)',
  preferred: '1%',
  max: 'calc(22ch + var(--eg-space-4) * 2)',
};

@Component({
  selector: 'app-audit-table',
  imports: [
    AbsoluteTimeComponent,
    DataTableComponent,
    DataTableValueComponent,
    CopyableIdentifierComponent,
    CopyValueButtonComponent,
    RouterLink,
    RowActionComponent,
    HlmButton,
    HlmTooltip,
    HlmDialogImports,
    StatusPillComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: '@container block min-w-0' },
  template: `
    <ng-template #timeCell let-row let-stacked="stacked">
      <!-- One line when the table is wide; date over time when the columns need the room. -->
      <app-absolute-time
        class="@max-6xl:whitespace-normal @max-6xl:text-balance"
        [value]="row.created_at"
        [class.whitespace-nowrap]="!stacked"
      />
    </ng-template>
    <ng-template #actionCell let-row let-stacked="stacked">
      <!-- Words wrap; only a raw action code, which has no break point, is clipped. -->
      <app-data-table-value
        [class]="actionLabel(row.action) === row.action ? 'font-mono text-xs' : ''"
        [value]="actionLabel(row.action)"
        [truncate]="!stacked && actionLabel(row.action) === row.action"
        [attr.title]="row.action"
      />
    </ng-template>
    <ng-template #actorCell let-row let-stacked="stacked">
      <div
        class="grid min-w-0"
        data-audit-row
        [attr.data-audit-support]="supportOf(row) !== null ? 'true' : 'false'"
      >
        <div class="flex min-w-0 flex-wrap items-center gap-1">
          <app-status-pill [tone]="'neutral'" [label]="actorLabel(row.actor_type)" />
          @if (supportOf(row)) {
            <app-status-pill data-audit-support-chip [tone]="'warning'" [label]="copy.support" />
            @if (supportLink(); as link) {
              <a class="text-xs underline" data-audit-grant-link [routerLink]="link">{{
                copy.viewGrant
              }}</a>
            }
          }
        </div>
        @if (row.actor_id) {
          <app-copyable-identifier
            class="text-xs text-muted-foreground"
            [value]="row.actor_id"
            [label]="copy.actorId"
            [truncate]="!stacked"
            [compact]="!stacked"
          />
        }
      </div>
    </ng-template>
    <ng-template #objectCell let-row let-stacked="stacked">
      <div class="grid min-w-0">
        @if (row.object_type) {
          <app-data-table-value
            class="font-semibold"
            [value]="row.object_type"
            [truncate]="!stacked"
          />
        }
        @if (row.object_id) {
          <app-copyable-identifier
            class="text-xs text-muted-foreground"
            [value]="row.object_id"
            [label]="copy.objectId"
            [truncate]="!stacked"
            [compact]="!stacked"
          />
        }
        @if (!row.object_type && !row.object_id) {
          <span>{{ copy.absent }}</span>
        }
      </div>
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
        <span>{{ copy.absent }}</span>
      }
    </ng-template>
    <ng-template #detailsCell let-row>
      <button
        appRowAction
        [label]="copy.view + ' · ' + actionLabel(row.action)"
        type="button"
        data-audit-view
        [attr.data-view-record]="'audit'"
        [attr.data-record-id]="row.id"
        [attr.aria-haspopup]="'dialog'"
        [attr.aria-label]="copy.view + ' · ' + actionLabel(row.action)"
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
        <hlm-dialog-content *hlmDialogPortal [size]="'md'" data-audit-dialog>
          @if (state.kind === 'record') {
            @let row = state.record;
            <header hlmDialogHeader>
              <h2 hlmDialogTitle>{{ copy.details }}</h2>
            </header>
            <dl
              class="text-sm [&>div]:grid [&>div]:min-w-0 [&>div]:gap-1 [&>div]:border-b [&>div]:border-border [&>div]:py-2 sm:[&>div]:grid-cols-[minmax(0,2fr)_minmax(0,3fr)] [&>div:last-child]:border-b-0 [&_dd]:m-0 [&_dd]:min-w-0 [&_dd]:wrap-anywhere [&_dt]:text-muted-foreground"
            >
              <div>
                <dt>{{ copy.actor }}</dt>
                <dd>
                  {{ actorLabel(row.actor_type) }}
                  @if (row.actor_id) {
                    <app-copyable-identifier
                      [value]="row.actor_id"
                      [label]="copy.actorId"
                      [truncate]="false"
                      [iconOnlyCopy]="true"
                    />
                  }
                </dd>
              </div>
              <div>
                <dt>{{ copy.action }}</dt>
                <dd class="font-mono text-xs" data-audit-dialog-action>
                  <bdi>{{ row.action }}</bdi>
                </dd>
              </div>
              @if (row.object_type || row.object_id) {
                <div>
                  <dt>{{ copy.object }}</dt>
                  <dd>
                    <bdi>{{ row.object_type }}</bdi>
                    @if (row.object_id) {
                      <app-copyable-identifier
                        [value]="row.object_id"
                        [label]="copy.objectId"
                        [truncate]="false"
                        [iconOnlyCopy]="true"
                      />
                    }
                  </dd>
                </div>
              }
              <div>
                <dt>{{ copy.time }}</dt>
                <dd><app-absolute-time [value]="row.created_at" /></dd>
              </div>
              @if (row.request_id) {
                <div>
                  <dt>{{ copy.request }}</dt>
                  <dd>
                    <app-copyable-identifier
                      [value]="row.request_id"
                      [label]="copy.request"
                      [truncate]="false"
                      [iconOnlyCopy]="true"
                    />
                  </dd>
                </div>
              }
              @if (row.before_hash) {
                <div>
                  <dt>{{ copy.beforeHash }}</dt>
                  <dd class="font-mono text-xs">
                    <bdi>{{ row.before_hash }}</bdi>
                  </dd>
                </div>
              }
              @if (row.after_hash) {
                <div>
                  <dt>{{ copy.afterHash }}</dt>
                  <dd class="font-mono text-xs">
                    <bdi>{{ row.after_hash }}</bdi>
                  </dd>
                </div>
              }
            </dl>
            @if (supportOf(row); as access) {
              <div class="grid min-w-0 justify-items-start gap-2 rounded-md bg-muted p-3 text-sm">
                <button
                  hlmBtn
                  [variant]="'ghost'"
                  type="button"
                  size="content"
                  class="support-access max-w-full whitespace-normal p-0"
                  [hlmTooltip]="supportDescription(access.grantId)"
                  [position]="'top'"
                >
                  <app-status-pill [tone]="'warning'" [label]="copy.support" />
                </button>
                <span class="block wrap-anywhere">
                  {{ supportDescription(access.grantId) }}
                </span>
                @if (access.grantId; as grantId) {
                  <app-copy-value-button
                    [value]="grantId"
                    [label]="copy.supportGrant"
                    [iconOnly]="true"
                  />
                }
                @if (supportLink(); as link) {
                  <a class="underline" data-audit-grant-link [routerLink]="link">{{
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
      class="[&>.caption]:sr-only [&_td]:py-(--eg-space-1)!"
      [columns]="columns()"
      [rows]="rows()"
      [rowId]="rowId"
      [caption]="copy.caption"
      [rowHeight]="'compact'"
      [fitToContainer]="true"
    />
  `,
})
export class AuditTableComponent {
  private readonly element = inject<ElementRef<HTMLElement>>(ElementRef);

  readonly fetching = input(false);
  readonly rows = input.required<readonly AuditEntryDto[]>();
  readonly scope = input<string | null>(null);
  readonly settled = input(true);
  readonly fallbackHeading = input<HTMLElement | null>(null);
  /** Route to the Support access tab, `null` when the caller cannot open it. */
  readonly supportLink = input<readonly string[] | null>(null);
  readonly viewingChange = output<boolean>();
  protected readonly view = recordView<AuditEntryDto>({
    kind: 'audit',
    rows: this.rows,
    idOf: (row) => row.id,
    settled: this.settled,
    scope: this.scope,
    root: () => this.element.nativeElement,
    fallback: () => this.fallbackHeading(),
  });
  protected readonly recordCopy = RECORD_VIEW_COPY;
  protected open(row: AuditEntryDto): void {
    this.view.open(row.id);
    this.viewingChange.emit(true);
  }
  protected close(): void {
    this.view.close();
    this.viewingChange.emit(false);
  }
  protected readonly supportOf = supportAccessOf;
  protected readonly actionLabel = auditActionLabel;
  protected readonly copy = {
    caption: $localize`:@@settings.audit.caption:Audit activity`,
    time: $localize`:@@settings.audit.time:Time (UTC)`,
    actor: $localize`:@@settings.audit.actor:Actor`,
    action: $localize`:@@settings.audit.action:Action`,
    actorId: $localize`:@@settings.audit.actor-id:Audit actor id`,
    objectId: $localize`:@@settings.audit.object-id:Audit object id`,
    supportGrant: $localize`:@@settings.audit.support-grant:Support grant id`,
    object: $localize`:@@settings.audit.object:Object`,
    request: $localize`:@@settings.audit.request:Request id`,
    support: $localize`:@@settings.audit.support:Support access`,
    view: $localize`:@@settings.row.view:View`,
    details: $localize`:@@settings.audit.details:Event details`,
    absent: $localize`:@@settings.audit.absent:—`,
    viewGrant: $localize`:@@settings.audit.view-grant:View grant`,
    inspectGrant: $localize`:@@settings.audit.inspect-grant:Inspect support grant`,
    beforeHash: $localize`:@@settings.audit.before-hash:Before hash`,
    afterHash: $localize`:@@settings.audit.after-hash:After hash`,
  };
  private readonly timeCell =
    viewChild<TemplateRef<DataTableCellContext<AuditEntryDto>>>('timeCell');
  private readonly actorCell =
    viewChild<TemplateRef<DataTableCellContext<AuditEntryDto>>>('actorCell');
  private readonly actionCell =
    viewChild<TemplateRef<DataTableCellContext<AuditEntryDto>>>('actionCell');
  private readonly objectCell =
    viewChild<TemplateRef<DataTableCellContext<AuditEntryDto>>>('objectCell');
  private readonly requestCell =
    viewChild<TemplateRef<DataTableCellContext<AuditEntryDto>>>('requestCell');
  private readonly detailsCell =
    viewChild<TemplateRef<DataTableCellContext<AuditEntryDto>>>('detailsCell');
  protected readonly rowId = (row: AuditEntryDto): string => row.id;
  protected readonly columns = computed<readonly DataTableColumn<AuditEntryDto>[]>(() => {
    const time = this.timeCell();
    const actor = this.actorCell();
    const action = this.actionCell();
    const object = this.objectCell();
    const request = this.requestCell();
    const details = this.detailsCell();
    if (!time || !actor || !action || !object || !request || !details) return [];
    return [
      {
        id: 'actor',
        header: this.copy.actor,
        role: 'identity',
        kind: 'identifier',
        priority: 'secondary',
        width: IDENTIFIER_WIDTH,
        cell: (row) => row.actor_id ?? '',
        cellTemplate: actor,
      },
      {
        id: 'action',
        header: this.copy.action,
        role: 'identity',
        priority: 'primary',
        overflow: 'truncate',
        width: ACTION_WIDTH,
        cell: (row) => this.actionLabel(row.action),
        cellTemplate: action,
      },
      {
        id: 'object',
        header: this.copy.object,
        role: 'identity',
        kind: 'identifier',
        priority: 'secondary',
        width: IDENTIFIER_WIDTH,
        cell: (row) => row.object_id ?? '',
        cellTemplate: object,
      },
      {
        id: 'time',
        header: this.copy.time,
        role: 'date',
        width: TIME_WIDTH,
        cell: (row) => row.created_at,
        cellTemplate: time,
      },
      {
        id: 'request',
        header: this.copy.request,
        role: 'identity',
        kind: 'identifier',
        priority: 'secondary',
        width: IDENTIFIER_WIDTH,
        cell: (row) => row.request_id ?? '',
        cellTemplate: request,
      },
      {
        id: 'details',
        header: this.copy.details,
        role: 'actions',
        priority: 'secondary',
        width: DETAILS_WIDTH,
        cell: () => this.copy.details,
        cellTemplate: details,
      },
    ];
  });

  protected actorLabel(actorType: string): string {
    return Object.hasOwn(AUDIT_ACTOR_TYPE_LABELS, actorType)
      ? AUDIT_ACTOR_TYPE_LABELS[actorType as keyof typeof AUDIT_ACTOR_TYPE_LABELS]
      : actorType;
  }

  protected supportDescription(grantId: string | null): string {
    return grantId
      ? $localize`:@@settings.audit.support-description:Platform staff access under support grant ${grantId}:grantId:`
      : $localize`:@@settings.audit.support-unrecorded:Platform staff access (grant id not recorded on this row)`;
  }

  resetScroll(): void {
    const region = this.element.nativeElement.querySelector<HTMLElement>('[hlmTableContainer]');
    if (region) {
      region.scrollLeft = 0;
      region.scrollTop = 0;
    }
  }
}
