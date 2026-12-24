export const MEMBERS_COPY = {
  title: $localize`:@@settings.members.title:Members and roles`,
  directory: $localize`:@@settings.members.directory:Members and invitations`,
  activeMembers: $localize`:@@settings.members-active-count:Active members`,
  pendingInvitations: $localize`:@@settings.members-pending-count:Pending invitations`,
  organizationAdmins: $localize`:@@settings.members-admin-count:Organization admins`,
  loading: $localize`:@@settings.members.loading:Loading members…`,
  description: $localize`:@@settings.members.description:Review organization roles and invitations before changing membership.`,
  member: $localize`:@@settings.members.member:Member`,
  status: $localize`:@@settings.members.status:Status`,
  roles: $localize`:@@settings.members.roles:Organization roles`,
  actions: $localize`:@@settings.members.actions:Actions`,
  remove: $localize`:@@settings.members.remove:Remove member`,
  invite: $localize`:@@settings.members.invite:Invite member`,
  cancel: $localize`:@@settings.members.cancel:Cancel`,
  email: $localize`:@@settings.members.email:Email`,
  emailRequired: $localize`:@@settings.members.email-required:Enter an email address.`,
  emailInvalid: $localize`:@@settings.members.email-invalid:Enter a valid email address.`,
  emailTooLong: $localize`:@@settings.members.email-too-long:Use an email address with 320 characters or fewer.`,
  optionalRoles: $localize`:@@settings.members.optional-roles:Initial roles (optional)`,
  send: $localize`:@@settings.members.send:Send invitation`,
  resend: $localize`:@@settings.members.resend:Resend invite`,
  cancelInvite: $localize`:@@settings.members.cancel-invite:Cancel invite`,
  resendTitle: $localize`:@@settings.members.resend-title:Renew this invitation?`,
  resendDescription: $localize`:@@settings.members.resend-description:The previous invite token will stop working. Copy the new token and share it with the invitee securely.`,
  cancelInviteTitle: $localize`:@@settings.members.cancel-invite-title:Cancel this invitation?`,
  cancelInviteDescription: $localize`:@@settings.members.cancel-invite-description:The invite token will stop working. This person will not be able to accept the invitation.`,
  revealTitle: $localize`:@@settings.members.reveal-title:Invite token`,
  revealWarning: $localize`:@@settings.members.reveal-warning:Shown once. Copy this token now and share it securely with the invitee, who needs it to accept. If Copy fails, select and copy the value manually.`,
  replayTitle: $localize`:@@settings.members.replay-title:Invitation ready`,
  replayNotice: $localize`:@@settings.members.replay-notice:The invitation was created or renewed, but its token can no longer be shown. Use Resend on the member row to get a new one.`,
  copy: $localize`:@@settings.members.copy:Copy`,
  copied: $localize`:@@settings.members.copied:Copied`,
  dismiss: $localize`:@@settings.members.dismiss:Dismiss`,
  close: $localize`:@@settings.members.close:Close`,
  submitting: $localize`:@@settings.members.submitting:Submitting…`,
  removeTitle: $localize`:@@settings.members.remove-title:Remove this member?`,
  removeDescription: $localize`:@@settings.members.remove-description:Organization access will be revoked. Authored history stays attributed.`,
  inviteRefused: $localize`:@@settings.members.invite-refused:Invitation not sent`,
  removeRefused: $localize`:@@settings.members.remove-refused:Member not removed`,
  correctInvitation: $localize`:@@settings.members.correct-invitation:Correct the email or roles to start a new invitation request.`,
  fixedInvitation: $localize`:@@settings.members.fixed-invitation:Email and roles are fixed for this attempt. Retry uses the same request. Close this dialog to start a new attempt.`,
  restartInvitation: $localize`:@@settings.members.restart-invitation:This attempt cannot be changed or sent again. Close this dialog to start a new attempt.`,
  editRoles: $localize`:@@settings.members.edit-roles:Edit roles`,
  editTitle: $localize`:@@settings.members.edit-title:Edit organization roles`,
  editDescription: $localize`:@@settings.members.edit-description:Select the organization roles for this member.`,
  editRolesLegend: $localize`:@@settings.members.edit-roles-legend:Organization roles for this member`,
  save: $localize`:@@settings.members.save:Save changes`,
  saving: $localize`:@@settings.members.saving:Saving…`,
  lastAdminHint: $localize`:@@settings.members.last-admin-hint:The server refuses to demote the last organization admin. Grant tenant_admin to another member first.`,
  rolesUnavailableEdit: $localize`:@@settings.members.roles-unavailable-edit:Organization roles are unavailable. Try again when the role catalogue is available.`,
  applied: $localize`:@@settings.members.applied:Applied changes`,
  notApplied: $localize`:@@settings.members.not-applied:Not applied`,
  roleGranted: $localize`:@@settings.members.role-granted:Grant role`,
  roleRevoked: $localize`:@@settings.members.role-revoked:Revoke role`,
  partialCurrent: $localize`:@@settings.members.partial-current:The list now shows the server's current roles. The remaining changes have not been applied.`,
  matrix: $localize`:@@settings.members.matrix:Organization-wide role matrix`,
  granted: $localize`:@@settings.members.granted:Granted`,
  notGranted: $localize`:@@settings.members.not-granted:Not granted`,
  noRoles: $localize`:@@settings.members.no-roles:No roles assigned`,
  rolesUnavailable: $localize`:@@settings.members.roles-unavailable:Role catalogue unavailable. Memberships remain visible.`,
  preview: $localize`:@@settings.members.preview:Role scope preview`,
  unavailable: $localize`:@@settings.members.preview-unavailable:Preview unavailable for this role`,
  authority: $localize`:@@settings.members.authority:Display only. The server decides actual access.`,
  sensitive: $localize`:@@settings.members.sensitive:Sensitive`,
  omitted: $localize`:@@settings.members.omitted:Permissions omitted because they are missing from the live catalogue:`,
  emptyTitle: $localize`:@@settings.members.empty-title:No members yet`,
  emptyDescription: $localize`:@@settings.members.empty-description:Members and pending invitations will appear here.`,
  saved: $localize`:@@settings.members.saved:Membership updated.`,
  narrow: $localize`:@@settings.members.narrow:Use a wider screen to invite, edit or remove members.`,
  pending: $localize`:@@settings.members.pending:Invitation pending`,
  active: $localize`:@@settings.members.active:Active`,
  removed: $localize`:@@settings.members.removed:Removed`,
  revoked: $localize`:@@settings.members.revoked:Revoked`,
  expired: $localize`:@@settings.members.expired:Expired`,
};

/** Unknown wire statuses stay literal, never an inherited property of the copy catalogue. */
export function memberStatusLabel(status: string): string {
  switch (status) {
    case 'pending':
      return MEMBERS_COPY.pending;
    case 'active':
      return MEMBERS_COPY.active;
    case 'removed':
      return MEMBERS_COPY.removed;
    case 'revoked':
      return MEMBERS_COPY.revoked;
    case 'expired':
      return MEMBERS_COPY.expired;
    default:
      return status;
  }
}
