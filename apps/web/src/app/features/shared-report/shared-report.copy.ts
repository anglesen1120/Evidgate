export const SHARED_REPORT_COPY = {
  title: $localize`:@@authoring.reports.public.title:Shared test report`,
  readOnly: $localize`:@@authoring.reports.public.read-only:Read only. Anyone with this link can read this report until it expires.`,
  loading: $localize`:@@authoring.reports.public.loading:Loading the report…`,
  unavailableTitle: $localize`:@@authoring.reports.public.unavailable:This report is not available`,
  unavailableHint: $localize`:@@authoring.reports.public.unavailable-hint:The link may be wrong, expired or revoked. Ask the person who sent it for a new one.`,
  unreadable: $localize`:@@authoring.reports.public.unreadable:This report cannot be displayed`,
  unreadableHint: $localize`:@@authoring.reports.public.unreadable-hint:Ask the person who sent the link for a copy of the report.`,
  created: $localize`:@@authoring.reports.public.created:Created`,
  scope: $localize`:@@authoring.reports.public.scope:Scope`,
  expires: $localize`:@@authoring.reports.public.expires:Link expires`,
} as const;
