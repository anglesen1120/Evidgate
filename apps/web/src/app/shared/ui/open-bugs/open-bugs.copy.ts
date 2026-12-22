import type { BugLinkRefusal } from '../../../core/data/tracker-bugs-data.service';
import type { BugNotice } from '../../tracker-bugs/open-bugs.store';

export const OPEN_BUGS_COPY = {
  heading: $localize`:@@shared.open-bugs.heading:Open bugs`,
  intro: $localize`:@@shared.open-bugs.intro:Bugs from the connected tracker that are linked to this case and not closed.`,
  linkBug: $localize`:@@shared.open-bugs.link:Link a bug`,
  unlink: $localize`:@@shared.open-bugs.unlink:Unlink`,
  emptyDescription: $localize`:@@shared.open-bugs.empty.description:No open bug is linked to this case.`,
  loading: $localize`:@@shared.open-bugs.loading:Loading open bugs`,
  openInTracker: $localize`:@@shared.open-bugs.open-in-tracker:Open in tracker`,
  narrow: $localize`:@@shared.open-bugs.narrow:Linking and unlinking bugs needs a wider screen.`,
  search: $localize`:@@shared.open-bugs.picker.search:Search bugs by key or title`,
  pickerTitle: $localize`:@@shared.open-bugs.picker.title:Choose a bug to link`,
  pickerEmpty: $localize`:@@shared.open-bugs.picker.empty:No bug matches this search.`,
  pickerNone: $localize`:@@shared.open-bugs.picker.none:No bug has been imported from a tracker yet. Run a sync under Integrations.`,
  pickerLoading: $localize`:@@shared.open-bugs.picker.loading:Loading bugs`,
  choose: $localize`:@@shared.open-bugs.picker.choose:Link`,
  alreadyLinked: $localize`:@@shared.open-bugs.picker.already-linked:Already linked`,
  loadMore: $localize`:@@shared.open-bugs.picker.more:Load more bugs`,
  pickerLimit: $localize`:@@shared.open-bugs.picker.limit:Search by key or title to find other bugs.`,
  moreFailed: $localize`:@@shared.open-bugs.picker.more-failed:More bugs could not be loaded. Try again.`,
  close: $localize`:@@shared.open-bugs.picker.close:Close`,
  confirmTitle: $localize`:@@shared.open-bugs.unlink.title:Unlink this bug?`,
  confirmBody: $localize`:@@shared.open-bugs.unlink.body:The bug stays in your tracker. Only its link to this test case is removed.`,
  cancel: $localize`:@@shared.open-bugs.unlink.cancel:Keep the link`,
  confirm: $localize`:@@shared.open-bugs.unlink.confirm:Unlink bug`,
  confirming: $localize`:@@shared.open-bugs.unlink.confirming:Unlinking…`,
  failed: $localize`:@@shared.open-bugs.failed:The change was not made`,
  linking: $localize`:@@shared.open-bugs.picker.linking:Linking…`,
} as const;

export const BUG_STATE_LABELS = {
  open: $localize`:@@shared.open-bugs.state.open:Open`,
  closed: $localize`:@@shared.open-bugs.state.closed:Closed`,
  unknown: $localize`:@@shared.open-bugs.state.unknown:Status unknown`,
} as const;

export const BUG_NOTICES: Readonly<Record<BugNotice, string>> = {
  linked: $localize`:@@shared.open-bugs.notice.linked:Bug linked.`,
  linked_closed: $localize`:@@shared.open-bugs.notice.linked-closed:Bug linked. It is closed, so it is not listed under open bugs.`,
  unlinked: $localize`:@@shared.open-bugs.notice.unlinked:Bug unlinked.`,
  already_removed: $localize`:@@shared.open-bugs.notice.already-removed:That link had already been removed.`,
};

export const BUG_REFUSALS: Readonly<Record<BugLinkRefusal, string>> = {
  already_linked: $localize`:@@shared.open-bugs.refusal.already-linked:This bug is already linked to the case. A closed bug is not listed here.`,
  not_a_bug: $localize`:@@shared.open-bugs.refusal.not-a-bug:That tracker item is not a bug.`,
  bug_not_found: $localize`:@@shared.open-bugs.refusal.bug-not-found:The bug is no longer in this project. Search again.`,
  case_not_found: $localize`:@@shared.open-bugs.refusal.case-not-found:This test case cannot take links any more. Reload the page.`,
  link_not_found: $localize`:@@shared.open-bugs.refusal.link-not-found:The link no longer exists. Reload the page.`,
  forbidden: $localize`:@@shared.open-bugs.refusal.forbidden:You do not have permission to change bug links.`,
  busy: $localize`:@@shared.open-bugs.refusal.busy:The server is busy. Try again shortly.`,
  network: $localize`:@@shared.open-bugs.refusal.network:The server did not answer. Try again.`,
  other: $localize`:@@shared.open-bugs.refusal.other:Something went wrong. Try again.`,
};

export function bugLabel(key: string, action: 'open' | 'unlink' | 'link'): string {
  if (action === 'open')
    return $localize`:@@shared.open-bugs.a11y.open:Open ${key}:KEY: in the tracker (new tab)`;
  if (action === 'unlink') return $localize`:@@shared.open-bugs.a11y.unlink:Unlink ${key}:KEY:`;
  return $localize`:@@shared.open-bugs.a11y.link:Link ${key}:KEY:`;
}

export function moreLinked(shown: number): string {
  return $localize`:@@shared.open-bugs.more-linked:Only the first ${shown}:COUNT: open bugs are listed. More are linked to this case.`;
}

export function resultCount(count: number): string {
  return $localize`:@@shared.open-bugs.picker.count:${count}:COUNT: bugs shown`;
}
