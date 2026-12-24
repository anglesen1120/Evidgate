import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { HlmAlert } from '@evidgate/ui/alert';

/** What Save will do, in role names; asks for consent when roles would be taken away. */
@Component({
  selector: 'app-role-change-summary',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HlmAlert],
  host: { class: 'block min-w-0' },
  template: `
    <div hlmAlert class="grid gap-1 wrap-anywhere" data-members-role-changes>
      @if (adds().length) {
        <p data-members-role-adds>
          <span i18n="@@settings.members.changes-add">Adds:</span>&ngsp;
          <bdi>{{ adds().join(', ') }}</bdi>
        </p>
      }
      @if (removes().length) {
        <p data-members-role-removes>
          <span i18n="@@settings.members.changes-remove">Removes:</span>&ngsp;
          <bdi>{{ removes().join(', ') }}</bdi>
        </p>
      }
      @if (confirming()) {
        <p id="members-edit-confirm" class="font-semibold" role="status">
          <span i18n="@@settings.members.changes-confirm"
            >Confirm removing these roles. The member loses the access they grant.</span
          >
        </p>
      }
    </div>
  `,
})
export class RoleChangeSummaryComponent {
  readonly adds = input.required<readonly string[]>();
  readonly removes = input.required<readonly string[]>();
  readonly confirming = input(false);
}
