import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import type { MembershipView } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { CopyValueButtonComponent } from '../../../shared/ui/values/copy-value-button.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { RECORD_VIEW_COPY, type RecordViewState } from '../record-view/record-view';
import { memberRoleLabel } from './member-role-label';
import { MemberStatusComponent } from './member-status.component';
import { MEMBERS_COPY } from './members.copy';
import type { RolePreview } from './role-preview';

type Permission = Extract<RolePreview, { kind: 'ready' }>['groups'][number]['permissions'][number];

@Component({
  selector: 'app-member-view-dialog',
  imports: [
    AbsoluteTimeComponent,
    CopyValueButtonComponent,
    HlmButton,
    HlmDialogImports,
    MemberStatusComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <hlm-dialog
      [aria-modal]="true"
      [state]="'open'"
      [autoFocus]="'first-heading'"
      [restoreFocus]="false"
      (closed)="closed.emit()"
    >
      <hlm-dialog-content *hlmDialogPortal [showCloseButton]="false" [size]="'md'">
        @let current = state();
        @if (current.kind === 'record') {
          @let member = current.record;
          <header hlmDialogHeader>
            <h2 hlmDialogTitle>{{ copy.member }}</h2>
            <p hlmDialogDescription class="flex min-w-0 flex-wrap items-center gap-2">
              <bdi class="min-w-0 wrap-anywhere">{{ display(member.invited_email) }}</bdi>
              <app-member-status [status]="member.status" />
            </p>
          </header>
          <dl class="hlm-field-grid [&_dt]:text-xs">
            @if (organization(); as name) {
              <div class="hlm-field-wide">
                <dt i18n="@@settings.members.organization">Organization</dt>
                <dd>
                  <bdi class="wrap-anywhere">{{ display(name) }}</bdi>
                </dd>
              </div>
            }
            <div class="hlm-field-wide">
              <dt i18n="@@settings.members.member-id">Member ID</dt>
              <dd class="flex min-w-0 flex-wrap items-center gap-2">
                <code class="min-w-0 wrap-anywhere">{{ member.id }}</code>
                <app-copy-value-button [value]="member.id" [label]="idLabel" [iconOnly]="true" />
              </dd>
            </div>
            <div>
              <dt i18n="@@settings.members.created">Created</dt>
              <dd><app-absolute-time [value]="member.created_at" /></dd>
            </div>
            <div class="hlm-field-wide">
              <dt>{{ copy.roles }}</dt>
              <dd>
                @if (member.roles.length) {
                  <ul class="m-0 list-none p-0">
                    @for (role of member.roles; track role.id) {
                      <li>
                        <bdi>{{ display(roleLabel(role)) }}</bdi>
                      </li>
                    }
                  </ul>
                } @else {
                  {{ copy.noRoles }}
                }
              </dd>
            </div>
          </dl>
          @if (access(); as access) {
            <section class="grid min-w-0 gap-2 text-sm" data-member-permissions>
              <h3 class="m-0 text-sm font-semibold">
                @if (member.status === 'pending') {
                  <span i18n="@@settings.members.permissions-pending"
                    >Permissions once the invitation is accepted</span
                  >
                } @else {
                  <span i18n="@@settings.members.permissions">Effective permissions</span>
                }
              </h3>
              @for (group of access.groups; track group.resource) {
                <div class="min-w-0">
                  <h4 class="m-0 text-xs font-semibold text-muted-foreground">
                    {{ group.resource }}
                  </h4>
                  <ul class="m-0 list-none p-0">
                    @for (permission of group.permissions; track permission.code) {
                      <li class="wrap-anywhere">
                        <code>{{ permission.code }}</code>
                        @if (permission.sensitive) {
                          <strong class="text-xs">· {{ copy.sensitive }}</strong>
                        }
                      </li>
                    }
                  </ul>
                </div>
              }
              @if (access.incomplete) {
                <p class="m-0 text-muted-foreground" data-member-permissions-incomplete>
                  <span i18n="@@settings.members.permissions-incomplete"
                    >Some permissions of these roles cannot be listed here.</span
                  >
                </p>
              }
              <p class="m-0 text-xs text-muted-foreground">{{ copy.authority }}</p>
            </section>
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
          @if (editable(); as member) {
            <button
              hlmBtn
              [variant]="'destructive'"
              type="button"
              data-member-dialog-remove
              (click)="remove.emit(member)"
            >
              {{ copy.remove }}
            </button>
            @if (member.status === 'active' || member.status === 'pending') {
              <button hlmBtn type="button" data-member-dialog-edit (click)="editRoles.emit(member)">
                {{ copy.editRoles }}
              </button>
            }
          }
        </footer>
      </hlm-dialog-content>
    </hlm-dialog>
  `,
})
export class MemberViewDialogComponent {
  readonly state = input.required<RecordViewState<MembershipView>>();
  readonly organization = input<string | null>(null);
  /** Preview of one role's grants; without it the permissions section is left out. */
  readonly previewOf = input<((roleId: string) => RolePreview) | null>(null);
  readonly canEdit = input(false);
  readonly closed = output<void>();
  readonly editRoles = output<MembershipView>();
  readonly remove = output<MembershipView>();
  protected readonly copy = MEMBERS_COPY;
  protected readonly recordCopy = RECORD_VIEW_COPY;
  protected readonly display = escapeFormatChars;
  protected readonly roleLabel = memberRoleLabel;
  protected readonly idLabel = $localize`:@@settings.members.member-id:Member ID`;
  protected readonly editable = computed(() => {
    const current = this.state();
    return this.canEdit() && current.kind === 'record' && current.record.status !== 'removed'
      ? current.record
      : null;
  });
  /** The union of what the member's roles grant, or `null` when there is nothing to claim. */
  protected readonly access = computed(() => {
    const current = this.state();
    const previewOf = this.previewOf();
    if (current.kind !== 'record' || !previewOf || current.record.status === 'removed') return null;
    const groups = new Map<string, Map<string, Permission>>();
    let incomplete = false;
    for (const role of current.record.roles) {
      const preview = previewOf(role.id);
      if (preview.kind !== 'ready') {
        incomplete = true;
        continue;
      }
      incomplete ||= preview.omitted > 0;
      for (const group of preview.groups) {
        const permissions = groups.get(group.resource) ?? new Map<string, Permission>();
        for (const permission of group.permissions) permissions.set(permission.code, permission);
        groups.set(group.resource, permissions);
      }
    }
    return {
      incomplete,
      groups: [...groups].map(([resource, permissions]) => ({
        resource,
        permissions: [...permissions.values()],
      })),
    };
  });
}
