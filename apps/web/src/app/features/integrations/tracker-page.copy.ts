import type { TrackerProviderId } from '../../core/data/tracker-data.service';
import { trackerWorkCopy } from './tracker-work.copy';

export const TRACKER_PROVIDERS: readonly TrackerProviderId[] = ['jira_cloud', 'linear'];

export const TRACKER_PAGE_COPY = {
  title: $localize`:@@tracker.page.title:Integrations`,
  description: $localize`:@@tracker.page.description:Optional. Connect Jira Cloud or Linear to import work as requirements. Evidgate works fully without them.`,
  loading: $localize`:@@tracker.page.loading:Loading integrations`,
  readOnly: $localize`:@@tracker.page.read-only:You can see tracker status. Connecting and importing need permission to change this project.`,
  statusNone: $localize`:@@tracker.card.status.none:Not connected`,
  statusActive: $localize`:@@tracker.card.status.active:Connected`,
  statusReauth: $localize`:@@tracker.card.status.reauth:Reconnect needed`,
  statusDisconnected: $localize`:@@tracker.card.status.disconnected:Disconnected`,
  disconnected: $localize`:@@tracker.card.disconnected:Disconnected. Imported requirements stay in this project.`,
  disconnect: $localize`:@@tracker.card.disconnect:Disconnect`,
  notConnected: (provider: string) =>
    $localize`:@@tracker.card.not-connected:Optional. Import epics, stories and acceptance criteria from ${provider}:provider:. Read access only.`,
  connectedSince: (date: string) =>
    $localize`:@@tracker.card.connected-since:Connected on ${date}:date:.`,
  needsReauth: (provider: string) =>
    $localize`:@@tracker.card.needs-reauth:${provider}:provider: has to be authorised again before Evidgate can read from it. Reconnect to import and sync again. Imported requirements stay.`,
  connect: (provider: string) => $localize`:@@tracker.card.connect:Connect ${provider}:provider:`,
  reconnect: (provider: string) =>
    $localize`:@@tracker.card.reconnect:Reconnect ${provider}:provider:`,
  connectAgain: (provider: string) =>
    $localize`:@@tracker.card.connect-again:Connect ${provider}:provider: again`,
  opening: (provider: string) => $localize`:@@tracker.card.opening:Opening ${provider}:provider:…`,
  notSetUp: (provider: string) =>
    $localize`:@@tracker.connect.not-set-up:${provider}:provider: is not set up on this Evidgate installation. Ask your administrator.`,
  alreadyConnected: (provider: string) =>
    $localize`:@@tracker.connect.already-connected:${provider}:provider: is already connected.`,
  openFailed: (provider: string) =>
    $localize`:@@tracker.connect.failed:Could not open ${provider}:provider:. Try again.`,
  /** The sentence the import panel shows for the same refusal: one id, one text. */
  forbidden: (provider: TrackerProviderId) => trackerWorkCopy(provider).error.forbidden,
} as const;

export const TRACKER_DISCONNECT_COPY = {
  cancel: $localize`:@@tracker.disconnect.cancel:Cancel`,
  confirm: $localize`:@@tracker.disconnect.confirm:Disconnect`,
  busy: $localize`:@@tracker.disconnect.busy:Disconnecting…`,
  title: (provider: string) =>
    $localize`:@@tracker.disconnect.title:Disconnect ${provider}:provider:?`,
  body: (provider: string) =>
    $localize`:@@tracker.disconnect.body:Evidgate deletes its stored access and stops sync. Imported requirements stay. To revoke the app itself, remove it in your ${provider}:provider: account settings.`,
  failed: (provider: string) =>
    $localize`:@@tracker.disconnect.failed:Could not disconnect ${provider}:provider:. Try again.`,
  done: (provider: string) =>
    $localize`:@@tracker.disconnect.done:${provider}:provider: disconnected`,
} as const;

/** The "Filing bugs" block of a card: what Evidgate may create in the tracker, and the refusals. */
export const TRACKER_WRITE_COPY = {
  heading: $localize`:@@tracker.write.heading:Filing bugs`,
  off: (provider: string) =>
    $localize`:@@tracker.write.off:Evidgate does not create anything in ${provider}:provider:.`,
  on: $localize`:@@tracker.write.on:Allowed. Evidgate creates an issue only when a person files one from a failed result and confirms it.`,
  disclosure: (provider: string) =>
    $localize`:@@tracker.write.disclosure:Each filing sends to ${provider}:provider:: title, steps, expected result, actual result, environment, build label and a link to Evidgate. No files, user names or logs.`,
  allow: $localize`:@@tracker.write.allow:Allow issue creation`,
  withdraw: $localize`:@@tracker.write.withdraw:Withdraw issue creation`,
  reauthRequired: (provider: string) =>
    $localize`:@@tracker.write.reauth-required:Reconnect ${provider}:provider: before allowing issue creation.`,
  forbidden: $localize`:@@tracker.write.forbidden:You do not have permission to change issue creation for this project.`,
  unknown: (provider: string, requestId: string) =>
    $localize`:@@tracker.write.unknown:Could not open ${provider}:provider:. Request id: ${requestId}:requestId:`,
} as const;

export const TRACKER_WITHDRAW_COPY = {
  title: (provider: string) =>
    $localize`:@@tracker.withdraw.title:Withdraw issue creation for ${provider}:provider:?`,
  body: (provider: string) =>
    $localize`:@@tracker.withdraw.body:Evidgate erases its stored ${provider}:provider: access. Until ${provider}:provider: is authorised again, Evidgate cannot read from it: no import or sync, and no new issues. Imported requirements and existing issues stay.`,
  confirm: $localize`:@@tracker.withdraw.confirm:Withdraw`,
  busy: $localize`:@@tracker.withdraw.busy:Withdrawing…`,
  narrow: $localize`:@@tracker.withdraw.narrow:Use a wider screen to withdraw.`,
  failed: $localize`:@@tracker.withdraw.failed:Could not confirm the withdrawal. Try again.`,
  unknown: (requestId: string) =>
    $localize`:@@tracker.withdraw.unknown:Could not withdraw. Request id: ${requestId}:requestId:`,
  done: (provider: string) =>
    $localize`:@@tracker.withdraw.done:${provider}:provider:: issue creation withdrawn. Reconnect to read again.`,
  changed: (provider: string) =>
    $localize`:@@tracker.withdraw.changed:The ${provider}:provider: connection changed. Check the card.`,
} as const;

export const TRACKER_CONSENT_COPY = {
  connected: {
    title: (provider: string) =>
      $localize`:@@tracker.consent.connected.title:${provider}:provider: is connected.`,
    description: (provider: string) =>
      $localize`:@@tracker.consent.connected.description:Open Import on the ${provider}:provider: card to choose what to bring in.`,
  },
  unconfirmed: {
    title: (provider: string) =>
      $localize`:@@tracker.consent.unconfirmed.title:We could not confirm the ${provider}:provider: connection.`,
    description: () =>
      $localize`:@@tracker.consent.unconfirmed.description:Check the card below and try again.`,
  },
  cancelled: {
    title: (provider: string) =>
      $localize`:@@tracker.consent.cancelled.title:${provider}:provider: connection cancelled.`,
    description: () => $localize`:@@tracker.consent.cancelled.description:Nothing was changed.`,
  },
  failed: {
    title: (provider: string) =>
      $localize`:@@tracker.consent.failed.title:The ${provider}:provider: connection was not completed.`,
    description: () =>
      $localize`:@@tracker.consent.failed.description:Nothing was stored. Try connecting again.`,
  },
  write_enabled: {
    title: (provider: string) =>
      $localize`:@@tracker.consent.write-enabled.title:${provider}:provider:: issue creation is allowed.`,
    description: () =>
      $localize`:@@tracker.consent.write-enabled.description:An issue is created only when a person files one and confirms it.`,
  },
  write_unchanged: {
    title: (provider: string) =>
      $localize`:@@tracker.consent.write-unchanged.title:${provider}:provider:: nothing was changed.`,
    description: () =>
      $localize`:@@tracker.consent.write-unchanged.description:Issue creation was not allowed. Reading still works.`,
  },
} as const;

export const TRACKER_INCOMPLETE_COPY = {
  heading: $localize`:@@tracker.incomplete.heading:The authorisation was not completed`,
  text: $localize`:@@tracker.incomplete.text:Nothing was changed; an existing connection keeps working. The request may have expired or been used already. Sign in if asked, open your project's Integrations page and try again.`,
  link: $localize`:@@tracker.incomplete.link:Go to Evidgate`,
} as const;
