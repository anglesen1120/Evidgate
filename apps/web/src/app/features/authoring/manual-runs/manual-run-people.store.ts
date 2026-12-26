// Who recorded a result, by name. The caller's own name needs no permission; the other members'
// e-mail addresses need `membership:read`, and without it a person stays "a project member".
import { computed, inject, Injectable, resource, signal } from '@angular/core';

import { IdentityDataService } from '../../../core/data/identity-data.service';
import { MembersDataService } from '../../../core/data/members-data.service';
import { isApiRequestError } from '../../../core/http/api-error';
import { createRetryAfterWait } from '../../../core/http/retry';
import { SessionStore } from '../../../core/session/session.store';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { ManualRunStore } from './manual-run.store';

@Injectable()
export class ManualRunPeople {
  private readonly session = inject(SessionStore);
  private readonly run = inject(ManualRunStore);
  private readonly membersData = inject(MembersDataService);
  private readonly identity = inject(IdentityDataService);
  private readonly wait = createRetryAfterWait();
  /** Nothing is read until a result has to be named. */
  private readonly wanted = signal(false);

  private readonly profile = resource({
    params: () => (this.wanted() ? true : undefined),
    loader: ({ abortSignal }) => this.identity.getMyProfile(abortSignal),
  });
  private readonly directory = resource({
    params: () =>
      this.wanted() && this.session.has('membership:read')
        ? this.session.currentOrg()?.id
        : undefined,
    loader: async ({ params, abortSignal }) => {
      try {
        return await this.membersData.listAllMemberships(params, abortSignal);
      } catch (error) {
        if (isApiRequestError(error)) this.wait.start(error.error.retryAfterSeconds);
        throw error;
      }
    },
  });

  readonly loading = computed(() => this.profile.isLoading() || this.directory.isLoading());
  /** A read worth another try; a refused one would only be refused again. */
  readonly failed = computed(() => {
    const failure = this.directory.error();
    return failure !== undefined && !(isApiRequestError(failure) && failure.error.status === 403);
  });
  readonly retryReady = this.wait.ready;

  want(): void {
    this.wanted.set(true);
  }

  /** The display name or e-mail of a membership, or `null` when this caller cannot learn it. */
  nameOf(membershipId: string): string | null {
    const me = this.profile.hasValue() ? this.profile.value() : null;
    const members = this.directory.hasValue() ? this.directory.value() : [];
    const member = members.find((entry) => entry.id === membershipId);
    const own = membershipId === this.run.ownMembershipId() || (!!me && member?.user_id === me.id);
    const name = own && me ? me.display_name || me.email : member?.invited_email;
    return name ? escapeFormatChars(name) : null;
  }

  retry(): void {
    if (!this.wait.ready()) return;
    this.wait.clear();
    this.directory.reload();
  }
}
