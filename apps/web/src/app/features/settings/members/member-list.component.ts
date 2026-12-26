import { DatePipe } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  computed,
  inject,
  input,
  LOCALE_ID,
  output,
  type OutputEmitterRef,
  type TemplateRef,
  viewChild,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmBadge } from '@evidgate/ui/badge';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import { HlmDropdownMenuImports } from '@evidgate/ui/dropdown-menu';
import type { MembershipView } from '@evidgate/sdk';
import { RowActionComponent } from '../../../shared/ui/data-table/row-action.component';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import {
  DataTableComponent,
  type DataTableColumn,
} from '../../../shared/ui/data-table/data-table.component';
import type { DataTableCellContext } from '../../../shared/ui/data-table/data-table-column';
import { shortDateFormat } from '../../../shared/time/short-date-format';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { ShellIconComponent } from '../../../shell/layout/shell-icon.component';
import { memberRoleLabel } from './member-role-label';
import { MemberStatusComponent } from './member-status.component';
import { MemberViewDialogComponent } from './member-view-dialog.component';
import type { RolePreview } from './role-preview';
import { recordView } from '../record-view/record-view';

export { MEMBERS_COPY } from './members.copy';
import { MEMBERS_COPY, memberStatusLabel } from './members.copy';

@Component({
  selector: 'app-member-list',
  imports: [
    MemberStatusComponent,
    RowActionComponent,
    DataTableComponent,
    DatePipe,
    ShellIconComponent,
    HlmButton,
    HlmBadge,
    HlmDialogImports,
    MemberViewDialogComponent,
    HlmDropdownMenuImports,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    <ng-template #identityCell let-member let-stacked="stacked">
      <div class="flex min-w-0 items-center gap-3">
        <span
          class="grid size-8 shrink-0 place-items-center rounded-full bg-secondary text-muted-foreground"
        >
          <app-shell-icon [name]="member.status === 'pending' ? 'inbox' : 'account'" />
        </span>
        <div class="grid min-w-0 flex-1 gap-1">
          <button
            hlmBtn
            [variant]="'link'"
            type="button"
            data-member-view
            [attr.aria-haspopup]="'dialog'"
            size="content"
            class="max-w-full justify-start px-0 py-1 text-start font-semibold"
            (click)="openView(member)"
          >
            <span class="sr-only" i18n="@@settings.members.view">View member</span>
            <bdi [class.truncate]="!stacked" [class.whitespace-normal]="stacked">{{
              display(member.invited_email)
            }}</bdi>
          </button>
          <small class="text-xs text-muted-foreground">
            <span i18n="@@settings.members.created-date"
              >Created {{ member.created_at | date: calendarFormat : 'UTC' }} UTC</span
            >
          </small>
        </div>
      </div>
    </ng-template>
    <ng-template #statusCell let-member>
      <span
        data-members-row
        [attr.data-membership-id]="member.id"
        [attr.data-members-status]="member.status"
      >
        <app-member-status [status]="member.status" />
      </span>
    </ng-template>
    <ng-template #rolesCell let-member let-stacked="stacked">
      <div class="flex min-w-0 items-center gap-2" [class.flex-wrap]="stacked">
        @for (role of member.roles.slice(0, 2); track role.id) {
          <span hlmBadge [variant]="'secondary'" class="role-name min-w-0">{{
            display(roleLabel(role))
          }}</span>
        } @empty {
          {{ copy.noRoles }}
        }
        @if (member.roles.length > 2) {
          <hlm-dialog>
            <button
              hlmBtn
              hlmDialogTrigger
              [variant]="'ghost'"
              type="button"
              class="shrink-0"
              [attr.aria-label]="moreRoles(member)"
              size="content"
              data-members-more-roles
            >
              +{{ member.roles.length - 2 }}
            </button>
            <hlm-dialog-content *hlmDialogPortal [size]="'md'" [closeLabel]="copy.cancel">
              <header hlmDialogHeader>
                <h2 hlmDialogTitle>{{ copy.roles }}</h2>
                <p hlmDialogDescription class="m-0 wrap-anywhere">
                  {{ display(member.invited_email) }}
                </p>
              </header>
              <ul class="m-0 grid min-w-0 gap-2 ps-4">
                @for (role of member.roles; track role.id) {
                  <li class="wrap-anywhere">{{ display(roleLabel(role)) }}</li>
                }
              </ul>
              <footer hlmDialogFooter>
                <button hlmBtn hlmDialogClose [variant]="'outline'" type="button">
                  {{ copy.cancel }}
                </button>
              </footer>
            </hlm-dialog-content>
          </hlm-dialog>
        }
      </div>
    </ng-template>
    <ng-template #actionsCell let-member>
      <button
        appRowAction
        [label]="view + ' · ' + display(member.invited_email)"
        type="button"
        data-member-row-view
        [attr.data-view-record]="'member'"
        [attr.data-record-id]="member.id"
        [attr.aria-haspopup]="'dialog'"
        [attr.aria-label]="view + ' · ' + display(member.invited_email)"
        (click)="openView(member)"
      ></button>
      @if (canWrite() && !viewport.narrow() && member.status !== 'removed') {
        <button
          appRowAction
          #actionsButton
          [icon]="'lucideEllipsis'"
          type="button"
          class="mutation ms-2"
          [label]="copy.actions + ' ' + display(member.invited_email)"
          [attr.aria-label]="copy.actions + ' ' + display(member.invited_email)"
          [hlmDropdownMenuTrigger]="actionsMenu"
          data-members-actions
          [attr.data-members-status]="member.status"
          [attr.data-membership-id]="member.id"
        ></button>
        <ng-template #actionsMenu>
          <hlm-dropdown-menu
            class="min-w-max [&_button]:justify-start [&_button]:text-start [&_button]:whitespace-nowrap"
          >
            @if (member.status === 'active' || member.status === 'pending') {
              <button
                hlmDropdownMenuItem
                type="button"
                data-members-edit-open
                (triggered)="requestEditRoles(member, actionsButton.nativeElement)"
              >
                {{ copy.editRoles }}
              </button>
            }
            @if (member.status === 'pending') {
              <button
                hlmDropdownMenuItem
                type="button"
                data-members-resend-open
                (triggered)="requestResend(member, actionsButton.nativeElement)"
              >
                {{ copy.resend }}
              </button>
              <button
                hlmDropdownMenuItem
                type="button"
                data-members-cancel-invite-open
                (triggered)="requestCancelInvite(member, actionsButton.nativeElement)"
              >
                {{ copy.cancelInvite }}
              </button>
            }
            <button
              hlmDropdownMenuItem
              [variant]="'destructive'"
              type="button"
              data-members-remove
              (triggered)="requestRemove(member, actionsButton.nativeElement)"
            >
              {{ copy.remove }}
            </button>
          </hlm-dropdown-menu>
        </ng-template>
      }
    </ng-template>
    <app-data-table
      [busy]="fetching()"
      [progressAtPager]="true"
      class="[&_tbody_td]:align-middle [&_[data-column-role=actions]]:whitespace-nowrap [&_[data-column-role=actions]]:wrap-normal"
      [columns]="columns()"
      [rows]="shown() ?? members()"
      [rowId]="rowId"
      [caption]="copy.directory"
    />
    @if (recordView.state(); as state) {
      <app-member-view-dialog
        [state]="state"
        [organization]="organization()"
        [previewOf]="previewOf()"
        [canEdit]="canWrite() && !viewport.narrow()"
        (closed)="closeView()"
        (editRoles)="leaveView($event, editRoles)"
        (remove)="leaveView($event, remove)"
      />
    }
  `,
})
export class MemberListComponent {
  private readonly element = inject<ElementRef<HTMLElement>>(ElementRef);
  protected readonly viewport = inject(NarrowMutationPolicy);
  protected readonly calendarFormat = shortDateFormat(inject(LOCALE_ID));
  protected readonly display = escapeFormatChars;
  protected readonly roleLabel = memberRoleLabel;
  protected readonly view = $localize`:@@settings.row.view:View`;

  readonly fetching = input(false);
  readonly members = input.required<readonly MembershipView[]>();
  /** The rows the table shows when filters narrow `members`; `null` shows them all. */
  readonly shown = input<readonly MembershipView[] | null>(null);
  readonly organization = input<string | null>(null);
  readonly previewOf = input<((roleId: string) => RolePreview) | null>(null);
  readonly canWrite = input(false);
  readonly scope = input<string | null>(null);
  readonly settled = input(true);
  readonly fallbackHeading = input<HTMLElement | null>(null);
  readonly viewingChange = output<boolean>();
  protected readonly recordView = recordView<MembershipView>({
    kind: 'member',
    rows: this.members,
    idOf: (member) => member.id,
    settled: this.settled,
    scope: this.scope,
    root: () => this.element.nativeElement,
    fallback: () => this.fallbackHeading(),
  });
  protected openView(member: MembershipView): void {
    this.recordView.open(member.id);
    this.viewingChange.emit(true);
  }
  protected closeView(): void {
    this.recordView.close();
    this.viewingChange.emit(false);
  }
  /** Closes the view for a follow-up dialog; it hands focus back to the row's View button. */
  protected leaveView(
    member: MembershipView,
    next: OutputEmitterRef<{ member: MembershipView; opener: HTMLElement }>,
  ): void {
    // A filter can hide the row of the record on show; the list's heading takes focus then.
    const opener =
      this.element.nativeElement.querySelector<HTMLElement>(
        `[data-view-record="member"][data-record-id="${CSS.escape(member.id)}"]`,
      ) ?? this.fallbackHeading();
    if (!opener || !this.viewport.allowsMutation() || !this.canWrite()) return;
    this.recordView.dismiss();
    this.viewingChange.emit(false);
    next.emit({ member, opener });
  }
  readonly remove = output<{ member: MembershipView; opener: HTMLElement }>();
  readonly editRoles = output<{ member: MembershipView; opener: HTMLElement }>();
  readonly resend = output<{ member: MembershipView; opener: HTMLElement }>();
  readonly cancelInvite = output<{ member: MembershipView; opener: HTMLElement }>();
  protected readonly copy = MEMBERS_COPY;
  private readonly identityCell =
    viewChild<TemplateRef<DataTableCellContext<MembershipView>>>('identityCell');
  private readonly statusCell =
    viewChild<TemplateRef<DataTableCellContext<MembershipView>>>('statusCell');
  private readonly rolesCell =
    viewChild<TemplateRef<DataTableCellContext<MembershipView>>>('rolesCell');
  private readonly actionsCell =
    viewChild<TemplateRef<DataTableCellContext<MembershipView>>>('actionsCell');
  protected readonly rowId = (member: MembershipView): string => member.id;
  protected readonly columns = computed<readonly DataTableColumn<MembershipView>[]>(() => {
    const identity = this.identityCell();
    const status = this.statusCell();
    const roles = this.rolesCell();
    const actions = this.actionsCell();
    if (!identity || !status || !roles || !actions) return [];
    return [
      {
        id: 'member',
        header: this.copy.member,
        role: 'identity',
        kind: 'email',
        priority: 'primary',
        overflow: 'truncate',
        cell: (member) => member.invited_email,
        cellTemplate: identity,
      },
      {
        id: 'status',
        header: this.copy.status,
        role: 'status',
        cell: (member) => memberStatusLabel(member.status),
        cellTemplate: status,
      },
      {
        id: 'roles',
        header: this.copy.roles,
        role: 'text',
        overflow: 'truncate',
        cell: () => this.copy.roles,
        cellTemplate: roles,
      },
      {
        id: 'actions',
        header: this.copy.actions,
        role: 'actions',
        // Secondary keeps Actions last in the stacked card, which lists primary facts first.
        priority: 'secondary',
        width: { min: 'max-content' },
        cell: () => this.copy.actions,
        cellTemplate: actions,
      },
    ];
  });
  protected moreRoles(member: MembershipView): string {
    const count = member.roles.length - 2;
    return $localize`:@@settings.members.more-roles:Show ${count}:count: more roles for ${member.invited_email}:email:`;
  }
  protected requestRemove(member: MembershipView, opener: HTMLElement): void {
    if (this.viewport.allowsMutation() && this.canWrite() && member.status !== 'removed')
      this.remove.emit({ member, opener });
  }
  protected requestEditRoles(member: MembershipView, opener: HTMLElement): void {
    if (
      this.viewport.allowsMutation() &&
      this.canWrite() &&
      (member.status === 'active' || member.status === 'pending')
    )
      this.editRoles.emit({ member, opener });
  }
  protected requestResend(member: MembershipView, opener: HTMLElement): void {
    if (this.viewport.allowsMutation() && this.canWrite() && member.status === 'pending')
      this.resend.emit({ member, opener });
  }
  protected requestCancelInvite(member: MembershipView, opener: HTMLElement): void {
    if (this.viewport.allowsMutation() && this.canWrite() && member.status === 'pending')
      this.cancelInvite.emit({ member, opener });
  }
}
