// Every string of filing a failed result: the entry under a result, the dialog, the preview, the
// refusals and the server's answers. `FILING_COPY` holds fixed text; the functions name the tracker
// or the issue key.
import type { FilingConnection, FilingOutcome } from './filing-model';

/** Product names: never translated. */
export const FILING_PROVIDER_NAMES: Readonly<Record<FilingConnection['provider'], string>> = {
  jira_cloud: 'Jira Cloud',
  linear: 'Linear',
};

export const FILING_COPY = {
  title: $localize`:@@shared.filing.title:File a bug`,
  checking: $localize`:@@shared.filing.entry.checking:Checking tracker connections…`,
  checkFailed: $localize`:@@shared.filing.entry.check-failed:Could not check tracker connections.`,
  tryAgain: $localize`:@@shared.filing.try-again:Try again`,
  noConnection: $localize`:@@shared.filing.entry.no-connection:Filing a bug needs a Jira Cloud or Linear connection that is allowed to create issues.`,
  noConnectionNoAccess: $localize`:@@shared.filing.entry.no-connection-ask:Filing a bug needs a Jira Cloud or Linear connection that is allowed to create issues; ask someone who can change this project.`,
  widerToFile: $localize`:@@shared.filing.entry.wider:Use a wider screen to file this as a bug.`,
  openIntegrations: $localize`:@@shared.filing.open-integrations:Open Integrations`,
  cancel: $localize`:@@shared.filing.cancel:Cancel`,
  close: $localize`:@@shared.filing.close:Close`,
  choose: $localize`:@@shared.filing.choose:Where should this bug be filed?`,
  building: $localize`:@@shared.filing.preview.building:Building the preview…`,
  ready: $localize`:@@shared.filing.preview.ready:Preview ready. Nothing has been sent.`,
  changed: $localize`:@@shared.filing.preview.changed:The text changed since you last saw it. Read it again, then confirm. Nothing was sent.`,
  widerToSend: $localize`:@@shared.filing.wider-to-send:Use a wider screen to send.`,
  titleHeading: $localize`:@@shared.filing.preview.title-heading:Title`,
  descriptionHeading: $localize`:@@shared.filing.preview.description-heading:Description`,
  linkHeading: $localize`:@@shared.filing.preview.link-heading:Link to Evidgate`,
  invisible: $localize`:@@shared.filing.preview.invisible:Invisible characters are shown as ⟨U+…⟩. The original characters are sent.`,
  nothingFiled: $localize`:@@shared.filing.nothing-filed:Nothing was filed.`,
  askSomeone: $localize`:@@shared.filing.ask-someone:Ask someone who can change this project.`,
  checkAgain: $localize`:@@shared.filing.check-again:Check again`,
  finishLink: $localize`:@@shared.filing.finish-link:Finish the link`,
  loadPreview: $localize`:@@shared.filing.load-preview:Load preview again`,
  closeRefresh: $localize`:@@shared.filing.close-refresh:Close and refresh`,
  answerLostTitle: $localize`:@@shared.filing.answer-lost.title:No answer was received`,
  noKey: $localize`:@@shared.filing.no-key:(key not available)`,
  createdText: $localize`:@@shared.filing.result.created-text:The link back to Evidgate is not confirmed yet.`,
  linkFailedText: $localize`:@@shared.filing.result.link-failed-text:The issue exists, but the link back to Evidgate was not added.`,
  autoCheck: $localize`:@@shared.filing.result.auto-check:This window checks automatically.`,
  notFiled: $localize`:@@shared.filing.result.not-filed:The bug was not filed.`,
  jiraFields: $localize`:@@shared.filing.reason.jira-fields:The Jira project needs an issue type named Bug and a Labels field.`,
  writeNotAllowed: $localize`:@@shared.filing.reason.write-disabled:Issue creation is not allowed on this connection.`,
  textChanged: $localize`:@@shared.filing.reason.preview-changed:The text changed before it was sent.`,
  requestRefused: $localize`:@@shared.filing.reason.unknown:The tracker request was refused.`,
  notFailed: $localize`:@@shared.filing.refusal.not-failed:This result is no longer a failure.`,
  superseded: $localize`:@@shared.filing.refusal.superseded:A newer result replaced this one. Look at the current result and file from it if it failed.`,
  contentRefused: $localize`:@@shared.filing.refusal.content-refused:Evidgate cannot send the text of this result to a tracker.`,
  jiraTarget: $localize`:@@shared.filing.refusal.target-jira:The import selection does not name one Jira project. Choose exactly one on Integrations.`,
  linearTarget: $localize`:@@shared.filing.refusal.target-linear:The import selection does not name one Linear team. Choose exactly one on Integrations.`,
  notFound: $localize`:@@shared.filing.refusal.not-found:This result or connection was not found. It may be gone, or you may no longer have access.`,
  tooLarge: $localize`:@@shared.filing.refusal.too-large:The text of this result is too large to send.`,
  forbidden: $localize`:@@shared.filing.refusal.forbidden:You do not have permission to file bugs in this project.`,
  unauthorized: $localize`:@@shared.filing.refusal.unauthorized:Your session ended. Sign in again, then file the bug.`,
  previewLost: $localize`:@@shared.filing.refusal.preview-lost:The preview did not load.`,
  readLost: $localize`:@@shared.filing.result.read-lost:The filing status did not load.`,
  somethingWrong: $localize`:@@shared.filing.refusal.other:Something went wrong.`,
} as const;

export const fileIn = (provider: string): string =>
  $localize`:@@shared.filing.file-in:File in ${provider}:provider:`;
export const createIn = (provider: string): string =>
  $localize`:@@shared.filing.create-in:Create bug in ${provider}:provider:`;
export const sendingTo = (provider: string): string =>
  $localize`:@@shared.filing.sending-to:Sending to ${provider}:provider:…`;
export const previewLead = (provider: string): string =>
  $localize`:@@shared.filing.preview.lead:${provider}:provider: receives exactly the text below. It cannot be edited here.`;
export const answerLostText = (provider: string): string =>
  $localize`:@@shared.filing.answer-lost.text:The bug may or may not have been filed. Check again sends the same request, so a second issue is not created in ${provider}:provider:.`;
export const reauthRequired = (provider: string): string =>
  $localize`:@@shared.filing.refusal.reauth:The ${provider}:provider: connection has to be authorised again.`;
export const writeDisabled = (provider: string): string =>
  $localize`:@@shared.filing.refusal.write-disabled:Issue creation is not allowed on this ${provider}:provider: connection.`;
export const providerUnavailable = (provider: string): string =>
  $localize`:@@shared.filing.refusal.provider-unavailable:${provider}:provider: is not available for filing on this Evidgate installation. Ask your administrator.`;
export const failedWithId = (requestId: string): string =>
  $localize`:@@shared.filing.refusal.other-id:Something went wrong. Request id: ${requestId}:id:`;
export const stillSending = (provider: string): string =>
  $localize`:@@shared.filing.result.still-sending:Still sending to ${provider}:provider:…`;
export const noResultYet = (provider: string): string =>
  $localize`:@@shared.filing.result.no-result:No result from ${provider}:provider: yet.`;
export const answerFromLost = (provider: string): string =>
  $localize`:@@shared.filing.result.unknown-title:The answer from ${provider}:provider: was lost.`;
export const unknownText = (provider: string): string =>
  $localize`:@@shared.filing.result.unknown-text:Evidgate cannot tell whether the issue was created. Nothing will be sent twice. Check again looks for it in ${provider}:provider:; if this stays, search ${provider}:providerSearch: yourself.`;
export const stillNoAnswer = (provider: string): string =>
  $localize`:@@shared.filing.result.still-no-answer:Still no answer from ${provider}:provider:.`;
export const linkedText = (provider: string): string =>
  $localize`:@@shared.filing.result.linked-text:The issue in ${provider}:provider: links back to this result.`;
export const providerRefused = (provider: string): string =>
  $localize`:@@shared.filing.reason.provider-refused:${provider}:provider: refused the issue.`;
export const tokenUnavailable = (provider: string): string =>
  $localize`:@@shared.filing.reason.token-unavailable:Evidgate could not use its access to ${provider}:provider:. Reconnect on Integrations, then try again.`;
export const openIssue = (key: string, provider: string): string =>
  $localize`:@@shared.filing.open-issue:Open ${key}:key: in ${provider}:provider:`;

/** The headline of an issue that exists: whose call made it is said only when the server said so. */
export function filedHeadline(outcome: FilingOutcome | null, key: string): string {
  switch (outcome) {
    case 'created':
      return $localize`:@@shared.filing.result.created:Bug created: ${key}:key:`;
    case 'already_filed':
      return $localize`:@@shared.filing.result.already-filed:Already filed as ${key}:key:. No new issue was created.`;
    default:
      return $localize`:@@shared.filing.result.filed-neutral:This result is filed as ${key}:key:.`;
  }
}
