import type { TestReportShareDto } from '@evidgate/sdk';

export const DEFAULT_SHARE_DAYS = 30;
export const MAX_SHARE_DAYS = 90;

export const REPORT_SHARE_COPY = {
  title: $localize`:@@authoring.reports.share.title:Share links`,
  description: $localize`:@@authoring.reports.share.description:Let someone without an account read this report. No link exists until you create one.`,
  create: $localize`:@@authoring.reports.share.create:Create share link`,
  loading: $localize`:@@authoring.reports.share.loading:Loading share links…`,
  empty: $localize`:@@authoring.reports.share.empty:No share links yet`,
  caption: $localize`:@@authoring.reports.share.caption:Share links of this report`,
  status: $localize`:@@authoring.reports.share.status:Status`,
  created: $localize`:@@authoring.reports.share.created-utc:Created (UTC)`,
  expires: $localize`:@@authoring.reports.share.expires-utc:Expires (UTC)`,
  actions: $localize`:@@authoring.reports.share.actions:Actions`,
  pageFailed: $localize`:@@authoring.reports.share.page-failed:Could not load the share links`,
  retry: $localize`:@@authoring.reports.share.retry:Retry`,
  stalled: $localize`:@@authoring.reports.share.stalled:The share link list did not advance. Try again.`,
  unresolved: $localize`:@@authoring.reports.share.unresolved:The request did not complete. Try again.`,
  revokedOn: $localize`:@@authoring.reports.share.revoked-on:Revoked`,
  revokeName: (createdUtc: string): string =>
    $localize`:@@authoring.reports.share.revoke-name:Revoke link created ${createdUtc}:created: UTC`,
  revoked: $localize`:@@authoring.reports.share.revoked-done:Share link revoked`,
} as const;

export const REPORT_SHARE_STATUS: Readonly<
  Record<
    TestReportShareDto['status'],
    { readonly label: string; readonly tone: 'success' | 'neutral' | 'warning' }
  >
> = {
  active: { label: $localize`:@@authoring.reports.share.status-active:Active`, tone: 'success' },
  expired: { label: $localize`:@@authoring.reports.share.status-expired:Expired`, tone: 'neutral' },
  revoked: { label: $localize`:@@authoring.reports.share.status-revoked:Revoked`, tone: 'warning' },
};

export const REPORT_SHARE_CREATE_COPY = {
  title: $localize`:@@authoring.reports.share.create-title:Create a share link`,
  intro: $localize`:@@authoring.reports.share.intro:Before you create a link, know what becomes public:`,
  anyone: $localize`:@@authoring.reports.share.public-anyone:Anyone who has the link can read this report without signing in, until the link expires or you revoke it.`,
  contents: $localize`:@@authoring.reports.share.public-sections:Depending on the sections in this report, readers see:`,
  categories: [
    $localize`:@@authoring.reports.share.public-plan:The strategy and environment text, and the names of what was picked for the scope.`,
    $localize`:@@authoring.reports.share.public-requirements:Requirement references and titles, and which test cases cover them.`,
    $localize`:@@authoring.reports.share.public-cases:Feature names, and test case codes, titles, descriptions, preconditions, priorities and states.`,
    $localize`:@@authoring.reports.share.public-steps:The action, data and expected result of each step.`,
    $localize`:@@authoring.reports.share.public-checklist:Titles of checklist items linked to requirements.`,
    $localize`:@@authoring.reports.share.public-results:The release decision with its reasons, and counts of manual results.`,
  ],
  frozen: $localize`:@@authoring.reports.share.public-frozen:The link shows this report as it is now. Later changes to the project do not change it.`,
  days: $localize`:@@authoring.reports.share.days:Expires after (days)`,
  daysHint: $localize`:@@authoring.reports.share.days-hint:From 1 to 90 days.`,
  daysInvalid: $localize`:@@authoring.reports.share.days-invalid:Enter a whole number of days from 1 to 90.`,
  cancel: $localize`:@@authoring.reports.share.cancel:Cancel`,
  submit: $localize`:@@authoring.reports.share.submit:Create link`,
  submitting: $localize`:@@authoring.reports.share.submitting:Creating link…`,
  failed: $localize`:@@authoring.reports.share.create-failed:Could not create the link`,
  uncertain: $localize`:@@authoring.reports.share.create-uncertain:It is not known whether the link was created. Close this dialog and check the list before creating another.`,
  close: $localize`:@@authoring.reports.share.close:Close`,
  revealTitle: $localize`:@@authoring.reports.share.reveal-title:Share link created`,
  revealWarning: $localize`:@@authoring.reports.share.reveal-warning:Copy the link now. It is shown only once and cannot be shown again. If copying fails, select and copy the link manually.`,
  copyLink: $localize`:@@authoring.reports.share.copy:Copy link`,
  copied: $localize`:@@authoring.reports.share.copied:Link copied`,
  done: $localize`:@@authoring.reports.share.done:Done`,
} as const;

export const REPORT_SHARE_REVOKE_COPY = {
  // Each value carries its own UTC suffix, so these labels do not repeat it as the columns do.
  created: $localize`:@@authoring.reports.share.created:Created`,
  expires: $localize`:@@authoring.reports.share.expires:Expires`,
  title: $localize`:@@authoring.reports.share.revoke-title:Revoke this link?`,
  warning: $localize`:@@authoring.reports.share.revoke-warning:People who have this link lose access right away. This cannot be undone.`,
  cancel: $localize`:@@authoring.reports.share.revoke-cancel:Keep link`,
  confirm: $localize`:@@authoring.reports.share.revoke-confirm:Revoke link`,
  confirming: $localize`:@@authoring.reports.share.revoking:Revoking…`,
  failed: $localize`:@@authoring.reports.share.revoke-failed:Could not revoke the link`,
} as const;

/** What a refused create or revoke says; the server text is kept for refusals with no sentence here. */
export const REPORT_SHARE_REFUSALS: Readonly<Partial<Record<string, string>>> = {
  forbidden: $localize`:@@authoring.reports.share.forbidden:You no longer have permission to manage share links.`,
  not_found: $localize`:@@authoring.reports.share.gone:This report or link no longer exists.`,
  csrf_failed: $localize`:@@authoring.reports.share.csrf:Your session token changed. Try again.`,
  network: $localize`:@@authoring.reports.share.network:The connection failed. Try again.`,
  timeout: $localize`:@@authoring.reports.share.timeout:The request took too long. Try again.`,
};
