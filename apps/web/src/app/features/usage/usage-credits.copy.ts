// Every string of the usage page. Credits are never shown as money.

import type { AiCreditActionUsageView } from '@evidgate/sdk';

export function usageCreditsCopy() {
  return {
    title: $localize`:@@usage.credits.title:Usage and AI credits`,
    description: $localize`:@@usage.credits.description:The organization’s AI credit balance and this month’s use. The balance belongs to the organization, not to a project.`,
    refresh: $localize`:@@usage.credits.refresh:Refresh usage`,
    retry: $localize`:@@usage.credits.retry:Retry`,
    refreshWait: $localize`:@@usage.credits.refresh-wait:Refresh available after the wait`,
    loading: $localize`:@@usage.credits.loading:Loading usage`,
    stale: $localize`:@@usage.credits.stale:Refresh failed. These are the values read before.`,
    balanceTitle: $localize`:@@usage.credits.balance-title:AI credit balance`,
    balanceScope: $localize`:@@usage.credits.balance-scope:Organization-wide, shared by every project. Credits, not money.`,
    balance: $localize`:@@usage.credits.balance:Available balance`,
    reserved: $localize`:@@usage.credits.reserved:Held by calls in progress`,
    spent: $localize`:@@usage.credits.spent:Held or spent this month`,
    ceiling: $localize`:@@usage.credits.ceiling:Monthly ceiling`,
    noCeiling: $localize`:@@usage.credits.no-ceiling:No ceiling set`,
    period: $localize`:@@usage.credits.period:Usage period (UTC)`,
    periodValue: (date: string): string =>
      $localize`:@@usage.credits.period-value:Calendar month starting ${date}:date: (UTC)`,
    unavailable: $localize`:@@usage.credits.value-unavailable:Unavailable`,
    noAccountTitle: $localize`:@@usage.credits.no-account-title:Balance unavailable`,
    noAccountText: $localize`:@@usage.credits.no-account-text:This organization has no AI credit account, so no balance or usage is measured. Manual authoring is still available.`,
    exhausted: $localize`:@@usage.credits.exhausted:Credits exhausted; manual authoring is still available.`,
    byActionTitle: $localize`:@@usage.credits.by-action-title:Usage by action`,
    byActionNote: $localize`:@@usage.credits.by-action-note:Calls count the runs that reached the AI provider this month.`,
    byProjectTitle: $localize`:@@usage.credits.by-project-title:Usage by project`,
    byProjectNote: $localize`:@@usage.credits.by-project-note:Metered use of each project. Projects share the organization balance.`,
    actionHeader: $localize`:@@usage.credits.column-action:Action`,
    projectHeader: $localize`:@@usage.credits.column-project:Project`,
    creditsHeader: $localize`:@@usage.credits.column-credits:Credits consumed`,
    callsHeader: $localize`:@@usage.credits.column-calls:Calls`,
    noUsage: $localize`:@@usage.credits.empty:No usage in this period`,
    usageUnavailable: $localize`:@@usage.credits.usage-unavailable:Usage is unavailable`,
    actionUnmetered: $localize`:@@usage.credits.action-unmetered:Unavailable: some calls have no settled credit`,
    projectUnmetered: $localize`:@@usage.credits.project-unmetered:Unavailable: some calls have no metered cost`,
  };
}

export function creditActionLabels(): Record<AiCreditActionUsageView['action'], string> {
  return {
    checklist: $localize`:@@usage.credits.action-checklist:Checklist`,
    test_case: $localize`:@@usage.credits.action-test-case:Test case`,
    rebuild: $localize`:@@usage.credits.action-rebuild:Rebuild`,
    translate: $localize`:@@usage.credits.action-translate:Translate`,
    release_summary: $localize`:@@usage.credits.action-release-summary:Release summary`,
    failure_triage: $localize`:@@usage.credits.action-failure-triage:Failure triage`,
  };
}
