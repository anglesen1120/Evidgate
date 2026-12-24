import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import type { MembershipView } from '@evidgate/sdk';
import { HlmBadge } from '@evidgate/ui/badge';
import { HlmIcon } from '@evidgate/ui/icon';
import {
  BADGE_CLASSES,
  BADGE_ICON_NAMES,
  BADGE_TONE_CLASSES,
} from '../../../shared/ui/chips/badge-classes';
import { StatusPillComponent } from '../../../shared/ui/chips/status-pill.component';
import { MEMBERS_COPY, memberStatusLabel } from './members.copy';

/** A membership status, in words plus an icon. */
@Component({
  selector: 'app-member-status',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HlmBadge, HlmIcon, StatusPillComponent],
  template: `
    @if (status() === 'pending') {
      <span hlmBadge [variant]="'secondary'" [class]="pendingBadge">
        <hlm-icon [name]="pendingIcon" />
        <span>{{ copy.pending }}</span>
      </span>
    } @else {
      <app-status-pill
        [tone]="status() === 'active' ? 'info' : 'neutral'"
        [label]="label(status())"
      />
    }
  `,
})
export class MemberStatusComponent {
  readonly status = input.required<MembershipView['status']>();
  protected readonly copy = MEMBERS_COPY;
  protected readonly label = memberStatusLabel;
  protected readonly pendingBadge = `${BADGE_CLASSES} ${BADGE_TONE_CLASSES.pending}`;
  protected readonly pendingIcon = BADGE_ICON_NAMES.pending;
}
